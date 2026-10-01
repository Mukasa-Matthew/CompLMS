using LabMonitor.Core.Collectors;
using LabMonitor.Core.Models;
using LabMonitor.Core.Normalization;
using LabMonitor.Infrastructure.Windows.Wmi;

namespace LabMonitor.Infrastructure.Collectors;

/// <summary>
/// Sources: Win32_Processor (aggregated across sockets) and GetSystemTimes for a
/// one-second utilization measurement.
/// </summary>
public sealed class ProcessorCollector(IWmiClient wmi, ISystemMetrics metrics, TimeProvider timeProvider)
    : ICollector<ProcessorInfo>
{
    internal static readonly TimeSpan UtilizationWindow = TimeSpan.FromSeconds(1);

    public string Component => "processor";

    public async Task<ProcessorInfo> CollectAsync(CollectionContext context, CancellationToken cancellationToken)
    {
        IReadOnlyList<WmiRecord> sockets = [];
        try
        {
            sockets = wmi.Query("SELECT Name, Manufacturer, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed FROM Win32_Processor");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            context.ReportIssue(Component, $"Win32_Processor: {ex.Message}");
        }

        var first = sockets.FirstOrDefault();
        var cores = sockets.Count == 0 ? (int?)null : sockets.Sum(s => s.GetInt32("NumberOfCores") ?? 0);
        var logical = sockets.Sum(s => s.GetInt32("NumberOfLogicalProcessors") ?? 0);

        return new ProcessorInfo
        {
            Name = HardwareValueSanitizer.Clean(first?.GetString("Name")),
            Manufacturer = HardwareValueSanitizer.Clean(first?.GetString("Manufacturer")),
            SocketCount = sockets.Count == 0 ? null : sockets.Count,
            PhysicalCores = cores is > 0 ? cores : null,
            LogicalProcessors = logical > 0 ? logical : Environment.ProcessorCount,
            MaxClockSpeedMhz = first?.GetInt32("MaxClockSpeed"),
            UtilizationPercent = await MeasureUtilizationAsync(context, cancellationToken).ConfigureAwait(false),
        };
    }

    private async Task<double?> MeasureUtilizationAsync(CollectionContext context, CancellationToken cancellationToken)
    {
        var start = metrics.GetCpuTimes();
        if (start is null)
        {
            context.ReportIssue(Component, "CPU utilization counters unavailable.");
            return null;
        }

        await Task.Delay(UtilizationWindow, timeProvider, cancellationToken).ConfigureAwait(false);
        var end = metrics.GetCpuTimes();
        return end is null ? null : UsageMath.CpuUtilization(start.Value, end.Value);
    }
}
