using System.Collections.Concurrent;
using System.Text.Json;
using LabMonitor.Core.Contracts;
using LabMonitor.Core.Serialization;

namespace LabMonitor.DevReceiver;

/// <summary>
/// Saves received payloads under {OutputDirectory}/{installationId}/ for inspection and
/// keeps a small in-memory summary for GET /. File names derive only from validated GUIDs
/// and enums, never from agent-supplied strings.
/// </summary>
internal sealed class ReceiverStore
{
    private const int MaxRememberedReportIds = 10_000;

    private readonly string _root;
    private readonly ConcurrentDictionary<Guid, AgentSummary> _agents = new();
    private readonly ConcurrentDictionary<Guid, byte> _reportIds = new();
    private readonly ConcurrentQueue<Guid> _reportIdOrder = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    public ReceiverStore(IConfiguration configuration, IHostEnvironment environment)
    {
        var configured = configuration.GetValue("Receiver:OutputDirectory", "received")!;
        _root = Path.GetFullPath(Path.IsPathRooted(configured) ? configured : Path.Combine(environment.ContentRootPath, configured));
        Directory.CreateDirectory(_root);
    }

    public string Root => _root;

    public IReadOnlyCollection<AgentSummary> Agents => [.. _agents.Values.OrderBy(a => a.Hostname)];

    /// <summary>Returns false when the report ID was already received (agent retry after a lost response).</summary>
    public bool TryRegisterReport(Guid reportId)
    {
        if (!_reportIds.TryAdd(reportId, 0))
        {
            return false;
        }

        _reportIdOrder.Enqueue(reportId);
        while (_reportIdOrder.Count > MaxRememberedReportIds && _reportIdOrder.TryDequeue(out var old))
        {
            _reportIds.TryRemove(old, out _);
        }

        return true;
    }

    public async Task SaveHeartbeatAsync(HeartbeatRequest heartbeat, CancellationToken cancellationToken)
    {
        var summary = Touch(heartbeat.InstallationId, heartbeat.Hostname, heartbeat.AgentVersion);
        summary.LastHeartbeatUtc = DateTimeOffset.UtcNow;
        summary.Status = heartbeat.Status.ToString();
        summary.PendingQueueItems = heartbeat.PendingQueueItems;
        summary.Heartbeats++;
        await WriteAsync(heartbeat.InstallationId, "heartbeat-latest.json", heartbeat, cancellationToken);
    }

    public async Task SaveInventoryAsync(InventoryReport report, CancellationToken cancellationToken)
    {
        var summary = Touch(report.InstallationId, report.Hostname, report.AgentVersion);
        if (report.Section == InventorySection.Hardware)
        {
            summary.HardwareReports++;
        }
        else
        {
            summary.SoftwareReports++;
        }

        var section = report.Section.ToString().ToLowerInvariant();
        var stamp = report.CollectedAtUtc.UtcDateTime.ToString("yyyyMMdd-HHmmss");
        await WriteAsync(report.InstallationId, $"inventory-{section}-latest.json", report, cancellationToken);
        await WriteAsync(report.InstallationId, Path.Combine("history", $"inventory-{section}-{stamp}-{report.ReportId:N}.json"), report, cancellationToken);
    }

    public async Task SaveTelemetryAsync(TelemetryReport report, CancellationToken cancellationToken)
    {
        var summary = Touch(report.InstallationId, report.Hostname, report.AgentVersion);
        summary.TelemetrySamples += report.Samples.Count;

        var lines = string.Concat(report.Samples.Select(s => JsonSerializer.Serialize(s, AgentJson.Options) + Environment.NewLine));
        var path = PathFor(report.InstallationId, "telemetry.jsonl");
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await File.AppendAllTextAsync(path, lines, cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private AgentSummary Touch(Guid installationId, string hostname, string agentVersion)
    {
        var summary = _agents.GetOrAdd(installationId, id => new AgentSummary { InstallationId = id });
        summary.Hostname = hostname;
        summary.AgentVersion = agentVersion;
        summary.LastSeenUtc = DateTimeOffset.UtcNow;
        return summary;
    }

    private async Task WriteAsync<T>(Guid installationId, string relativePath, T payload, CancellationToken cancellationToken)
    {
        var path = PathFor(installationId, relativePath);
        await File.WriteAllBytesAsync(path, JsonSerializer.SerializeToUtf8Bytes(payload, AgentJson.Indented), cancellationToken);
    }

    private string PathFor(Guid installationId, string relativePath)
    {
        var path = Path.Combine(_root, installationId.ToString("D"), relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }
}

internal sealed class AgentSummary
{
    public Guid InstallationId { get; init; }

    public string Hostname { get; set; } = "";

    public string AgentVersion { get; set; } = "";

    public DateTimeOffset LastSeenUtc { get; set; }

    public DateTimeOffset? LastHeartbeatUtc { get; set; }

    public string? Status { get; set; }

    public int PendingQueueItems { get; set; }

    public long Heartbeats { get; set; }

    public long HardwareReports { get; set; }

    public long SoftwareReports { get; set; }

    public long TelemetrySamples { get; set; }
}
