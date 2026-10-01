using System.Text.Json.Serialization;

namespace LabMonitor.Core.Models;

/// <summary>
/// Hardware and operating-system inventory. Every section is nullable: a section that
/// could not be collected is null and the reason is listed in the report's issues.
/// </summary>
public sealed record HardwareInventory
{
    public ComputerInfo? Computer { get; init; }

    public OperatingSystemInfo? OperatingSystem { get; init; }

    public ProcessorInfo? Processor { get; init; }

    public MemoryInfo? Memory { get; init; }

    public StorageInfo? Storage { get; init; }

    public NetworkInfo? Network { get; init; }
}

public sealed record ComputerInfo
{
    public required string Hostname { get; init; }

    public string? DomainOrWorkgroup { get; init; }

    public bool? PartOfDomain { get; init; }

    public string? Manufacturer { get; init; }

    public string? Model { get; init; }

    public string? SystemFamily { get; init; }

    /// <summary>BIOS/system serial number. Inventory attribute only, never the identity.</summary>
    public string? SerialNumber { get; init; }

    public string? SystemUuid { get; init; }

    public string? BiosManufacturer { get; init; }

    public string? BiosVersion { get; init; }

    public DateTimeOffset? BiosReleaseDate { get; init; }

    /// <summary>OS architecture: x64, arm64 or x86.</summary>
    public required string Architecture { get; init; }

    /// <summary>Firmware-reported system type, e.g. "x64-based PC".</summary>
    public string? SystemType { get; init; }
}

public sealed record OperatingSystemInfo
{
    /// <summary>Product name, e.g. "Microsoft Windows 11 Pro".</summary>
    public required string Name { get; init; }

    /// <summary>Edition ID, e.g. "Professional", "Education", "Enterprise".</summary>
    public string? Edition { get; init; }

    /// <summary>Kernel version, e.g. "10.0.22631".</summary>
    public string? Version { get; init; }

    /// <summary>Feature update, e.g. "23H2".</summary>
    public string? DisplayVersion { get; init; }

    public string? BuildNumber { get; init; }

    /// <summary>Update build revision (monthly patch level), e.g. 4317 in 22631.4317.</summary>
    public int? UpdateBuildRevision { get; init; }

    public required string Architecture { get; init; }

    /// <summary>
    /// Installation date reported by Windows. Note: an in-place feature upgrade resets this value.
    /// </summary>
    public DateTimeOffset? InstallDateUtc { get; init; }

    public DateTimeOffset? LastBootUtc { get; init; }

    public long UptimeSeconds { get; init; }
}

public sealed record ProcessorInfo
{
    public string? Name { get; init; }

    public string? Manufacturer { get; init; }

    public int? SocketCount { get; init; }

    public int? PhysicalCores { get; init; }

    public int LogicalProcessors { get; init; }

    public int? MaxClockSpeedMhz { get; init; }

    /// <summary>Total CPU utilization measured over a short window at collection time.</summary>
    public double? UtilizationPercent { get; init; }
}

public sealed record MemoryInfo
{
    /// <summary>Physical memory visible to Windows.</summary>
    public ulong? TotalBytes { get; init; }

    public ulong? AvailableBytes { get; init; }

    public ulong? UsedBytes { get; init; }

    public double? UsagePercent { get; init; }

    /// <summary>Sum of installed module capacities (may exceed <see cref="TotalBytes"/> due to hardware reservations).</summary>
    public ulong? InstalledBytes { get; init; }

    public IReadOnlyList<MemoryModuleInfo> Modules { get; init; } = [];
}

public sealed record MemoryModuleInfo
{
    public string? Slot { get; init; }

    public string? BankLabel { get; init; }

    public ulong? CapacityBytes { get; init; }

    public string? Manufacturer { get; init; }

    public string? PartNumber { get; init; }

    public string? SerialNumber { get; init; }

    public int? SpeedMhz { get; init; }

    public int? ConfiguredSpeedMhz { get; init; }

    public string? MemoryType { get; init; }
}

public sealed record StorageInfo
{
    public IReadOnlyList<VolumeInfo> Volumes { get; init; } = [];

    public IReadOnlyList<PhysicalDiskInfo> PhysicalDisks { get; init; } = [];
}

public sealed record VolumeInfo
{
    /// <summary>Mount point / drive letter, e.g. "C:\".</summary>
    public required string Name { get; init; }

    public string? Label { get; init; }

    public string? FileSystem { get; init; }

    public ulong TotalBytes { get; init; }

    public ulong FreeBytes { get; init; }

    public ulong UsedBytes { get; init; }

    public double? UsagePercent { get; init; }
}

public sealed record PhysicalDiskInfo
{
    public string? Model { get; init; }

    public string? SerialNumber { get; init; }

    public ulong? SizeBytes { get; init; }

    /// <summary>HDD, SSD, SCM, or null when Windows cannot determine it.</summary>
    public string? MediaType { get; init; }

    public string? BusType { get; init; }

    /// <summary>Healthy, Warning, Unhealthy, or null when unavailable. Never inferred.</summary>
    public string? HealthStatus { get; init; }

    public string? OperationalStatus { get; init; }

    /// <summary>WMI class the record came from.</summary>
    public required string Source { get; init; }
}

public sealed record NetworkInfo
{
    public IReadOnlyList<NetworkAdapterInfo> Adapters { get; init; } = [];
}

public sealed record NetworkAdapterInfo
{
    public required string Name { get; init; }

    public string? Description { get; init; }

    public required string InterfaceType { get; init; }

    public required string Status { get; init; }

    public string? MacAddress { get; init; }

    public long? SpeedMbps { get; init; }

    /// <summary>Hypervisor, VPN, tunnel or other non-physical adapter (heuristic).</summary>
    public bool IsVirtual { get; init; }

    /// <summary>The adapter most likely carrying the machine's main LAN traffic.</summary>
    public bool IsPrimary { get; init; }

    public bool? DhcpEnabled { get; init; }

    [JsonPropertyName("ipv4Addresses")]
    public IReadOnlyList<IpAddressInfo> IPv4Addresses { get; init; } = [];

    [JsonPropertyName("ipv6Addresses")]
    public IReadOnlyList<IpAddressInfo> IPv6Addresses { get; init; } = [];

    public IReadOnlyList<string> Gateways { get; init; } = [];

    public IReadOnlyList<string> DnsServers { get; init; } = [];
}

public sealed record IpAddressInfo(string Address, int PrefixLength);
