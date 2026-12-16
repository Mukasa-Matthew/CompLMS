using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using LabMonitor.Core.Management;

namespace LabMonitor.Infrastructure.Windows.Power;

// AWAITING WINDOWS VERIFICATION: these calls compile and are covered by contract tests through
// IPowerControl/IInteractiveSessions fakes, but have not yet been run on a Windows computer.
// See docs/windows-test-guide.md before enabling the task types in an agent's AllowedTaskTypes.

[SupportedOSPlatform("windows")]
internal static partial class PowerNative
{
    internal const uint ShutdownForceOthers = 0x1;
    internal const uint ShutdownRestart = 0x4;
    internal const uint ShutdownPowerOff = 0x8;
    /// <summary>SHTDN_REASON_FLAG_PLANNED | MAJOR_OTHER | MINOR_OTHER.</summary>
    internal const uint ReasonPlannedOther = 0x80000000;
    internal const uint TokenAdjustPrivileges = 0x20;
    internal const uint TokenQuery = 0x8;
    internal const uint SePrivilegeEnabled = 0x2;
    internal const int WtsActive = 0;
    internal const int WtsDisconnected = 4;
    internal const int WtsUserName = 5;

    [StructLayout(LayoutKind.Sequential)]
    internal struct Luid { public uint Low; public int High; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct TokenPrivileges { public uint Count; public Luid Luid; public uint Attributes; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WtsSessionInfo { public int SessionId; public IntPtr WinStationName; public int State; }

    [LibraryImport("advapi32.dll", EntryPoint = "InitiateShutdownW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    internal static partial uint InitiateShutdown(string? machineName, string? message, uint gracePeriod, uint flags, uint reason);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [LibraryImport("advapi32.dll", EntryPoint = "LookupPrivilegeValueW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool LookupPrivilegeValue(string? system, string name, out Luid luid);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool AdjustTokenPrivileges(IntPtr token, [MarshalAs(UnmanagedType.Bool)] bool disableAll, ref TokenPrivileges state, uint length, IntPtr previous, IntPtr returnLength);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CloseHandle(IntPtr handle);

    [LibraryImport("kernel32.dll")]
    internal static partial IntPtr GetCurrentProcess();

    [LibraryImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool SetSuspendState([MarshalAs(UnmanagedType.U1)] bool hibernate, [MarshalAs(UnmanagedType.U1)] bool force, [MarshalAs(UnmanagedType.U1)] bool disableWakeEvent);

    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSEnumerateSessionsW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool WtsEnumerateSessions(IntPtr server, int reserved, int version, out IntPtr sessions, out int count);

    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool WtsQuerySessionInformation(IntPtr server, int sessionId, int infoClass, out IntPtr buffer, out int bytes);

    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSDisconnectSession", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool WtsDisconnectSession(IntPtr server, int sessionId, [MarshalAs(UnmanagedType.Bool)] bool wait);

    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSFreeMemory")]
    internal static partial void WtsFreeMemory(IntPtr memory);
}

[SupportedOSPlatform("windows")]
public sealed class WindowsPowerControl : IPowerControl
{
    private Timer? _sleepTimer;

    public PowerActionResult ScheduleRestart(TimeSpan delay, string? message) =>
        Shutdown(PowerNative.ShutdownRestart, delay, message, "RestartScheduled");

    public PowerActionResult ScheduleShutdown(TimeSpan delay, string? message) =>
        Shutdown(PowerNative.ShutdownPowerOff, delay, message, "ShutdownScheduled");

    public PowerActionResult ScheduleSleep(TimeSpan delay)
    {
        // The result is reported before the computer sleeps; the timer then suspends it.
        _sleepTimer?.Dispose();
        _sleepTimer = new Timer(_ => PowerNative.SetSuspendState(false, false, false), null, delay, Timeout.InfiniteTimeSpan);
        return new PowerActionResult(true, "SleepScheduled");
    }

    public PowerActionResult LockSessions(IReadOnlyList<InteractiveSession> sessions)
    {
        // A service cannot call LockWorkStation in a user's session; disconnecting the session
        // returns its console to the sign-in screen with the user's work kept open.
        var failed = sessions.Count(s => !PowerNative.WtsDisconnectSession(IntPtr.Zero, s.SessionId, false));
        return failed == 0 ? new PowerActionResult(true, "SessionsLocked") : new PowerActionResult(false, "LockFailed", $"{failed} of {sessions.Count} session(s) could not be locked.");
    }

    private static PowerActionResult Shutdown(uint flag, TimeSpan delay, string? message, string code)
    {
        if (!EnableShutdownPrivilege(out var privilegeError)) return new PowerActionResult(false, "PrivilegeUnavailable", privilegeError);
        var error = PowerNative.InitiateShutdown(null, message ?? "LabMonitor: this computer will restart or shut down as scheduled by the laboratory administrator.",
            (uint)delay.TotalSeconds, flag | PowerNative.ShutdownForceOthers, PowerNative.ReasonPlannedOther);
        return error == 0 ? new PowerActionResult(true, code) : new PowerActionResult(false, "ShutdownRefused", new Win32Exception((int)error).Message);
    }

    private static bool EnableShutdownPrivilege(out string? error)
    {
        error = null;
        if (!PowerNative.OpenProcessToken(PowerNative.GetCurrentProcess(), PowerNative.TokenAdjustPrivileges | PowerNative.TokenQuery, out var token))
        {
            error = new Win32Exception(Marshal.GetLastWin32Error()).Message;
            return false;
        }

        try
        {
            if (!PowerNative.LookupPrivilegeValue(null, "SeShutdownPrivilege", out var luid)) { error = "SeShutdownPrivilege lookup failed."; return false; }
            var state = new PowerNative.TokenPrivileges { Count = 1, Luid = luid, Attributes = PowerNative.SePrivilegeEnabled };
            // AdjustTokenPrivileges reports ERROR_NOT_ALL_ASSIGNED (1300) through GetLastError even when it returns true.
            if (!PowerNative.AdjustTokenPrivileges(token, false, ref state, 0, IntPtr.Zero, IntPtr.Zero) || Marshal.GetLastWin32Error() == 1300)
            {
                error = "The agent account does not hold the shutdown privilege.";
                return false;
            }
            return true;
        }
        finally { PowerNative.CloseHandle(token); }
    }
}

[SupportedOSPlatform("windows")]
public sealed class WindowsInteractiveSessions : IInteractiveSessions
{
    public IReadOnlyList<InteractiveSession> GetSessions()
    {
        if (!PowerNative.WtsEnumerateSessions(IntPtr.Zero, 0, 1, out var buffer, out var count))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        var sessions = new List<InteractiveSession>();
        try
        {
            var size = Marshal.SizeOf<PowerNative.WtsSessionInfo>();
            for (var i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<PowerNative.WtsSessionInfo>(buffer + i * size);
                if (info.SessionId == 0 || !PowerNative.WtsQuerySessionInformation(IntPtr.Zero, info.SessionId, PowerNative.WtsUserName, out var name, out _)) continue;
                try
                {
                    var user = Marshal.PtrToStringUni(name);
                    if (string.IsNullOrEmpty(user)) continue;
                    sessions.Add(new InteractiveSession(info.SessionId, user, info.State switch
                    {
                        PowerNative.WtsActive => SessionState.Active,
                        PowerNative.WtsDisconnected => SessionState.Disconnected,
                        _ => SessionState.Other,
                    }));
                }
                finally { PowerNative.WtsFreeMemory(name); }
            }
        }
        finally { PowerNative.WtsFreeMemory(buffer); }
        return sessions;
    }
}

/// <summary>Non-Windows hosts (development, tests): refuse rather than pretend.</summary>
public sealed class UnsupportedPowerControl : IPowerControl
{
    private static readonly PowerActionResult NotSupported = new(false, "NotSupported", "Power operations are only implemented for Windows.");
    public PowerActionResult ScheduleRestart(TimeSpan delay, string? message) => NotSupported;
    public PowerActionResult ScheduleShutdown(TimeSpan delay, string? message) => NotSupported;
    public PowerActionResult ScheduleSleep(TimeSpan delay) => NotSupported;
    public PowerActionResult LockSessions(IReadOnlyList<InteractiveSession> sessions) => NotSupported;
}

public sealed class UnsupportedInteractiveSessions : IInteractiveSessions
{
    /// <summary>Unknown sessions must not look like "nobody is signed in".</summary>
    public IReadOnlyList<InteractiveSession> GetSessions() => throw new PlatformNotSupportedException("Session enumeration is only implemented for Windows.");
}

public sealed class UdpMagicPacketSender : IMagicPacketSender
{
    public async Task SendAsync(byte[] macAddress, IPAddress broadcast, int port, CancellationToken cancellationToken)
    {
        using var client = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        var packet = WakeOnLanRelayHandler.MagicPacket(macAddress);
        await client.SendAsync(packet, new IPEndPoint(broadcast, port), cancellationToken).ConfigureAwait(false);
    }
}
