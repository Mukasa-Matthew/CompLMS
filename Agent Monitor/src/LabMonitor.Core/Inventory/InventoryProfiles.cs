using LabMonitor.Core.Models;
using LabMonitor.Core.Normalization;

namespace LabMonitor.Core.Inventory;

/// <summary>
/// The stable part of the hardware inventory: what defines the machine, excluding values
/// that change on their own (free space, IP addresses, uptime, utilization, link state).
/// Used for fingerprints and change detection. A null section means "unknown" (collection
/// failed), which is different from "empty".
/// </summary>
public sealed record HardwareProfile
{
    public ComputerProfile? Computer { get; init; }

    public OperatingSystemProfile? OperatingSystem { get; init; }

    public ProcessorProfile? Processor { get; init; }

    public MemoryProfile? Memory { get; init; }

    public IReadOnlyList<DiskProfile>? Disks { get; init; }

    public IReadOnlyList<VolumeProfile>? Volumes { get; init; }

    public IReadOnlyList<AdapterProfile>? NetworkAdapters { get; init; }
}

public sealed record ComputerProfile(
    string Hostname,
    string? DomainOrWorkgroup,
    string? Manufacturer,
    string? Model,
    string? SerialNumber,
    string? SystemUuid,
    string? BiosVersion,
    string Architecture);

public sealed record OperatingSystemProfile(
    string Name,
    string? Edition,
    string? DisplayVersion,
    string? BuildNumber,
    int? UpdateBuildRevision,
    string Architecture,
    DateTimeOffset? InstallDateUtc);

public sealed record ProcessorProfile(string? Name, int? SocketCount, int? PhysicalCores, int LogicalProcessors);

public sealed record MemoryProfile(ulong? InstalledBytes, IReadOnlyList<MemoryModuleProfile> Modules);

public sealed record MemoryModuleProfile(string? Slot, ulong? CapacityBytes, string? Manufacturer, string? PartNumber, string? SerialNumber);

public sealed record DiskProfile(string? Model, string? SerialNumber, ulong? SizeBytes, string? MediaType, string? BusType, string? HealthStatus);

public sealed record VolumeProfile(string Name, string? FileSystem, ulong TotalBytes);

public sealed record AdapterProfile(string Name, string? Description, string InterfaceType, string? MacAddress);

/// <summary>
/// Machine-wide installed software. Per-user installs are excluded because they depend on
/// which users have signed in recently, not on the machine's configuration.
/// </summary>
public sealed record SoftwareProfile(IReadOnlyList<SoftwareProfileEntry> Applications);

public sealed record SoftwareProfileEntry(string Name, string? Version, string? Publisher, SoftwareArchitecture? Architecture);

public static class InventoryProjection
{
    private const ulong VisibleMemoryRounding = 64UL * 1024 * 1024;

    public static HardwareProfile ToProfile(HardwareInventory inventory)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        var c = inventory.Computer;
        var os = inventory.OperatingSystem;
        var cpu = inventory.Processor;

        return new HardwareProfile
        {
            Computer = c is null
                ? null
                : new ComputerProfile(c.Hostname, c.DomainOrWorkgroup, c.Manufacturer, c.Model, c.SerialNumber, c.SystemUuid, c.BiosVersion, c.Architecture),
            OperatingSystem = os is null
                ? null
                : new OperatingSystemProfile(os.Name, os.Edition, os.DisplayVersion, os.BuildNumber, os.UpdateBuildRevision, os.Architecture, os.InstallDateUtc),
            Processor = cpu is null ? null : new ProcessorProfile(cpu.Name, cpu.SocketCount, cpu.PhysicalCores, cpu.LogicalProcessors),
            Memory = ToMemory(inventory.Memory),
            Disks = NullIfEmpty(inventory.Storage?.PhysicalDisks
                .Select(d => new DiskProfile(d.Model, d.SerialNumber, d.SizeBytes, d.MediaType, d.BusType, d.HealthStatus))
                .OrderBy(d => d.SerialNumber, StringComparer.OrdinalIgnoreCase)
                .ThenBy(d => d.Model, StringComparer.OrdinalIgnoreCase)
                .ThenBy(d => d.SizeBytes)),
            Volumes = NullIfEmpty(inventory.Storage?.Volumes
                .Select(v => new VolumeProfile(v.Name, v.FileSystem, v.TotalBytes))
                .OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase)),
            NetworkAdapters = NullIfEmpty(inventory.Network?.Adapters
                .Where(a => !a.IsVirtual)
                .Select(a => new AdapterProfile(a.Name, a.Description, a.InterfaceType, a.MacAddress))
                .OrderBy(a => a.MacAddress, StringComparer.OrdinalIgnoreCase)
                .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)),
        };
    }

    public static SoftwareProfile ToProfile(SoftwareInventory inventory)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        return new SoftwareProfile(
        [
            .. inventory.Applications
                .Where(a => a.Scope == InstallScope.Machine)
                .Select(a => new SoftwareProfileEntry(a.Name, a.Version, a.Publisher, a.Architecture))
                .OrderBy(a => TextNormalizer.Key(a.Name), StringComparer.Ordinal)
                .ThenBy(a => a.Version, StringComparer.OrdinalIgnoreCase)
                .ThenBy(a => a.Architecture),
        ]);
    }

    /// <summary>
    /// Fills sections that could not be collected this time from the baseline, so a
    /// transient WMI failure is never reported as "all disks removed".
    /// </summary>
    public static HardwareProfile WithFallback(HardwareProfile current, HardwareProfile? baseline) =>
        baseline is null
            ? current
            : current with
            {
                Computer = current.Computer ?? baseline.Computer,
                OperatingSystem = current.OperatingSystem ?? baseline.OperatingSystem,
                Processor = current.Processor ?? baseline.Processor,
                Memory = current.Memory ?? baseline.Memory,
                Disks = current.Disks ?? baseline.Disks,
                Volumes = current.Volumes ?? baseline.Volumes,
                NetworkAdapters = current.NetworkAdapters ?? baseline.NetworkAdapters,
            };

    private static MemoryProfile? ToMemory(MemoryInfo? memory)
    {
        if (memory is null)
        {
            return null;
        }

        var modules = memory.Modules
            .Select(m => new MemoryModuleProfile(m.Slot ?? m.BankLabel, m.CapacityBytes, m.Manufacturer, m.PartNumber, m.SerialNumber))
            .OrderBy(m => m.Slot, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.SerialNumber, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var installed = memory.InstalledBytes ?? RoundVisibleMemory(memory.TotalBytes);
        return installed is null && modules.Count == 0 ? null : new MemoryProfile(installed, modules);
    }

    // Without module data (e.g. some VMs) the OS-visible total is used, rounded so small
    // firmware reservation differences between boots do not register as changes.
    private static ulong? RoundVisibleMemory(ulong? totalBytes) =>
        totalBytes is { } total ? (total + (VisibleMemoryRounding / 2)) / VisibleMemoryRounding * VisibleMemoryRounding : null;

    private static List<T>? NullIfEmpty<T>(IEnumerable<T>? items)
    {
        var list = items?.ToList();
        return list is { Count: > 0 } ? list : null;
    }
}
