using LabMonitor.Core.Contracts;
using LabMonitor.Core.Models;

namespace LabMonitor.Core.Services;

public sealed record AgentStatusSnapshot(
    AgentStatus Status,
    IReadOnlyList<string> Reasons,
    string? HardwareFingerprint,
    string? SoftwareFingerprint);

/// <summary>
/// In-memory summary of the agent's latest observations, used to build heartbeats without
/// re-running any collector.
/// </summary>
public sealed class AgentStatusTracker
{
    public const double LowDiskUsagePercent = 95.0;

    private readonly Lock _gate = new();
    private string? _hardwareFingerprint;
    private string? _softwareFingerprint;
    private int _hardwareIssues;
    private int _softwareIssues;
    private bool _lowDiskSpace;

    public void RecordHardware(string? fingerprint, int issueCount)
    {
        lock (_gate)
        {
            _hardwareFingerprint = fingerprint ?? _hardwareFingerprint;
            _hardwareIssues = issueCount;
        }
    }

    /// <param name="fingerprint">Null when collection failed; the previous fingerprint is kept.</param>
    public void RecordSoftware(string? fingerprint, int issueCount)
    {
        lock (_gate)
        {
            _softwareFingerprint = fingerprint ?? _softwareFingerprint;
            _softwareIssues = issueCount;
        }
    }

    public void RecordSample(PerformanceSample sample)
    {
        var low = sample.Disks.Any(d => d.UsagePercent >= LowDiskUsagePercent);
        lock (_gate)
        {
            _lowDiskSpace = low;
        }
    }

    public AgentStatusSnapshot Snapshot(int pendingQueueItems, int queueBacklogThreshold)
    {
        lock (_gate)
        {
            var reasons = new List<string>();
            if (_hardwareIssues + _softwareIssues > 0)
            {
                reasons.Add("collector-issues");
            }

            if (_lowDiskSpace)
            {
                reasons.Add("low-disk-space");
            }

            if (pendingQueueItems > queueBacklogThreshold)
            {
                reasons.Add("queue-backlog");
            }

            return new AgentStatusSnapshot(
                reasons.Count == 0 ? AgentStatus.Healthy : AgentStatus.Degraded,
                reasons,
                _hardwareFingerprint,
                _softwareFingerprint);
        }
    }
}
