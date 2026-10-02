using System.Text.Json;
using LabMonitor.Server.Data;
using LabMonitor.Server.Security;

namespace LabMonitor.Server.Agents;

/// <summary>Copies the fields shown in device lists from an inventory snapshot onto the device row.</summary>
public static class InventorySummary
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <returns>False when the section does not have the expected shape (the snapshot is still stored).</returns>
    public static bool ApplyHardware(Device device, JsonElement hardware, DateTimeOffset collectedAt)
    {
        HardwareView? view;
        try
        {
            view = hardware.Deserialize<HardwareView>(Json);
        }
        catch (JsonException)
        {
            return false;
        }

        if (view is null)
        {
            return false;
        }

        device.Manufacturer = Text.Clean(view.Computer?.Manufacturer, 100);
        device.Model = Text.Clean(view.Computer?.Model, 100);
        device.SerialNumber = Text.Clean(view.Computer?.SerialNumber, 100);
        device.OsName = Text.Clean(view.OperatingSystem?.Name, 100);
        device.OsVersion = FormatOsVersion(view.OperatingSystem);
        device.CpuName = Text.Clean(view.Processor?.Name, 150);
        device.LogicalProcessors = view.Processor?.LogicalProcessors;
        device.MemoryTotalBytes = Text.ToInt64(view.Memory?.InstalledBytes ?? view.Memory?.TotalBytes);

        var primary = view.Network?.Adapters?.FirstOrDefault(a => a.IsPrimary);
        device.PrimaryIpAddress = Text.Clean(primary?.Ipv4Addresses?.FirstOrDefault()?.Address, 45);
        device.PrimaryMacAddress = Text.Clean(primary?.MacAddress, 17);
        device.DiskHealth = WorstDiskHealth(view.Storage?.PhysicalDisks);
        device.LastHardwareInventoryAt = collectedAt;
        return true;
    }

    public static bool ApplySoftware(Device device, JsonElement software, DateTimeOffset collectedAt)
    {
        if (software.ValueKind != JsonValueKind.Object
            || !software.TryGetProperty("applications", out var apps)
            || apps.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        device.SoftwareCount = apps.GetArrayLength();
        device.LastSoftwareInventoryAt = collectedAt;
        return true;
    }

    public static string? WorstDiskHealth(IReadOnlyList<PhysicalDiskView>? disks)
    {
        var states = disks?.Select(d => d.HealthStatus).Where(s => s is not null).ToArray() ?? [];
        if (states.Contains("Unhealthy", StringComparer.OrdinalIgnoreCase))
        {
            return "Unhealthy";
        }

        if (states.Contains("Warning", StringComparer.OrdinalIgnoreCase))
        {
            return "Warning";
        }

        return states.Length > 0 ? "Healthy" : null;
    }

    private static string? FormatOsVersion(OperatingSystemView? os)
    {
        if (os is null)
        {
            return null;
        }

        var build = os.BuildNumber is null ? null : os.UpdateBuildRevision is { } ubr ? $"{os.BuildNumber}.{ubr}" : os.BuildNumber;
        var text = (os.DisplayVersion, build) switch
        {
            ({ } display, { } b) => $"{display} (build {b})",
            ({ } display, null) => display,
            (null, { } b) => $"build {b}",
            _ => null,
        };
        return Text.Clean(text, 50);
    }
}
