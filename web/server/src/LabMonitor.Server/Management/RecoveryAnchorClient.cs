using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LabMonitor.Server.Management;

/// <summary>
/// Bounded authenticated anchor transport. It provides no recovery authorization itself:
/// caller must coordinate PostgreSQL, key history and anchor state before enabling dispatch.
/// </summary>
public sealed class RecoveryAnchorClient
{
    private const int MaxResponseBytes = 65536;
    private static readonly HttpClient Client = new(new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(2) })
    {
        Timeout = TimeSpan.FromSeconds(5)
    };
    private static readonly string[] Fields = ["installation", "epoch", "sequence", "generation", "revoked", "keyHash"];
    private readonly Uri? baseUri;
    private readonly string? token;
    private readonly Guid installation;
    private readonly HttpClient transport;

    public sealed record State(Guid Installation, long Epoch, long Sequence, Guid Generation, IReadOnlyList<string>? Revoked = null, string? KeyHash = null);
    public sealed record ReadResult(State? Value, string Status);

    public RecoveryAnchorClient(ServerOptions options, HttpClient? transport = null)
    {
        this.transport = transport ?? Client;
        installation = options.RecoveryInstallationId;
        token = options.RecoveryAnchorToken;
        if (Uri.TryCreate(options.RecoveryAnchorUrl, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && IPAddress.TryParse(uri.Host, out var ip) && IPAddress.IsLoopback(ip))) &&
            string.IsNullOrEmpty(uri.UserInfo) && uri.AbsolutePath == "/" && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) &&
            token is not null && Regex.IsMatch(token, "\\A[A-Za-z0-9_-]{43,256}\\z", RegexOptions.CultureInvariant) && installation != Guid.Empty)
            baseUri = uri;
    }

    public Task<ReadResult> ReadAsync(CancellationToken ct) => SendAsync(HttpMethod.Get, "v1/anchor", null, ct);

    public async Task<ReadResult> CompareAndSetAsync(State expected, State desired, CancellationToken ct)
    {
        if (!Valid(expected) || !Valid(desired) || expected.Installation != installation || desired.Installation != installation ||
            desired.Epoch < expected.Epoch || desired.Sequence < expected.Sequence ||
            (desired.Generation != expected.Generation && desired.Epoch <= expected.Epoch) ||
            expected.Revoked!.Except(desired.Revoked!, StringComparer.Ordinal).Any() ||
            ((!expected.Revoked!.SequenceEqual(desired.Revoked!, StringComparer.Ordinal) || expected.KeyHash != desired.KeyHash) && desired.Sequence <= expected.Sequence))
            return new ReadResult(null, "InvalidRequest");
        var result = await SendAsync(HttpMethod.Post, "v1/anchor/compare-and-set", new { expected, desired }, ct);
        return result.Value is { } value && !Same(value, desired) ? new ReadResult(null, "InvalidResponse") : result;
    }

    private async Task<ReadResult> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        if (baseUri is null) return new(null, "NotConfigured");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        using var request = new HttpRequestMessage(method, new Uri(baseUri, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            request.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }
        try
        {
            using var response = await transport.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode == HttpStatusCode.Conflict) return new(null, "Conflict");
            if (!response.IsSuccessStatusCode) return new(null, "Unavailable");
            if (response.Content.Headers.ContentLength > MaxResponseBytes) return new(null, "InvalidResponse");
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var buffer = new MemoryStream();
            var bytes = new byte[1024];
            int read;
            while ((read = await stream.ReadAsync(bytes, timeout.Token)) > 0)
            {
                if (buffer.Length + read > MaxResponseBytes) return new(null, "InvalidResponse");
                buffer.Write(bytes, 0, read);
            }
            using var json = JsonDocument.Parse(buffer.ToArray(), new JsonDocumentOptions { MaxDepth = 2 });
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new(null, "InvalidResponse");
            var names = root.EnumerateObject().Select(p => p.Name).ToArray();
            if (names.Length != Fields.Length || names.Distinct(StringComparer.Ordinal).Count() != Fields.Length || names.Except(Fields, StringComparer.Ordinal).Any())
                return new(null, "InvalidResponse");
            var state = new State(root.GetProperty("installation").GetGuid(), root.GetProperty("epoch").GetInt64(),
                root.GetProperty("sequence").GetInt64(), root.GetProperty("generation").GetGuid(),
                root.GetProperty("revoked").EnumerateArray().Select(k => k.GetString() ?? "").ToArray(), root.GetProperty("keyHash").GetString());
            return Valid(state) && state.Installation == installation ? new(state, "Available") : new(null, "InvalidResponse");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or FormatException or InvalidOperationException or OverflowException or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return new(null, "Unavailable");
        }
    }

    private static bool Valid(State state) => state.Installation != Guid.Empty && state.Epoch >= 0 && state.Sequence >= 0 &&
        state.Revoked is { Count: <= 256 } && state.Revoked.All(k => k is not null && k.Length == 64 && k.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F')) &&
        state.Revoked.SequenceEqual(state.Revoked.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal), StringComparer.Ordinal) &&
        state.KeyHash is { Length: 64 } && state.KeyHash.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');

    private static bool Same(State left, State right) => left.Installation == right.Installation && left.Epoch == right.Epoch &&
        left.Sequence == right.Sequence && left.Generation == right.Generation && left.KeyHash == right.KeyHash && left.Revoked!.SequenceEqual(right.Revoked!, StringComparer.Ordinal);
}
