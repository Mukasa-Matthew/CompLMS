namespace LabMonitor.Server.Data;

/// <summary>Observed fleet status at a five-minute boundary; missing rows mean no observation.</summary>
public sealed class FleetAvailabilitySnapshot
{
    public DateTimeOffset Timestamp { get; set; }
    public int Total { get; set; }
    public int Online { get; set; }
}

/// <summary>An enrolled lab computer. Identified by its server-issued <see cref="Id"/>, never by hardware.</summary>
public sealed class Device
{
    public int? ReportedScanSeconds { get; set; }
    public Guid Id { get; set; }

    public Guid InstallationId { get; set; }

    public Guid? PreviousInstallationId { get; set; }

    public required string Hostname { get; set; }

    /// <summary>Lab or room, set by IT staff in the dashboard (e.g. "Lab 1").</summary>
    public string? Location { get; set; }

    public string? Notes { get; set; }

    public required string AgentVersion { get; set; }

    /// <summary>SHA-256 of the device credential. The credential itself is never stored.</summary>
    public required byte[] CredentialHash { get; set; }

    public DateTimeOffset CredentialIssuedAt { get; set; }

    public bool IsBlocked { get; set; }

    /// <summary>When this computer last asked for a new credential that an administrator has not approved yet.</summary>
    public DateTimeOffset? ReEnrollmentRequestedAt { get; set; }

    public string? ReEnrollmentRequestedFromIp { get; set; }

    /// <summary>Until when an approved re-enrollment may receive a new credential.</summary>
    public DateTimeOffset? ReEnrollmentApprovedUntil { get; set; }

    /// <summary>Last management poll; null for agents without management support.</summary>
    public DateTimeOffset? ManagementPolledAt { get; set; }

    public int? ManagementProtocol { get; set; }

    /// <summary>Comma-separated task types the agent's local policy allows.</summary>
    public string? ManagementCapabilities { get; set; }

    public DateTimeOffset EnrolledAt { get; set; }

    public Guid? EnrollmentCodeId { get; set; }

    public DateTimeOffset? LastSeenAt { get; set; }

    public DateTimeOffset? LastHeartbeatAt { get; set; }

    public string? LastIpAddress { get; set; }

    /// <summary>"healthy" or "degraded", as reported by the agent.</summary>
    public string? HealthStatus { get; set; }

    public string[] StatusReasons { get; set; } = [];

    public int PendingQueueItems { get; set; }

    public long? UptimeSeconds { get; set; }

    /// <summary>Device clock minus server clock at the last heartbeat; used to correct sample times.</summary>
    public int? ClockSkewSeconds { get; set; }

    // Summary of the latest hardware inventory, for lists and search.
    public string? Manufacturer { get; set; }

    public string? Model { get; set; }

    public string? SerialNumber { get; set; }

    public string? OsName { get; set; }

    public string? OsVersion { get; set; }

    public string? CpuName { get; set; }

    public int? LogicalProcessors { get; set; }

    public long? MemoryTotalBytes { get; set; }

    public string? PrimaryIpAddress { get; set; }

    public string? PrimaryMacAddress { get; set; }

    /// <summary>Worst physical disk health: Unhealthy, Warning, Healthy, or null when unknown.</summary>
    public string? DiskHealth { get; set; }

    public int? SoftwareCount { get; set; }

    public DateTimeOffset? LastHardwareInventoryAt { get; set; }

    public DateTimeOffset? LastSoftwareInventoryAt { get; set; }

    // Latest performance sample.
    public DateTimeOffset? LastTelemetryAt { get; set; }

    public double? CpuPercent { get; set; }

    public double? MemoryPercent { get; set; }

    public double? MaxDiskUsagePercent { get; set; }
}

/// <summary>Latest full inventory snapshot of one section ("hardware" or "software") of a device.</summary>
public sealed class DeviceInventory
{
    public Guid DeviceId { get; set; }

    public required string Section { get; set; }

    public DateTimeOffset CollectedAt { get; set; }

    public DateTimeOffset ReceivedAt { get; set; }

    public required string Fingerprint { get; set; }

    /// <summary>The section exactly as reported by the agent (jsonb).</summary>
    public required string Data { get; set; }

    /// <summary>Collection issues reported with the snapshot (jsonb array).</summary>
    public required string Issues { get; set; }
}

public sealed class InventoryChangeRecord
{
    public long Id { get; set; }

    public Guid DeviceId { get; set; }

    public DateTimeOffset DetectedAt { get; set; }

    public required string Category { get; set; }

    public required string ChangeType { get; set; }

    public required string Subject { get; set; }

    public string? PreviousValue { get; set; }

    public string? CurrentValue { get; set; }

    public required string Summary { get; set; }
}

public sealed class TelemetrySample
{
    public long Id { get; set; }

    public Guid DeviceId { get; set; }

    public DateTimeOffset Timestamp { get; set; }

    /// <summary>
    /// The sample time exactly as the agent sent it (device clock). Retries can carry the same
    /// sample under a new report id, and the clock correction applied to <see cref="Timestamp"/>
    /// may differ between attempts, so this is the de-duplication key. Null for rows written by
    /// server builds that predate the column.
    /// </summary>
    public DateTimeOffset? DeviceTimestamp { get; set; }

    public double? CpuPercent { get; set; }

    public double? MemoryPercent { get; set; }

    public long? MemoryTotalBytes { get; set; }

    public long? MemoryAvailableBytes { get; set; }

    public long UptimeSeconds { get; set; }

    public double? MaxDiskUsagePercent { get; set; }

    /// <summary>Per-volume usage (jsonb array).</summary>
    public required string Disks { get; set; }
}

/// <summary>Report IDs already stored, so agent retries are answered with 409 instead of duplicating data.</summary>
public sealed class ProcessedReport
{
    public Guid ReportId { get; set; }

    public Guid DeviceId { get; set; }

    public required string Kind { get; set; }

    public DateTimeOffset ReceivedAt { get; set; }
}

/// <summary>Site enrollment code. Only a hash is stored; the code is shown once when created.</summary>
public sealed class EnrollmentCodeRecord
{
    public Guid Id { get; set; }

    public required string Label { get; set; }

    public required byte[] CodeHash { get; set; }

    /// <summary>Last four characters, so staff can tell codes apart.</summary>
    public required string Hint { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public required string CreatedBy { get; set; }

    public DateTimeOffset? ExpiresAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }

    /// <summary>How many new computers may enroll with this code; null for no limit.</summary>
    public int? MaxUses { get; set; }

    /// <summary>New computers enrolled with this code (approved re-enrollments are not counted).</summary>
    public int UseCount { get; set; }

    public DateTimeOffset? LastUsedAt { get; set; }

    public bool IsUsedUp => MaxUses is { } max && UseCount >= max;
}

public sealed class AdminUser
{
    public Guid Id { get; set; }

    /// <summary>Lower-case login name.</summary>
    public required string Username { get; set; }

    public required string PasswordHash { get; set; }

    /// <summary>Changes on password change or reset, which signs out existing sessions.</summary>
    public required string SecurityStamp { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? LastLoginAt { get; set; }
}

public sealed class AuditEvent
{
    public long Id { get; set; }

    public DateTimeOffset At { get; set; }

    /// <summary>Admin username, "agent" or "system".</summary>
    public required string Actor { get; set; }

    public required string Action { get; set; }

    public string? Target { get; set; }

    public string? Detail { get; set; }
}
