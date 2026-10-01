using LabMonitor.Core.Configuration;
using LabMonitor.Core.Contracts;
using LabMonitor.Core.Identity;
using LabMonitor.Core.Models;

namespace LabMonitor.Core.Services;

/// <summary>Builds API payloads with the common identity/agent header fields.</summary>
public sealed class PayloadFactory(IAgentIdentityProvider identityProvider, AgentRuntimeInfo runtime, TimeProvider timeProvider)
{
    public static string Hostname => Environment.MachineName;

    public HeartbeatRequest CreateHeartbeat(
        long uptimeSeconds,
        AgentStatusSnapshot status,
        int pendingQueueItems,
        DateTimeOffset? oldestPendingItemUtc)
    {
        var identity = identityProvider.Current;
        return new HeartbeatRequest
        {
            InstallationId = identity.InstallationId,
            DeviceId = identity.DeviceId,
            PreviousInstallationId = identity.PreviousInstallationId,
            Hostname = Hostname,
            AgentVersion = runtime.AgentVersion,
            TimestampUtc = timeProvider.GetUtcNow(),
            UptimeSeconds = uptimeSeconds,
            Status = status.Status,
            StatusReasons = status.Reasons,
            PendingQueueItems = pendingQueueItems,
            OldestPendingItemUtc = oldestPendingItemUtc,
            HardwareFingerprint = status.HardwareFingerprint,
            SoftwareFingerprint = status.SoftwareFingerprint,
        };
    }

    public InventoryReport CreateInventory(
        InventorySection section,
        DateTimeOffset collectedAtUtc,
        string fingerprint,
        string? baselineFingerprint,
        HardwareInventory? hardware,
        SoftwareInventory? software,
        IReadOnlyList<InventoryChange> changes,
        IReadOnlyList<CollectionIssue> issues)
    {
        var identity = identityProvider.Current;
        return new InventoryReport
        {
            ReportId = Guid.NewGuid(),
            InstallationId = identity.InstallationId,
            DeviceId = identity.DeviceId,
            PreviousInstallationId = identity.PreviousInstallationId,
            Hostname = Hostname,
            AgentVersion = runtime.AgentVersion,
            CollectedAtUtc = collectedAtUtc,
            Section = section,
            Fingerprint = fingerprint,
            BaselineFingerprint = baselineFingerprint,
            Hardware = hardware,
            Software = software,
            Changes = changes,
            Issues = issues,
        };
    }

    public TelemetryReport CreateTelemetry(IReadOnlyList<PerformanceSample> samples)
    {
        var identity = identityProvider.Current;
        return new TelemetryReport
        {
            ReportId = Guid.NewGuid(),
            InstallationId = identity.InstallationId,
            DeviceId = identity.DeviceId,
            Hostname = Hostname,
            AgentVersion = runtime.AgentVersion,
            Samples = samples,
        };
    }
}
