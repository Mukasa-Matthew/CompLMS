using LabMonitor.Core.Collectors;
using LabMonitor.Core.Models;
using LabMonitor.Core.Normalization;
using LabMonitor.Infrastructure.Windows.Wmi;

namespace LabMonitor.Infrastructure.Collectors;

/// <summary>
/// Sources: GlobalMemoryStatusEx for totals/usage; Win32_PhysicalMemory for optional
/// module details. Module failure is reported as an issue, never fatal.
/// </summary>
public sealed class MemoryCollector(IWmiClient wmi, ISystemMetrics metrics) : ICollector<MemoryInfo>
{
    public string Component => "memory";

    public Task<MemoryInfo> CollectAsync(CollectionContext context, CancellationToken cancellationToken)
    {
        var status = metrics.GetMemoryStatus();
        if (status is null)
        {
            context.ReportIssue(Component, "Memory status counters unavailable.");
        }

        var modules = CollectModules(context);
        var installed = modules.Count > 0 && modules.All(m => m.CapacityBytes is not null)
            ? modules.Aggregate(0UL, (sum, m) => sum + m.CapacityBytes!.Value)
            : (ulong?)null;

        var info = new MemoryInfo
        {
            TotalBytes = status?.TotalBytes,
            AvailableBytes = status?.AvailableBytes,
            UsedBytes = status is { } s ? s.TotalBytes - Math.Min(s.AvailableBytes, s.TotalBytes) : null,
            UsagePercent = status is { } p ? UsageMath.Percent(p.TotalBytes - Math.Min(p.AvailableBytes, p.TotalBytes), p.TotalBytes) : null,
            InstalledBytes = installed,
            Modules = modules,
        };

        return Task.FromResult(info);
    }

    private List<MemoryModuleInfo> CollectModules(CollectionContext context)
    {
        try
        {
            return wmi.Query("SELECT BankLabel, DeviceLocator, Capacity, Manufacturer, PartNumber, SerialNumber, Speed, ConfiguredClockSpeed, SMBIOSMemoryType FROM Win32_PhysicalMemory")
                .Select(m => new MemoryModuleInfo
                {
                    Slot = m.GetString("DeviceLocator"),
                    BankLabel = m.GetString("BankLabel"),
                    CapacityBytes = m.GetUInt64("Capacity"),
                    Manufacturer = HardwareMappings.MemoryManufacturer(HardwareValueSanitizer.Clean(m.GetString("Manufacturer"))),
                    PartNumber = HardwareValueSanitizer.Clean(m.GetString("PartNumber")),
                    SerialNumber = HardwareValueSanitizer.Clean(m.GetString("SerialNumber")),
                    SpeedMhz = NonZero(m.GetInt32("Speed")),
                    ConfiguredSpeedMhz = NonZero(m.GetInt32("ConfiguredClockSpeed")),
                    MemoryType = HardwareMappings.MemoryType(m.GetUInt64("SMBIOSMemoryType")),
                })
                .ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            context.ReportIssue(Component, $"Win32_PhysicalMemory (module details): {ex.Message}");
            return [];
        }
    }

    private static int? NonZero(int? value) => value is > 0 ? value : null;
}
