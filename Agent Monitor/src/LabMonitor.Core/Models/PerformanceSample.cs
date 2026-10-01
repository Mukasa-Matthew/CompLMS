namespace LabMonitor.Core.Models;

/// <summary>One lightweight runtime measurement. CPU is the average since the previous sample.</summary>
public sealed record PerformanceSample
{
    public required DateTimeOffset TimestampUtc { get; init; }

    public double? CpuPercent { get; init; }

    public ulong? MemoryTotalBytes { get; init; }

    public ulong? MemoryAvailableBytes { get; init; }

    public double? MemoryUsagePercent { get; init; }

    public long UptimeSeconds { get; init; }

    public IReadOnlyList<DiskUsageSample> Disks { get; init; } = [];
}

public sealed record DiskUsageSample(string Name, ulong TotalBytes, ulong FreeBytes, double? UsagePercent);
