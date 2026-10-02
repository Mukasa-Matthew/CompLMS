using LabMonitor.Core.Models;

namespace LabMonitor.Core.Contracts;

public static class ApiRoutes
{
    public const string Heartbeat = "api/v1/agents/heartbeat";
    public const string Inventory = "api/v1/agents/inventory";
    public const string Telemetry = "api/v1/agents/telemetry";
    public const string Enroll = "api/v1/agents/enroll";
}

public static class ContractVersion
{
    /// <summary>Incremented on breaking payload changes so the server can support several agent versions.</summary>
    public const int Current = 1;
}

public enum AgentStatus
{
    Healthy,
    Degraded,
}

public enum InventorySection
{
    Hardware,
    Software,
}

/// <summary>POST api/v1/agents/heartbeat — small liveness signal, never queued.</summary>
public sealed record HeartbeatRequest
{
    public int SchemaVersion { get; init; } = ContractVersion.Current;

    public required Guid InstallationId { get; init; }

    /// <summary>Server-issued device ID; null until enrollment exists.</summary>
    public string? DeviceId { get; init; }

    public Guid? PreviousInstallationId { get; init; }

    public required string Hostname { get; init; }

    public required string AgentVersion { get; init; }

    public required DateTimeOffset TimestampUtc { get; init; }

    public long UptimeSeconds { get; init; }

    public AgentStatus Status { get; init; }

    /// <summary>Machine-readable reasons for a degraded status, e.g. "low-disk-space".</summary>
    public IReadOnlyList<string> StatusReasons { get; init; } = [];

    public int PendingQueueItems { get; init; }

    public DateTimeOffset? OldestPendingItemUtc { get; init; }

    /// <summary>Fingerprint of the latest collected hardware inventory (lets the server detect staleness).</summary>
    public string? HardwareFingerprint { get; init; }

    public string? SoftwareFingerprint { get; init; }
}

/// <summary>
/// POST api/v1/agents/inventory — a full snapshot of one section plus the changes relative
/// to the last snapshot the server acknowledged. <see cref="ReportId"/> makes retries idempotent.
/// </summary>
public sealed record InventoryReport
{
    public int SchemaVersion { get; init; } = ContractVersion.Current;

    public required Guid ReportId { get; init; }

    public required Guid InstallationId { get; init; }

    public string? DeviceId { get; init; }

    public Guid? PreviousInstallationId { get; init; }

    public required string Hostname { get; init; }

    public required string AgentVersion { get; init; }

    public required DateTimeOffset CollectedAtUtc { get; init; }

    public required InventorySection Section { get; init; }

    public required string Fingerprint { get; init; }

    /// <summary>Fingerprint the changes were computed against; null for the first report.</summary>
    public string? BaselineFingerprint { get; init; }

    public HardwareInventory? Hardware { get; init; }

    public SoftwareInventory? Software { get; init; }

    public IReadOnlyList<InventoryChange> Changes { get; init; } = [];

    public IReadOnlyList<CollectionIssue> Issues { get; init; } = [];
}

/// <summary>POST api/v1/agents/telemetry — one or more performance samples (batched after outages).</summary>
public sealed record TelemetryReport
{
    public int SchemaVersion { get; init; } = ContractVersion.Current;

    public required Guid ReportId { get; init; }

    public required Guid InstallationId { get; init; }

    public string? DeviceId { get; init; }

    public required string Hostname { get; init; }

    public required string AgentVersion { get; init; }

    public IReadOnlyList<PerformanceSample> Samples { get; init; } = [];
}

/// <summary>
/// POST api/v1/agents/enroll — exchanges the site enrollment code for this device's own
/// credential. Sent without an Authorization header; never queued.
/// </summary>
public sealed record EnrollmentRequest
{
    public int SchemaVersion { get; init; } = ContractVersion.Current;

    public required string EnrollmentCode { get; init; }

    public required Guid InstallationId { get; init; }

    public Guid? PreviousInstallationId { get; init; }

    public required string Hostname { get; init; }

    public required string AgentVersion { get; init; }

    /// <summary>Redacted so the enrollment code can never leak through logging.</summary>
    public override string ToString() => $"EnrollmentRequest {{ InstallationId = {InstallationId}, Hostname = {Hostname} }}";
}

/// <summary>2xx body of the enrollment endpoint. Validated before anything is stored.</summary>
public sealed record EnrollmentResponse
{
    public string? DeviceId { get; init; }

    /// <summary>Authorization scheme for later requests; only "Bearer" is accepted.</summary>
    public string? CredentialScheme { get; init; }

    public string? Credential { get; init; }

    public override string ToString() => $"EnrollmentResponse {{ DeviceId = {DeviceId}, Credential = *** }}";
}

/// <summary>Optional JSON body of a 2xx response. Every field is optional and validated.</summary>
public sealed record ServerAcknowledgement
{
    public bool? Accepted { get; init; }

    public DateTimeOffset? ServerTimeUtc { get; init; }

    public string? Message { get; init; }
}
