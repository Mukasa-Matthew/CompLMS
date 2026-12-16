using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace LabMonitor.Server.SoftwareCatalog;

/// <summary>Explicit malware scan states. Only <see cref="Clean"/> with a fresh database can satisfy an approval gate.</summary>
public static class MalwareStatuses
{
    public const string ScannerUnavailable = "ScannerUnavailable";
    public const string Pending = "Pending";
    public const string Clean = "Clean";
    public const string Infected = "Infected";
    /// <summary>The scanner answered, but its signature database is older than the allowed age.</summary>
    public const string ScannerOutdated = "ScannerOutdated";
    /// <summary>Larger than the scanner's stream limit (clamd StreamMaxLength).</summary>
    public const string TooLarge = "TooLarge";
    public const string ScanFailed = "ScanFailed";
}

public sealed record ScannerHealth(string Status, string Detail, string? Engine = null, string? DatabaseVersion = null, DateTimeOffset? DatabaseDate = null)
{
    public const string NotConfigured = "NotConfigured";
    public const string Unavailable = "Unavailable";
    public const string Outdated = "Outdated";
    public const string Ready = "Ready";
}

public sealed record MalwareScanResult(string Status, string Detail, string? Signature = null, string? Engine = null, string? DatabaseVersion = null, DateTimeOffset? DatabaseDate = null);

/// <summary>
/// Client for a local ClamAV daemon (clamd). Files are streamed with INSTREAM over a Unix socket or
/// a loopback TCP port; any other address is refused, so installers never leave this server.
/// Every failure is reported as a non-clean state: nothing is treated as clean by default.
/// </summary>
public sealed partial class ClamAvScanner(IOptions<ServerOptions> options, TimeProvider time)
{
    private const int ChunkSize = 64 * 1024;
    private const int MaxReply = 4096;

    public async Task<ScannerHealth> CheckHealthAsync(CancellationToken ct)
    {
        if (Endpoint() is not { } endpoint) return new(ScannerHealth.NotConfigured, "No local ClamAV daemon is configured (LabMonitor:ClamAvSocket or LabMonitor:ClamAvTcp).");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var reply = await CommandAsync(endpoint, "zVERSION\0"u8.ToArray(), null, timeout.Token);
            // Ubuntu ships clamd with the version command disabled; without it the definition age is unknown.
            if (reply.Trim().Equals("COMMAND UNAVAILABLE", StringComparison.Ordinal))
                return new(ScannerHealth.Unavailable, "ClamAV refuses the VERSION command, so the age of its virus definitions cannot be checked. Set 'EnableVersionCommand true' in /etc/clamav/clamd.conf and restart clamav-daemon.");
            if (!TryParseVersion(reply, out var engine, out var database, out var date))
                return new(ScannerHealth.Unavailable, "The scanner returned an unexpected version reply.");
            var maxAge = options.Value.ClamAvMaxSignatureAge;
            if (date is null || time.GetUtcNow() - date > maxAge)
                return new(ScannerHealth.Outdated, $"Signature database {database} is from {date:u}, older than the allowed {maxAge.TotalHours:0} hours. Update it with freshclam.", engine, database, date);
            return new(ScannerHealth.Ready, $"ClamAV {engine}, signature database {database} from {date:u}.", engine, database, date);
        }
        catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return new(ScannerHealth.Unavailable, $"The local ClamAV daemon did not answer ({ex.GetType().Name}).");
        }
    }

    public async Task<MalwareScanResult> ScanAsync(string path, CancellationToken ct)
    {
        var health = await CheckHealthAsync(ct);
        if (health.Status is ScannerHealth.NotConfigured or ScannerHealth.Unavailable) return new(MalwareStatuses.ScannerUnavailable, health.Detail);
        if (health.Status == ScannerHealth.Outdated)
            return new(MalwareStatuses.ScannerOutdated, health.Detail, Engine: health.Engine, DatabaseVersion: health.DatabaseVersion, DatabaseDate: health.DatabaseDate);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(options.Value.ClamAvScanTimeout);
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, ChunkSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var reply = await CommandAsync(Endpoint()!, "zINSTREAM\0"u8.ToArray(), file, timeout.Token);
            var result = Interpret(reply);
            return result with { Engine = health.Engine, DatabaseVersion = health.DatabaseVersion, DatabaseDate = health.DatabaseDate };
        }
        catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return new(MalwareStatuses.ScanFailed, $"The scan did not complete ({ex.GetType().Name}).");
        }
    }

    /// <summary>Maps a clamd INSTREAM reply. Anything unrecognised is a failure, never clean.</summary>
    public static MalwareScanResult Interpret(string reply)
    {
        reply = reply.Trim();
        if (reply == "stream: OK") return new(MalwareStatuses.Clean, "No malware signature matched.");
        if (FoundReply().Match(reply) is { Success: true } found) return new(MalwareStatuses.Infected, $"Malware signature matched: {found.Groups[1].Value}.", found.Groups[1].Value);
        if (reply.Contains("size limit exceeded", StringComparison.OrdinalIgnoreCase))
            return new(MalwareStatuses.TooLarge, "The file is larger than the scanner's stream limit. Raise StreamMaxLength in clamd.conf.");
        return new(MalwareStatuses.ScanFailed, "The scanner returned an error.");
    }

    /// <summary>Parses "ClamAV 1.4.2/27471/Thu Dec 10 08:21:01 2026".</summary>
    public static bool TryParseVersion(string reply, out string? engine, out string? database, out DateTimeOffset? date)
    {
        engine = database = null;
        date = null;
        var match = VersionReply().Match(reply.Trim());
        if (!match.Success) return false;
        engine = match.Groups[1].Value;
        database = match.Groups[2].Value;
        var text = string.Join(' ', match.Groups[3].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (DateTime.TryParseExact(text, "ddd MMM d HH:mm:ss yyyy", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
            date = new DateTimeOffset(parsed, TimeSpan.Zero);
        return true;
    }

    /// <summary>The configured endpoint, or null. A TCP endpoint must be a loopback address.</summary>
    public EndPoint? Endpoint()
    {
        var settings = options.Value;
        if (!string.IsNullOrWhiteSpace(settings.ClamAvSocket) && Path.IsPathFullyQualified(settings.ClamAvSocket))
            return new UnixDomainSocketEndPoint(settings.ClamAvSocket);
        if (!string.IsNullOrWhiteSpace(settings.ClamAvTcp) && IPEndPoint.TryParse(settings.ClamAvTcp, out var ip) && IPAddress.IsLoopback(ip.Address) && ip.Port > 0)
            return ip;
        return null;
    }

    private static async Task<string> CommandAsync(EndPoint endpoint, byte[] command, Stream? body, CancellationToken ct)
    {
        using var socket = new Socket(endpoint.AddressFamily, SocketType.Stream, endpoint is UnixDomainSocketEndPoint ? ProtocolType.Unspecified : ProtocolType.Tcp);
        await socket.ConnectAsync(endpoint, ct);
        await using var stream = new NetworkStream(socket, ownsSocket: false);
        await stream.WriteAsync(command, ct);
        if (body is not null)
        {
            var buffer = new byte[ChunkSize + 4];
            int read;
            while ((read = await body.ReadAsync(buffer.AsMemory(4, ChunkSize), ct)) > 0)
            {
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(buffer, (uint)read);
                await stream.WriteAsync(buffer.AsMemory(0, read + 4), ct);
            }

            await stream.WriteAsync(new byte[4], ct);
        }

        await stream.FlushAsync(ct);
        var reply = new MemoryStream();
        var chunk = new byte[512];
        while (reply.Length < MaxReply)
        {
            var read = await stream.ReadAsync(chunk, ct);
            if (read == 0) break;
            var end = Array.IndexOf(chunk, (byte)0, 0, read);
            reply.Write(chunk, 0, end < 0 ? read : end);
            if (end >= 0) break;
        }

        return Encoding.ASCII.GetString(reply.ToArray());
    }

    [GeneratedRegex(@"^stream: (\S{1,200}) FOUND$")] private static partial Regex FoundReply();
    [GeneratedRegex(@"^ClamAV ([0-9][0-9A-Za-z.\-]{0,40})/([0-9]{1,12})/(.{10,40})$")] private static partial Regex VersionReply();
}
