using System.Collections.Concurrent;
using LabMonitor.Core.Models;

namespace LabMonitor.Core.Collectors;

/// <summary>
/// Collects one inventory section. Collectors only gather data: they never send,
/// persist or schedule. Optional sub-parts that fail are reported via
/// <see cref="CollectionContext.ReportIssue"/>; throwing marks the whole section unavailable.
/// </summary>
public interface ICollector<T>
    where T : class
{
    string Component { get; }

    Task<T> CollectAsync(CollectionContext context, CancellationToken cancellationToken);
}

/// <summary>Accumulates non-fatal problems encountered during one collection run.</summary>
public sealed class CollectionContext
{
    private readonly ConcurrentQueue<CollectionIssue> _issues = new();

    public IReadOnlyList<CollectionIssue> Issues => [.. _issues];

    public void ReportIssue(string component, string message) =>
        _issues.Enqueue(new CollectionIssue(component, Normalization.TextNormalizer.Clean(message, 500) ?? "unknown"));
}

public readonly record struct CpuTimes(ulong IdleTicks, ulong KernelTicks, ulong UserTicks);

public readonly record struct MemoryStatus(ulong TotalBytes, ulong AvailableBytes);

/// <summary>Cheap, frequently sampled OS counters (no WMI).</summary>
public interface ISystemMetrics
{
    /// <returns>Null when unavailable on this platform.</returns>
    CpuTimes? GetCpuTimes();

    MemoryStatus? GetMemoryStatus();

    TimeSpan GetUptime();
}

public interface IVolumeProvider
{
    /// <summary>Fixed, ready local volumes.</summary>
    IReadOnlyList<VolumeInfo> GetFixedVolumes();
}
