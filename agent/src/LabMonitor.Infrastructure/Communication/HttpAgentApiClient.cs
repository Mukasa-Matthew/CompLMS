using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Text.Json;
using LabMonitor.Core.Communication;
using LabMonitor.Core.Configuration;
using LabMonitor.Core.Management;
using LabMonitor.Core.Contracts;
using LabMonitor.Core.Normalization;
using LabMonitor.Core.Security;
using LabMonitor.Core.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LabMonitor.Infrastructure.Communication;

/// <summary>
/// HTTPS implementation of <see cref="IAgentApiClient"/>. Certificate validation is left to
/// the platform defaults (never overridden), redirects are disabled, request and response
/// sizes are bounded, and every network failure is converted into an <see cref="ApiResult"/>.
/// </summary>
public sealed class HttpAgentApiClient(
    IHttpClientFactory httpClientFactory,
    IOptions<AgentOptions> options,
    IDeviceCredentialProvider credentials,
    AgentRuntimeInfo runtime,
    TimeProvider timeProvider,
    ILogger<HttpAgentApiClient> logger, SoftwareScanPolicy? scanPolicy = null) : IAgentApiClient, IEnrollmentClient, IManagementApiClient, IArtifactDownloader
{
    public const string HttpClientName = "LabMonitorApi";
    public const int MaxResponseBytes = 64 * 1024;
    internal const int CompressionThresholdBytes = 1024;
    private static readonly TimeSpan ClockSkewWarning = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MaxRetryAfter = TimeSpan.FromHours(1);

    public Task<ApiResult> SendHeartbeatAsync(HeartbeatRequest request, CancellationToken cancellationToken) =>
        PostAsync(ApiRoutes.Heartbeat, request, authenticate: true, ReadAcknowledgementResultAsync, cancellationToken);

    public Task<ApiResult> SendInventoryAsync(InventoryReport report, CancellationToken cancellationToken) =>
        PostAsync(ApiRoutes.Inventory, report, authenticate: true, ReadAcknowledgementResultAsync, cancellationToken);

    public Task<ApiResult> SendTelemetryAsync(TelemetryReport report, CancellationToken cancellationToken) =>
        PostAsync(ApiRoutes.Telemetry, report, authenticate: true, ReadAcknowledgementResultAsync, cancellationToken);

    public async Task<PollResult> PollAsync(ManagementPollRequest request, CancellationToken cancellationToken)
    {
        ManagementPollResponse? response = null;
        var result = await PostAsync(ManagementRoutes.Poll, request, authenticate: true, async (http, status, ct) =>
        {
            var body = await ReadJsonBodyAsync(http, ct).ConfigureAwait(false);
            if (body is null) return ApiResult.Success(status);
            try
            {
                response = JsonSerializer.Deserialize<ManagementPollResponse>(body, AgentJson.Options);
                return ApiResult.Success(status);
            }
            catch (JsonException)
            {
                return ApiResult.Transient("Server returned a malformed management response", status);
            }
        }, cancellationToken).ConfigureAwait(false);
        return new PollResult(result, result.IsSuccess ? response : null);
    }

    public Task<ApiResult> AcknowledgeAsync(Guid taskId, TaskLeaseRequest request, CancellationToken cancellationToken) =>
        PostAsync(ManagementRoutes.Acknowledge(taskId), request, authenticate: true, ReadAcknowledgementResultAsync, cancellationToken);

    public Task<ApiResult> ReportProgressAsync(Guid taskId, TaskProgressRequest request, CancellationToken cancellationToken) =>
        PostAsync(ManagementRoutes.Progress(taskId), request, authenticate: true, ReadAcknowledgementResultAsync, cancellationToken);

    public Task<ApiResult> ReportResultAsync(Guid taskId, TaskResultRequest request, CancellationToken cancellationToken) =>
        PostAsync(ManagementRoutes.Result(taskId), request, authenticate: true, ReadAcknowledgementResultAsync, cancellationToken);

    /// <summary>Streams the installer for a leased task into <paramref name="destination"/>, refusing more than <paramref name="maxBytes"/>.</summary>
    public Task<ApiResult> DownloadAsync(Guid taskId, Guid leaseId, Stream destination, long maxBytes, CancellationToken cancellationToken) =>
        PostAsync(ManagementRoutes.Artifact(taskId), new TaskLeaseRequest(leaseId), authenticate: true, async (http, status, ct) =>
        {
            if (status != (int)HttpStatusCode.OK) return ApiResult.Rejected("Unexpected installer download response.", status);
            if (http.Content.Headers.ContentLength is { } length && length > maxBytes) return ApiResult.Rejected("The installer is larger than approved.", status);
            await using var body = await http.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await body.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > maxBytes) return ApiResult.Rejected("The installer is larger than approved.", status);
                await destination.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            }
            await destination.FlushAsync(ct).ConfigureAwait(false);
            return ApiResult.Success(status);
        }, cancellationToken);

    public async Task<EnrollmentResult> EnrollAsync(EnrollmentRequest request, CancellationToken cancellationToken)
    {
        EnrollmentResponse? response = null;
        var result = await PostAsync(
            ApiRoutes.Enroll,
            request,
            authenticate: false,
            async (http, status, ct) =>
            {
                response = await ReadEnrollmentResponseAsync(http, ct).ConfigureAwait(false);
                return response is null
                    ? ApiResult.Transient("Server returned an invalid enrollment response", status)
                    : ApiResult.Success(status);
            },
            cancellationToken).ConfigureAwait(false);
        return new EnrollmentResult(result, result.IsSuccess ? response : null);
    }

    /// <summary>Base URL with a guaranteed trailing slash, or null when not configured/invalid.</summary>
    public static Uri? ResolveBaseUri(string? serverUrl)
    {
        if (string.IsNullOrWhiteSpace(serverUrl) || !Uri.TryCreate(serverUrl.Trim(), UriKind.Absolute, out var uri))
        {
            return null;
        }

        return uri.AbsoluteUri.EndsWith('/') ? uri : new Uri(uri.AbsoluteUri + "/");
    }

    private async Task<ApiResult> PostAsync<T>(
        string route,
        T payload,
        bool authenticate,
        Func<HttpResponseMessage, int, CancellationToken, Task<ApiResult>> onSuccess,
        CancellationToken cancellationToken)
    {
        var agent = options.Value;
        var baseUri = ResolveBaseUri(agent.ServerUrl);
        if (baseUri is null)
        {
            return ApiResult.NotConfigured();
        }

        var json = JsonSerializer.SerializeToUtf8Bytes(payload, AgentJson.Options);
        if (json.Length > agent.MaxRequestBodyBytes)
        {
            return ApiResult.Rejected($"Payload of {json.Length} bytes exceeds MaxRequestBodyBytes ({agent.MaxRequestBodyBytes}).");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, route))
        {
            Content = CreateContent(json, agent.CompressRequests),
        };
        request.Headers.Add("X-LabMonitor-Agent-Version", runtime.AgentVersion);
        if (route == ApiRoutes.Heartbeat && scanPolicy is not null)
            request.Headers.Add("X-LabMonitor-Scan-Seconds", ((int)scanPolicy.Interval.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture));

        var credential = authenticate ? await credentials.GetAsync(cancellationToken).ConfigureAwait(false) : null;
        if (credential is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue(credential.Scheme, credential.Token);
        }

        try
        {
            var client = httpClientFactory.CreateClient(HttpClientName);
            using var response = await client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            var status = (int)response.StatusCode;
            // Preserve the monitoring protocol's historical duplicate-report semantics only
            // on monitoring routes. A management conflict means the server refused the lease.
            var monitoringRoute = route is ApiRoutes.Heartbeat or ApiRoutes.Inventory or ApiRoutes.Telemetry;
            var outcome = ApiResultClassifier.Classify(response.StatusCode, duplicateReportIsSuccess: monitoringRoute);
            switch (outcome)
            {
                case ApiOutcome.Success:
                    var result = await onSuccess(response, status, cancellationToken).ConfigureAwait(false);
                    if (route == ApiRoutes.Heartbeat && result.IsSuccess && response.Headers.TryGetValues("X-LabMonitor-Scan-Minutes", out var values)
                        && int.TryParse(values.FirstOrDefault(), out var minutes))
                        scanPolicy?.Apply(minutes);
                    return result;
                case ApiOutcome.AuthenticationFailure:
                    return new ApiResult(ApiOutcome.AuthenticationFailure, status, GetRetryAfter(response), $"HTTP {status}: device not authorized");
                case ApiOutcome.Rejected:
                    return ApiResult.Rejected($"HTTP {status} {TextNormalizer.ForLog(response.ReasonPhrase, 80)}", status);
                default:
                    return ApiResult.Transient($"HTTP {status} {TextNormalizer.ForLog(response.ReasonPhrase, 80)}", status, GetRetryAfter(response));
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ApiResult.Transient($"Request timed out after {agent.RequestTimeout.TotalSeconds:0} s");
        }
        catch (HttpRequestException ex)
        {
            return ApiResult.Transient(Describe(ex));
        }
        catch (Exception ex) when (ex is IOException or AuthenticationException)
        {
            return ApiResult.Transient($"{ex.GetType().Name}: {TextNormalizer.ForLog(ex.Message)}");
        }
    }

    private static ByteArrayContent CreateContent(byte[] json, bool compress)
    {
        ByteArrayContent content;
        if (compress && json.Length >= CompressionThresholdBytes)
        {
            using var buffer = new MemoryStream();
            using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
            {
                gzip.Write(json);
            }

            content = new ByteArrayContent(buffer.ToArray());
            content.Headers.ContentEncoding.Add("gzip");
        }
        else
        {
            content = new ByteArrayContent(json);
        }

        content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        return content;
    }

    private async Task<ApiResult> ReadAcknowledgementResultAsync(HttpResponseMessage response, int status, CancellationToken cancellationToken) =>
        ApiResult.Success(status, await ReadAcknowledgementAsync(response, cancellationToken).ConfigureAwait(false));

    /// <summary>Reads and validates an optional JSON acknowledgement; anything unexpected is ignored, not trusted.</summary>
    private async Task<ServerAcknowledgement?> ReadAcknowledgementAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var body = await ReadJsonBodyAsync(response, cancellationToken).ConfigureAwait(false);
        if (body is null)
        {
            return null;
        }

        try
        {
            var ack = JsonSerializer.Deserialize<ServerAcknowledgement>(body, AgentJson.Options);
            if (ack?.ServerTimeUtc is { } serverTime)
            {
                var skew = serverTime - timeProvider.GetUtcNow();
                if (skew.Duration() > ClockSkewWarning)
                {
                    logger.LogWarning("Local clock differs from server by {Skew}. Check Windows time synchronization.", skew);
                }
            }

            return ack is null ? null : ack with { Message = TextNormalizer.Clean(ack.Message, 200) };
        }
        catch (JsonException ex)
        {
            logger.LogWarning("Server returned malformed JSON acknowledgement: {Reason}", TextNormalizer.ForLog(ex.Message));
            return null;
        }
    }

    private async Task<EnrollmentResponse?> ReadEnrollmentResponseAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var body = await ReadJsonBodyAsync(response, cancellationToken).ConfigureAwait(false);
        if (body is null)
        {
            return null;
        }

        try
        {
            var parsed = EnrollmentResponseValidator.Validate(JsonSerializer.Deserialize<EnrollmentResponse>(body, AgentJson.Options));
            if (parsed is null)
            {
                logger.LogWarning("Server enrollment response is missing fields or contains invalid values; it was ignored.");
            }

            return parsed;
        }
        catch (JsonException)
        {
            // The message could echo part of the body, which may contain the credential.
            logger.LogWarning("Server returned malformed JSON in the enrollment response.");
            return null;
        }
        finally
        {
            Array.Clear(body);
        }
    }

    /// <returns>The JSON body, or null when it is empty, not JSON or larger than <see cref="MaxResponseBytes"/>.</returns>
    private async Task<byte[]?> ReadJsonBodyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var contentType = response.Content.Headers.ContentType?.MediaType;
        if (response.StatusCode == HttpStatusCode.NoContent
            || contentType is null
            || !contentType.Contains("json", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (response.Content.Headers.ContentLength > MaxResponseBytes)
        {
            logger.LogWarning("Ignoring oversized server response ({Length} bytes).", response.Content.Headers.ContentLength);
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var buffer = new byte[MaxResponseBytes + 1];
        var total = 0;
        int read;
        while (total < buffer.Length && (read = await stream.ReadAsync(buffer.AsMemory(total), cancellationToken).ConfigureAwait(false)) > 0)
        {
            total += read;
        }

        if (total > MaxResponseBytes)
        {
            logger.LogWarning("Ignoring oversized server response (> {Limit} bytes).", MaxResponseBytes);
            return null;
        }

        return total == 0 ? null : buffer[..total];
    }

    private TimeSpan? GetRetryAfter(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        var delay = header?.Delta ?? (header?.Date is { } date ? date - timeProvider.GetUtcNow() : null);
        if (delay is null || delay <= TimeSpan.Zero)
        {
            return null;
        }

        return delay > MaxRetryAfter ? MaxRetryAfter : delay;
    }

    private static string Describe(HttpRequestException ex) => ex.HttpRequestError switch
    {
        HttpRequestError.NameResolutionError => "DNS resolution failed",
        HttpRequestError.ConnectionError => "Connection failed (server unreachable or refused)",
        HttpRequestError.SecureConnectionError => "TLS handshake failed (certificate not trusted, expired or name mismatch)",
        HttpRequestError.ProxyTunnelError => "Proxy tunnel failed",
        HttpRequestError.ResponseEnded => "Server closed the connection",
        HttpRequestError.ConfigurationLimitExceeded => "Response exceeded configured limits",
        _ => $"HTTP request failed: {TextNormalizer.ForLog(ex.Message)}",
    };
}
