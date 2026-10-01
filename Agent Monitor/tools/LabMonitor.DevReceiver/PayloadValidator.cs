using LabMonitor.Core.Contracts;

namespace LabMonitor.DevReceiver;

/// <summary>Contract checks a real server would also apply. Returns null when valid.</summary>
internal static class PayloadValidator
{
    private const int MaxTelemetrySamples = 5000;

    public static string? Validate(HeartbeatRequest h) =>
        Common(h.SchemaVersion, h.InstallationId, h.Hostname, h.AgentVersion)
        ?? (h.PendingQueueItems < 0 ? "pendingQueueItems must not be negative" : null)
        ?? (h.UptimeSeconds < 0 ? "uptimeSeconds must not be negative" : null);

    public static string? Validate(InventoryReport r) =>
        Common(r.SchemaVersion, r.InstallationId, r.Hostname, r.AgentVersion)
        ?? (r.ReportId == Guid.Empty ? "reportId is required" : null)
        ?? (string.IsNullOrWhiteSpace(r.Fingerprint) ? "fingerprint is required" : null)
        ?? (r.Section == InventorySection.Hardware && r.Hardware is null ? "hardware section is missing" : null)
        ?? (r.Section == InventorySection.Software && r.Software is null ? "software section is missing" : null);

    public static string? Validate(TelemetryReport t) =>
        Common(t.SchemaVersion, t.InstallationId, t.Hostname, t.AgentVersion)
        ?? (t.ReportId == Guid.Empty ? "reportId is required" : null)
        ?? (t.Samples.Count is 0 or > MaxTelemetrySamples ? $"samples must contain 1-{MaxTelemetrySamples} entries" : null);

    private static string? Common(int schemaVersion, Guid installationId, string hostname, string agentVersion)
    {
        if (schemaVersion != ContractVersion.Current)
        {
            return $"unsupported schemaVersion {schemaVersion} (expected {ContractVersion.Current})";
        }

        if (installationId == Guid.Empty)
        {
            return "installationId is required";
        }

        if (string.IsNullOrWhiteSpace(hostname) || hostname.Length > 256)
        {
            return "hostname is required (max 256 characters)";
        }

        return string.IsNullOrWhiteSpace(agentVersion) ? "agentVersion is required" : null;
    }
}
