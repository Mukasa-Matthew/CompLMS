using System.Runtime.Versioning;
using LabMonitor.Infrastructure.Windows.Native;

namespace LabMonitor.Infrastructure.Windows;

[SupportedOSPlatform("windows")]
public static class WindowsConsole
{
    /// <summary>
    /// True when this process is the only one attached to its console, i.e. it was started
    /// by double-clicking in Explorer and the window closes as soon as the process exits.
    /// </summary>
    public static unsafe bool IsOnlyProcessInConsole()
    {
        const uint capacity = 4;
        var processes = stackalloc uint[(int)capacity];
        return NativeMethods.GetConsoleProcessList(processes, capacity) == 1;
    }
}
