using LabMonitor.Core.Collectors;
using LabMonitor.Core.Models;
using LabMonitor.Core.Normalization;
using LabMonitor.Infrastructure.Windows.Wmi;

namespace LabMonitor.Infrastructure.Collectors;

/// <summary>
/// Sources: fixed volumes via <see cref="IVolumeProvider"/>; physical disks via
/// MSFT_PhysicalDisk (Storage Management API, Windows 8+), falling back to Win32_DiskDrive.
/// USB/SD and file-backed virtual disks are excluded from the fixed inventory.
/// </summary>
public sealed class StorageCollector(IWmiClient wmi, IVolumeProvider volumes) : ICollector<StorageInfo>
{
    public string Component => "storage";

    public Task<StorageInfo> CollectAsync(CollectionContext context, CancellationToken cancellationToken)
    {
        IReadOnlyList<VolumeInfo> volumeList = [];
        try
        {
            volumeList = volumes.GetFixedVolumes();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            context.ReportIssue(Component, $"Volumes: {ex.Message}");
        }

        var disks = TryStorageApi(context) ?? TryLegacy(context) ?? [];
        return Task.FromResult(new StorageInfo { Volumes = volumeList, PhysicalDisks = disks });
    }

    private List<PhysicalDiskInfo>? TryStorageApi(CollectionContext context)
    {
        try
        {
            return wmi.Query(
                    "SELECT FriendlyName, Model, SerialNumber, Size, MediaType, BusType, HealthStatus, OperationalStatus FROM MSFT_PhysicalDisk",
                    IWmiClient.StorageNamespace)
                .Select(d => new PhysicalDiskInfo
                {
                    Model = HardwareValueSanitizer.Clean(d.GetString("Model")) ?? HardwareValueSanitizer.Clean(d.GetString("FriendlyName")),
                    SerialNumber = HardwareValueSanitizer.CleanDiskSerial(d.GetString("SerialNumber")),
                    SizeBytes = d.GetUInt64("Size"),
                    MediaType = HardwareMappings.DiskMediaType(d.GetUInt64("MediaType")),
                    BusType = HardwareMappings.DiskBusType(d.GetUInt64("BusType")),
                    HealthStatus = HardwareMappings.DiskHealth(d.GetUInt64("HealthStatus")),
                    OperationalStatus = HardwareMappings.DiskOperationalStatus(d.GetUInt64Array("OperationalStatus")),
                    Source = "MSFT_PhysicalDisk",
                })
                .Where(d => !HardwareMappings.IsExcludedBus(d.BusType))
                .ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            context.ReportIssue(Component, $"MSFT_PhysicalDisk unavailable, using Win32_DiskDrive: {ex.Message}");
            return null;
        }
    }

    private List<PhysicalDiskInfo>? TryLegacy(CollectionContext context)
    {
        try
        {
            return wmi.Query("SELECT Model, SerialNumber, Size, InterfaceType, Status FROM Win32_DiskDrive")
                .Where(d => !string.Equals(d.GetString("InterfaceType"), "USB", StringComparison.OrdinalIgnoreCase))
                .Select(d => new PhysicalDiskInfo
                {
                    Model = HardwareValueSanitizer.Clean(d.GetString("Model")),
                    SerialNumber = HardwareValueSanitizer.CleanDiskSerial(d.GetString("SerialNumber")),
                    SizeBytes = d.GetUInt64("Size"),
                    MediaType = null, // Win32_DiskDrive cannot distinguish HDD from SSD.
                    BusType = d.GetString("InterfaceType"),
                    HealthStatus = HardwareMappings.LegacyDiskHealth(d.GetString("Status")),
                    OperationalStatus = d.GetString("Status"),
                    Source = "Win32_DiskDrive",
                })
                .ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            context.ReportIssue(Component, $"Win32_DiskDrive: {ex.Message}");
            return null;
        }
    }
}
