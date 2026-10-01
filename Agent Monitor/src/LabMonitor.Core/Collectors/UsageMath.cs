namespace LabMonitor.Core.Collectors;

public static class UsageMath
{
    /// <summary>Percentage rounded to one decimal, or null when total is zero.</summary>
    public static double? Percent(ulong part, ulong total) =>
        total == 0 ? null : Math.Round(Math.Clamp(part * 100.0 / total, 0, 100), 1);

    /// <summary>
    /// CPU utilization between two cumulative samples from GetSystemTimes.
    /// Kernel time includes idle time, so busy = (kernel + user) - idle.
    /// </summary>
    public static double? CpuUtilization(CpuTimes previous, CpuTimes current)
    {
        if (current.IdleTicks < previous.IdleTicks
            || current.KernelTicks < previous.KernelTicks
            || current.UserTicks < previous.UserTicks)
        {
            return null; // Counter reset or bogus sample.
        }

        var idle = current.IdleTicks - previous.IdleTicks;
        var total = (current.KernelTicks - previous.KernelTicks) + (current.UserTicks - previous.UserTicks);
        if (total == 0 || idle > total)
        {
            return null;
        }

        return Math.Round((total - idle) * 100.0 / total, 1);
    }
}
