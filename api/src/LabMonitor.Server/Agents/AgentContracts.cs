using System.Text.Json;

namespace LabMonitor.Server.Agents;

// Payloads sent by LabMonitor Agent (see Agent Monitor/docs/telemetry.md). Unknown properties
// are ignored so newer agents keep working; the inventory sections are stored as received.

public sealed record EnrollRequest(
    int SchemaVersion,
    string? EnrollmentCode,
    Guid InstallationId,
    Guid? PreviousInstallationId,
    string? Hostname,
    string? AgentVersion);

public sealed record EnrollResponse(string DeviceId, string CredentialScheme, string Credential);

public sealed record HeartbeatRequest(
    int SchemaVersion,
    Guid InstallationId,
    string? Hostname,
    string? AgentVersion,
    DateTimeOffset? TimestampUtc,
    long UptimeSeconds,
    string? Status,
    IReadOnlyList<string>? StatusReasons,
    int PendingQueueItems,
    string? HardwareFingerprint,
    string? SoftwareFingerprint);

public sealed record InventoryReport(
    int SchemaVersion,
    Guid ReportId,
    Guid InstallationId,
    string? Hostname,
    string? AgentVersion,
    DateTimeOffset CollectedAtUtc,
    string? Section,
    string? Fingerprint,
    JsonElement? Hardware,
    JsonElement? Software,
    IReadOnlyList<InventoryChange>? Changes,
    JsonElement? Issues);

public sealed record InventoryChange(
    string? Category,
    string? ChangeType,
    string? Subject,
    string? PreviousValue,
    string? CurrentValue,
    string? Summary);

public sealed record TelemetryReport(
    int SchemaVersion,
    Guid ReportId,
    Guid InstallationId,
    string? Hostname,
    string? AgentVersion,
    IReadOnlyList<PerformanceSample>? Samples);

public sealed record PerformanceSample(
    DateTimeOffset TimestampUtc,
    double? CpuPercent,
    ulong? MemoryTotalBytes,
    ulong? MemoryAvailableBytes,
    double? MemoryUsagePercent,
    long UptimeSeconds,
    IReadOnlyList<DiskUsageSample>? Disks);

public sealed record DiskUsageSample(string? Name, ulong TotalBytes, ulong FreeBytes, double? UsagePercent);

public sealed record AgentAcknowledgement(bool Accepted, DateTimeOffset ServerTimeUtc, string? Message = null);

// Typed views of the parts of the hardware section the server summarizes.

public sealed record HardwareView(ComputerView? Computer, OperatingSystemView? OperatingSystem, ProcessorView? Processor, MemoryView? Memory, StorageView? Storage, NetworkView? Network);

public sealed record ComputerView(string? Manufacturer, string? Model, string? SerialNumber);

public sealed record OperatingSystemView(string? Name, string? DisplayVersion, string? BuildNumber, int? UpdateBuildRevision);

public sealed record ProcessorView(string? Name, int? LogicalProcessors);

public sealed record MemoryView(ulong? TotalBytes, ulong? InstalledBytes);

public sealed record StorageView(IReadOnlyList<PhysicalDiskView>? PhysicalDisks);

public sealed record PhysicalDiskView(string? HealthStatus);

public sealed record NetworkView(IReadOnlyList<AdapterView>? Adapters);

public sealed record AdapterView(bool IsPrimary, string? MacAddress, IReadOnlyList<IpView>? Ipv4Addresses);

public sealed record IpView(string? Address);

public sealed record SoftwareView(IReadOnlyList<JsonElement>? Applications);
