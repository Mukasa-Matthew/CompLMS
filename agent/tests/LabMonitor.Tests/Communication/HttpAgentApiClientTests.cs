using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LabMonitor.Core.Communication;
using LabMonitor.Core.Configuration;
using LabMonitor.Core.Contracts;
using LabMonitor.Core.Models;
using LabMonitor.Core.Security;
using LabMonitor.Infrastructure.Communication;
using LabMonitor.Infrastructure.Security;
using LabMonitor.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LabMonitor.Tests.Communication;

public class HttpAgentApiClientTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Posts_heartbeat_json_to_versioned_route()
    {
        var handler = FakeHttpHandler.Returning(() => new HttpResponseMessage(HttpStatusCode.OK));

        var result = await CreateClient(handler).SendHeartbeatAsync(Heartbeat(), Ct);

        Assert.True(result.IsSuccess);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://server.example/root/api/v1/agents/heartbeat", request.Uri.ToString());
        Assert.Contains("\"installationId\"", request.DecodedBody(), StringComparison.Ordinal);
        Assert.False(request.Headers.ContainsKey("Authorization"));
    }

    // On management routes a 409 means the server refused the lease or the task; it is never a duplicate-success.
    [Fact]
    public async Task Management_conflict_is_a_rejection_not_a_success()
    {
        var client = CreateClient(FakeHttpHandler.Returning(() => new HttpResponseMessage(HttpStatusCode.Conflict)));
        var lease = new LabMonitor.Core.Management.TaskLeaseRequest(Guid.NewGuid());

        var ack = await client.AcknowledgeAsync(Guid.NewGuid(), lease, Ct);
        var progress = await client.ReportProgressAsync(Guid.NewGuid(), new LabMonitor.Core.Management.TaskProgressRequest(lease.LeaseId, 10, "x"), Ct);
        var result = await client.ReportResultAsync(Guid.NewGuid(), new LabMonitor.Core.Management.TaskResultRequest(lease.LeaseId, "Succeeded", "Completed", null), Ct);

        Assert.All([ack, progress, result], r =>
        {
            Assert.False(r.IsSuccess);
            Assert.Equal(ApiOutcome.Rejected, r.Outcome);
        });
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.NoContent)]
    [InlineData(HttpStatusCode.PartialContent)]
    public async Task Artifact_download_writes_nothing_unless_the_server_answers_200(HttpStatusCode status)
    {
        var client = CreateClient(FakeHttpHandler.Returning(() => new HttpResponseMessage(status)
        {
            Content = new StringContent("{\"error\":\"The version was revoked.\"}", Encoding.UTF8, "application/json"),
        }));
        using var destination = new MemoryStream();

        var result = await client.DownloadAsync(Guid.NewGuid(), Guid.NewGuid(), destination, 1024, Ct);

        Assert.False(result.IsSuccess);
        Assert.Equal(0, destination.Length);
    }

    [Fact]
    public async Task Duplicate_inventory_and_telemetry_reports_remain_successful()
    {
        var client = CreateClient(FakeHttpHandler.Returning(() => new HttpResponseMessage(HttpStatusCode.Conflict)));
        var inventory = new InventoryReport { ReportId = Guid.NewGuid(), InstallationId = Guid.NewGuid(), Hostname = "lab-pc", AgentVersion = "test", CollectedAtUtc = DateTimeOffset.UtcNow, Section = InventorySection.Hardware, Fingerprint = "test" };
        Assert.True((await client.SendInventoryAsync(inventory, Ct)).IsSuccess);
        Assert.True((await client.SendTelemetryAsync(Telemetry(1), Ct)).IsSuccess);
    }

    [Fact]
    public async Task Artifact_download_streams_the_body_on_200()
    {
        var bytes = new byte[] { 1, 2, 3, 4 };
        var client = CreateClient(FakeHttpHandler.Returning(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }));
        using var destination = new MemoryStream();

        var result = await client.DownloadAsync(Guid.NewGuid(), Guid.NewGuid(), destination, 1024, Ct);

        Assert.True(result.IsSuccess);
        Assert.Equal(bytes, destination.ToArray());
    }

    [Fact]
    public async Task Large_payloads_are_gzip_compressed()
    {
        var handler = FakeHttpHandler.Returning(() => new HttpResponseMessage(HttpStatusCode.Accepted));
        var report = Telemetry(sampleCount: 50);

        await CreateClient(handler).SendTelemetryAsync(report, Ct);

        var request = Assert.Single(handler.Requests);
        Assert.Contains("gzip", request.ContentEncoding);
        var decoded = JsonSerializer.Deserialize<TelemetryReport>(request.DecodedBody(), Core.Serialization.AgentJson.Options);
        Assert.Equal(50, decoded!.Samples.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, ApiOutcome.TransientFailure)]
    [InlineData(HttpStatusCode.InternalServerError, ApiOutcome.TransientFailure)]
    [InlineData(HttpStatusCode.TooManyRequests, ApiOutcome.TransientFailure)]
    [InlineData(HttpStatusCode.NotFound, ApiOutcome.TransientFailure)]
    [InlineData(HttpStatusCode.Redirect, ApiOutcome.TransientFailure)]
    [InlineData(HttpStatusCode.Unauthorized, ApiOutcome.AuthenticationFailure)]
    [InlineData(HttpStatusCode.Forbidden, ApiOutcome.AuthenticationFailure)]
    [InlineData(HttpStatusCode.BadRequest, ApiOutcome.Rejected)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, ApiOutcome.Rejected)]
    [InlineData(HttpStatusCode.UnprocessableEntity, ApiOutcome.Rejected)]
    [InlineData(HttpStatusCode.Conflict, ApiOutcome.Success)]
    [InlineData(HttpStatusCode.NoContent, ApiOutcome.Success)]
    public async Task Status_codes_are_classified(HttpStatusCode status, ApiOutcome expected)
    {
        var result = await CreateClient(FakeHttpHandler.Returning(() => new HttpResponseMessage(status))).SendHeartbeatAsync(Heartbeat(), Ct);

        Assert.Equal(expected, result.Outcome);
    }

    [Fact]
    public async Task Retry_after_is_honoured_and_capped()
    {
        var handler = FakeHttpHandler.Returning(() =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromHours(10));
            return response;
        });

        var result = await CreateClient(handler).SendHeartbeatAsync(Heartbeat(), Ct);

        Assert.Equal(TimeSpan.FromHours(1), result.RetryAfter);
    }

    [Fact]
    public async Task Dns_failure_is_transient_and_does_not_throw()
    {
        var handler = FakeHttpHandler.Throwing(new HttpRequestException(HttpRequestError.NameResolutionError, "No such host"));

        var result = await CreateClient(handler).SendHeartbeatAsync(Heartbeat(), Ct);

        Assert.Equal(ApiOutcome.TransientFailure, result.Outcome);
        Assert.Equal("DNS resolution failed", result.Detail);
    }

    [Fact]
    public async Task Tls_failure_is_reported_clearly()
    {
        var handler = FakeHttpHandler.Throwing(new HttpRequestException(HttpRequestError.SecureConnectionError, "The remote certificate is invalid"));

        var result = await CreateClient(handler).SendHeartbeatAsync(Heartbeat(), Ct);

        Assert.Equal(ApiOutcome.TransientFailure, result.Outcome);
        Assert.Contains("TLS", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Timeout_is_transient()
    {
        var handler = new FakeHttpHandler(async (_, token) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        var result = await CreateClient(handler, timeout: TimeSpan.FromMilliseconds(100)).SendHeartbeatAsync(Heartbeat(), Ct);

        Assert.Equal(ApiOutcome.TransientFailure, result.Outcome);
        Assert.Contains("timed out", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_server_url_sends_nothing()
    {
        var handler = FakeHttpHandler.Returning(() => new HttpResponseMessage(HttpStatusCode.OK));

        var result = await CreateClient(handler, serverUrl: "").SendHeartbeatAsync(Heartbeat(), Ct);

        Assert.Equal(ApiOutcome.NotConfigured, result.Outcome);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Oversized_payload_is_rejected_before_sending()
    {
        var handler = FakeHttpHandler.Returning(() => new HttpResponseMessage(HttpStatusCode.OK));
        var options = new AgentOptions { ServerUrl = "https://server.example/", MaxRequestBodyBytes = 64 * 1024 };

        var result = await CreateClient(handler, options: options).SendTelemetryAsync(Telemetry(sampleCount: 2000), Ct);

        Assert.Equal(ApiOutcome.Rejected, result.Outcome);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Valid_acknowledgement_is_parsed_and_sanitized()
    {
        var handler = FakeHttpHandler.Returning(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"accepted\":true,\"serverTimeUtc\":\"2026-10-01T10:00:00Z\",\"message\":\"ok\\r\\nINJECTED\"}", Encoding.UTF8, "application/json"),
        });

        var result = await CreateClient(handler).SendHeartbeatAsync(Heartbeat(), Ct);

        Assert.True(result.Acknowledgement!.Accepted);
        Assert.DoesNotContain('\n', result.Acknowledgement.Message!);
    }

    [Fact]
    public async Task Malformed_or_oversized_acknowledgement_is_ignored_but_delivery_counts_as_success()
    {
        var malformed = FakeHttpHandler.Returning(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{not json", Encoding.UTF8, "application/json"),
        });
        var oversized = FakeHttpHandler.Returning(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($"{{\"message\":\"{new string('x', 100_000)}\"}}", Encoding.UTF8, "application/json"),
        });

        var first = await CreateClient(malformed).SendHeartbeatAsync(Heartbeat(), Ct);
        var second = await CreateClient(oversized).SendHeartbeatAsync(Heartbeat(), Ct);

        Assert.True(first.IsSuccess);
        Assert.Null(first.Acknowledgement);
        Assert.True(second.IsSuccess);
        Assert.Null(second.Acknowledgement);
    }

    [Fact]
    public async Task Device_credential_is_sent_when_available()
    {
        var handler = FakeHttpHandler.Returning(() => new HttpResponseMessage(HttpStatusCode.OK));
        var client = new HttpAgentApiClient(
            new FakeHttpClientFactory(handler),
            Options.Create(new AgentOptions { ServerUrl = "https://server.example/" }),
            new StaticCredential(new DeviceCredential("Bearer", "per-device-token")),
            Runtime,
            TimeProvider.System,
            NullLogger<HttpAgentApiClient>.Instance);

        await client.SendHeartbeatAsync(Heartbeat(), Ct);

        Assert.Equal("Bearer per-device-token", handler.Requests[0].Headers["Authorization"]);
    }

    [Fact]
    public void Credential_to_string_is_redacted()
    {
        Assert.DoesNotContain("secret", new DeviceCredential("Bearer", "secret").ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://host/", "https://host/")]
    [InlineData("https://host/base", "https://host/base/")]
    [InlineData("", null)]
    [InlineData("nonsense", null)]
    public void Base_uri_gets_trailing_slash(string input, string? expected)
    {
        Assert.Equal(expected, HttpAgentApiClient.ResolveBaseUri(input)?.ToString());
    }

    internal static readonly AgentRuntimeInfo Runtime = new("0.1.0", "Production", false, false, DateTimeOffset.UtcNow);

    internal static HttpAgentApiClient CreateClient(
        FakeHttpHandler handler, TimeSpan? timeout = null, string serverUrl = "https://server.example/root", AgentOptions? options = null) =>
        new(
            new FakeHttpClientFactory(handler, timeout),
            Options.Create(options ?? new AgentOptions { ServerUrl = serverUrl }),
            new NullDeviceCredentialProvider(),
            Runtime,
            TimeProvider.System,
            NullLogger<HttpAgentApiClient>.Instance);

    internal static HeartbeatRequest Heartbeat() => new()
    {
        InstallationId = Guid.NewGuid(),
        Hostname = "LAB1-PC-017",
        AgentVersion = "0.1.0",
        TimestampUtc = DateTimeOffset.UtcNow,
        UptimeSeconds = 12345,
    };

    internal static TelemetryReport Telemetry(int sampleCount) => new()
    {
        ReportId = Guid.NewGuid(),
        InstallationId = Guid.NewGuid(),
        Hostname = "LAB1-PC-017",
        AgentVersion = "0.1.0",
        Samples = Enumerable.Range(0, sampleCount).Select(i => new PerformanceSample
        {
            TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-i),
            CpuPercent = 12.5,
            MemoryTotalBytes = 8UL << 30,
            MemoryAvailableBytes = 3UL << 30,
            MemoryUsagePercent = 62.5,
            UptimeSeconds = 1000 + i,
            Disks = [new DiskUsageSample("C:\\", 256UL << 30, 100UL << 30, 60.9)],
        }).ToArray(),
    };

    private sealed class StaticCredential(DeviceCredential credential) : IDeviceCredentialProvider
    {
        public Task<DeviceCredential?> GetAsync(CancellationToken cancellationToken) => Task.FromResult<DeviceCredential?>(credential);
    }
}
