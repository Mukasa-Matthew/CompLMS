using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using LabMonitor.Core.Collectors;

namespace LabMonitor.Infrastructure.Windows.Native;

/// <summary>kernel32-based counters: microsecond-cost calls, safe to sample every minute.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsSystemMetrics : ISystemMetrics
{
    public CpuTimes? GetCpuTimes() =>
        NativeMethods.GetSystemTimes(out var idle, out var kernel, out var user)
            ? new CpuTimes(idle.Value, kernel.Value, user.Value)
            : null;

    public MemoryStatus? GetMemoryStatus()
    {
        var status = new NativeMethods.MemoryStatusEx { Length = (uint)Marshal.SizeOf<NativeMethods.MemoryStatusEx>() };
        return NativeMethods.GlobalMemoryStatusEx(ref status)
            ? new MemoryStatus(status.TotalPhys, status.AvailPhys)
            : null;
    }

    public TimeSpan GetUptime() => TimeSpan.FromMilliseconds(Environment.TickCount64);
}

/// <summary>Non-Windows development hosts: CPU and memory counters are reported as unavailable.</summary>
public sealed class UnsupportedSystemMetrics : ISystemMetrics
{
    public CpuTimes? GetCpuTimes() => null;

    public MemoryStatus? GetMemoryStatus() => null;

    public TimeSpan GetUptime() => TimeSpan.FromMilliseconds(Environment.TickCount64);
}
