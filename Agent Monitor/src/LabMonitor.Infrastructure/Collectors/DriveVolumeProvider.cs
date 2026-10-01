using LabMonitor.Core.Collectors;
using LabMonitor.Core.Models;
using LabMonitor.Core.Normalization;

namespace LabMonitor.Infrastructure.Collectors;

/// <summary>Fixed local volumes via <see cref="DriveInfo"/> (GetDiskFreeSpaceEx underneath; no WMI).</summary>
public sealed class DriveVolumeProvider : IVolumeProvider
{
    public IReadOnlyList<VolumeInfo> GetFixedVolumes()
    {
        var result = new List<VolumeInfo>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady || drive.TotalSize <= 0)
                {
                    continue;
                }

                var total = (ulong)drive.TotalSize;
                var free = (ulong)Math.Max(0, drive.TotalFreeSpace);
                var used = total - Math.Min(free, total);
                result.Add(new VolumeInfo
                {
                    Name = drive.Name,
                    Label = TextNormalizer.Clean(drive.VolumeLabel, 64),
                    FileSystem = TextNormalizer.Clean(drive.DriveFormat, 32),
                    TotalBytes = total,
                    FreeBytes = free,
                    UsedBytes = used,
                    UsagePercent = UsageMath.Percent(used, total),
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Drive became unavailable between enumeration and query; skip it.
            }
        }

        return result;
    }
}
