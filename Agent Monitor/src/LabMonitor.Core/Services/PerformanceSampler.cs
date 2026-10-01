using LabMonitor.Core.Collectors;
using LabMonitor.Core.Models;
using Microsoft.Extensions.Logging;

namespace LabMonitor.Core.Services;

/// <summary>
/// Produces <see cref="PerformanceSample"/>s from cheap kernel counters and drive free
/// space only (no WMI, no registry), so sampling every minute costs well under a millisecond.
/// CPU utilization is the average over the interval since the previous sample.
/// </summary>
public sealed class PerformanceSampler(
    ISystemMetrics metrics,
    IVolumeProvider volumes,
    TimeProvider timeProvider,
    ILogger<PerformanceSampler> logger)
{
    private readonly Lock _gate = new();
    private CpuTimes? _previousCpu;

    /// <summary>Records a CPU baseline so the next <see cref="Sample"/> has a meaningful average.</summary>
    public void Prime()
    {
        lock (_gate)
        {
            _previousCpu = metrics.GetCpuTimes();
        }
    }

    public PerformanceSample Sample()
    {
        double? cpu = null;
        lock (_gate)
        {
            var current = metrics.GetCpuTimes();
            if (current is not null && _previousCpu is not null)
            {
                cpu = UsageMath.CpuUtilization(_previousCpu.Value, current.Value);
            }

            _previousCpu = current;
        }

        var memory = metrics.GetMemoryStatus();
        var used = memory is { } m ? m.TotalBytes - Math.Min(m.AvailableBytes, m.TotalBytes) : 0;

        return new PerformanceSample
        {
            TimestampUtc = timeProvider.GetUtcNow(),
            CpuPercent = cpu,
            MemoryTotalBytes = memory?.TotalBytes,
            MemoryAvailableBytes = memory?.AvailableBytes,
            MemoryUsagePercent = memory is { } t ? UsageMath.Percent(used, t.TotalBytes) : null,
            UptimeSeconds = (long)metrics.GetUptime().TotalSeconds,
            Disks = SampleDisks(),
        };
    }

    private IReadOnlyList<DiskUsageSample> SampleDisks()
    {
        try
        {
            return volumes.GetFixedVolumes()
                .Select(v => new DiskUsageSample(v.Name, v.TotalBytes, v.FreeBytes, v.UsagePercent))
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug("Disk usage unavailable for this sample: {Reason}", ex.Message);
            return [];
        }
    }
}
