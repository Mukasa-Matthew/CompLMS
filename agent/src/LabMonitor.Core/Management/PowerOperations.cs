using System.Globalization;
using System.Net;
using System.Text.Json;

namespace LabMonitor.Core.Management;

public enum SessionState { Active, Disconnected, Other }

/// <summary>An interactive Windows logon session (console or remote desktop).</summary>
public sealed record InteractiveSession(int SessionId, string UserName, SessionState State);

/// <summary>Who is signed in. Used to protect people who are working when a power action arrives.</summary>
public interface IInteractiveSessions
{
    IReadOnlyList<InteractiveSession> GetSessions();
}

public sealed record PowerActionResult(bool Accepted, string Code, string? Detail = null);

/// <summary>
/// Platform power and session operations. Implementations call the operating system directly
/// (no shell, no command strings). Every operation is scheduled with a delay so that the agent can
/// report the result before the computer goes down; a result is therefore never left uncertain.
/// </summary>
public interface IPowerControl
{
    PowerActionResult ScheduleRestart(TimeSpan delay, string? message);
    PowerActionResult ScheduleShutdown(TimeSpan delay, string? message);
    PowerActionResult ScheduleSleep(TimeSpan delay);
    /// <summary>Locks every active interactive session.</summary>
    PowerActionResult LockSessions(IReadOnlyList<InteractiveSession> sessions);
}

/// <summary>Sends a Wake-on-LAN magic packet on the local network.</summary>
public interface IMagicPacketSender
{
    Task SendAsync(byte[] macAddress, IPAddress broadcast, int port, CancellationToken cancellationToken);
}

/// <summary>Additional, non-terminal outcome: the action was deliberately not performed.</summary>
public static class PowerOutcomes
{
    public const string Skipped = "Skipped";
}

/// <summary>Strict parsing of the signed task parameters: unknown properties and wrong types are refused.</summary>
public static class TaskParameters
{
    public static bool TryRead(JsonElement parameters, IReadOnlyCollection<string> allowed, out Dictionary<string, JsonElement> values, out string? error)
    {
        values = new(StringComparer.Ordinal);
        error = null;
        if (parameters.ValueKind != JsonValueKind.Object) { error = "Parameters must be an object."; return false; }
        foreach (var property in parameters.EnumerateObject())
        {
            if (!allowed.Contains(property.Name)) { error = $"Unknown parameter '{Trim(property.Name)}'."; return false; }
            values[property.Name] = property.Value;
        }
        return true;
    }

    public static bool TryInt(Dictionary<string, JsonElement> values, string name, int fallback, int min, int max, out int value)
    {
        value = fallback;
        if (!values.TryGetValue(name, out var element)) return true;
        return element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out value) && value >= min && value <= max;
    }

    public static bool TryString(Dictionary<string, JsonElement> values, string name, int maxLength, out string? value)
    {
        value = null;
        if (!values.TryGetValue(name, out var element) || element.ValueKind == JsonValueKind.Null) return true;
        if (element.ValueKind != JsonValueKind.String) return false;
        value = element.GetString();
        return value is not null && value.Length <= maxLength && !value.Any(char.IsControl);
    }

    private static string Trim(string text) => text.Length > 40 ? text[..40] : text;
}

/// <summary>
/// Restart, shut down or sleep. When someone is signed in, "Skip" (the default) leaves the computer
/// alone and reports Skipped; "Proceed" shows the message and acts after the delay.
/// </summary>
public sealed class PowerTaskHandler(ManagementTaskType type, IPowerControl power, IInteractiveSessions sessions) : IManagementTaskHandler
{
    private static readonly string[] RestartParameters = ["DelaySeconds", "Message", "WhenUserActive"];
    private static readonly string[] SleepParameters = ["WhenUserActive"];
    private static readonly TimeSpan SleepDelay = TimeSpan.FromSeconds(20);

    public ManagementTaskType Type { get; } = type is ManagementTaskType.RestartDevice or ManagementTaskType.ShutdownDevice or ManagementTaskType.SleepDevice
        ? type : throw new ArgumentOutOfRangeException(nameof(type));

    public Task<TaskOutcome> ExecuteAsync(TaskEnvelope task, Func<int, string, CancellationToken, Task> progress, CancellationToken cancellationToken)
    {
        var sleep = Type == ManagementTaskType.SleepDevice;
        if (!TaskParameters.TryRead(task.Parameters, sleep ? SleepParameters : RestartParameters, out var values, out var error))
            return Done(TaskOutcome.Rejected, "InvalidParameters", error);
        if (!TaskParameters.TryInt(values, "DelaySeconds", 300, 30, 3600, out var delay) ||
            !TaskParameters.TryString(values, "Message", 200, out var message) ||
            !TaskParameters.TryString(values, "WhenUserActive", 10, out var whenActive) || whenActive is not (null or "Skip" or "Proceed"))
            return Done(TaskOutcome.Rejected, "InvalidParameters", "DelaySeconds must be 30–3600; WhenUserActive must be Skip or Proceed.");

        IReadOnlyList<InteractiveSession> signedIn;
        try { signedIn = sessions.GetSessions(); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Unknown means "someone may be working": never act blindly.
            return Done(TaskOutcome.Failed, "SessionCheckFailed", ex.GetType().Name);
        }

        var active = signedIn.Where(s => s.State == SessionState.Active).ToList();
        if (active.Count > 0 && whenActive != "Proceed")
            return Done(PowerOutcomes.Skipped, "UserSignedIn", $"{active.Count} active session(s); not interrupted.");

        var result = Type switch
        {
            ManagementTaskType.RestartDevice => power.ScheduleRestart(TimeSpan.FromSeconds(delay), message),
            ManagementTaskType.ShutdownDevice => power.ScheduleShutdown(TimeSpan.FromSeconds(delay), message),
            _ => power.ScheduleSleep(SleepDelay),
        };
        var when = sleep ? SleepDelay : TimeSpan.FromSeconds(delay);
        return result.Accepted
            ? Done(TaskOutcome.Succeeded, result.Code, $"Scheduled in {when.TotalSeconds.ToString(CultureInfo.InvariantCulture)} s; {active.Count} active session(s).")
            : Done(TaskOutcome.Failed, result.Code, result.Detail);
    }

    private static Task<TaskOutcome> Done(string outcome, string code, string? detail) => Task.FromResult(new TaskOutcome(outcome, code, detail));
}

/// <summary>Locks signed-in sessions. Nothing to do when nobody is signed in.</summary>
public sealed class LockWorkstationHandler(IPowerControl power, IInteractiveSessions sessions) : IManagementTaskHandler
{
    public ManagementTaskType Type => ManagementTaskType.LockWorkstation;

    public Task<TaskOutcome> ExecuteAsync(TaskEnvelope task, Func<int, string, CancellationToken, Task> progress, CancellationToken cancellationToken)
    {
        if (!TaskParameters.TryRead(task.Parameters, [], out _, out var error))
            return Task.FromResult(new TaskOutcome(TaskOutcome.Rejected, "InvalidParameters", error));
        var active = sessions.GetSessions().Where(s => s.State == SessionState.Active).ToList();
        if (active.Count == 0) return Task.FromResult(new TaskOutcome(PowerOutcomes.Skipped, "NoActiveSession"));
        var result = power.LockSessions(active);
        return Task.FromResult(new TaskOutcome(result.Accepted ? TaskOutcome.Succeeded : TaskOutcome.Failed, result.Code, result.Detail ?? $"{active.Count} session(s)."));
    }
}

/// <summary>
/// Wakes another computer on the same network segment: this agent sends the magic packet on the
/// server's behalf. Only a MAC address, a broadcast address and the standard ports are accepted.
/// </summary>
public sealed class WakeOnLanRelayHandler(IMagicPacketSender sender) : IManagementTaskHandler
{
    private static readonly string[] Allowed = ["MacAddress", "BroadcastAddress", "Port"];

    public ManagementTaskType Type => ManagementTaskType.WakeOnLanRelay;

    public async Task<TaskOutcome> ExecuteAsync(TaskEnvelope task, Func<int, string, CancellationToken, Task> progress, CancellationToken cancellationToken)
    {
        if (!TaskParameters.TryRead(task.Parameters, Allowed, out var values, out var error))
            return new TaskOutcome(TaskOutcome.Rejected, "InvalidParameters", error);
        if (!TaskParameters.TryString(values, "MacAddress", 17, out var macText) || !TryParseMac(macText, out var mac) ||
            !TaskParameters.TryString(values, "BroadcastAddress", 15, out var broadcastText) ||
            !TaskParameters.TryInt(values, "Port", 9, 7, 9, out var port) || port == 8)
            return new TaskOutcome(TaskOutcome.Rejected, "InvalidParameters", "A valid MAC address and port 7 or 9 are required.");
        var broadcast = IPAddress.Broadcast;
        if (broadcastText is not null && (!IPAddress.TryParse(broadcastText, out broadcast!) || broadcast.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || !IsBroadcastLike(broadcast)))
            return new TaskOutcome(TaskOutcome.Rejected, "InvalidParameters", "The broadcast address must be an IPv4 broadcast address ending in .255.");
        try
        {
            await sender.SendAsync(mac, broadcast, port, cancellationToken).ConfigureAwait(false);
            return new TaskOutcome(TaskOutcome.Succeeded, "MagicPacketSent", "Sent; the target's power state is confirmed when it reports in.");
        }
        catch (System.Net.Sockets.SocketException ex)
        {
            return new TaskOutcome(TaskOutcome.Failed, "SendFailed", ex.SocketErrorCode.ToString());
        }
    }

    public static bool TryParseMac(string? text, out byte[] mac)
    {
        mac = [];
        if (text is null) return false;
        var hex = text.Replace(":", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal);
        if (hex.Length != 12 || !hex.All(Uri.IsHexDigit)) return false;
        mac = Convert.FromHexString(hex);
        // Multicast/broadcast and all-zero addresses are not computers.
        return (mac[0] & 1) == 0 && mac.Any(b => b != 0);
    }

    /// <summary>Only broadcast addresses: a relay must not become a unicast UDP sender to arbitrary hosts.</summary>
    private static bool IsBroadcastLike(IPAddress address) => address.GetAddressBytes()[3] == 255;

    /// <summary>6 × 0xFF followed by 16 repetitions of the MAC address.</summary>
    public static byte[] MagicPacket(byte[] mac)
    {
        var packet = new byte[102];
        Array.Fill(packet, (byte)0xff, 0, 6);
        for (var i = 0; i < 16; i++) mac.CopyTo(packet, 6 + i * 6);
        return packet;
    }
}
