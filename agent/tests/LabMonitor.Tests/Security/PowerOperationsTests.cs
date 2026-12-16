using System.Net;
using System.Text.Json;
using LabMonitor.Core.Management;
using LabMonitor.Infrastructure.Windows.Power;

namespace LabMonitor.Tests.Security;

public sealed class PowerOperationsTests
{
    private sealed class FakePower : IPowerControl
    {
        public List<string> Calls { get; } = [];
        public bool Accept { get; set; } = true;
        public PowerActionResult ScheduleRestart(TimeSpan delay, string? message) { Calls.Add($"restart {delay.TotalSeconds} {message}"); return Result("RestartScheduled"); }
        public PowerActionResult ScheduleShutdown(TimeSpan delay, string? message) { Calls.Add($"shutdown {delay.TotalSeconds}"); return Result("ShutdownScheduled"); }
        public PowerActionResult ScheduleSleep(TimeSpan delay) { Calls.Add($"sleep {delay.TotalSeconds}"); return Result("SleepScheduled"); }
        public PowerActionResult LockSessions(IReadOnlyList<InteractiveSession> sessions) { Calls.Add($"lock {string.Join(',', sessions.Select(s => s.SessionId))}"); return Result("SessionsLocked"); }
        private PowerActionResult Result(string code) => Accept ? new(true, code) : new(false, "ShutdownRefused", "denied");
    }

    private sealed class FakeSessions(params InteractiveSession[] sessions) : IInteractiveSessions
    {
        public bool Throw { get; init; }
        public IReadOnlyList<InteractiveSession> GetSessions() => Throw ? throw new InvalidOperationException() : sessions;
    }

    private sealed class FakeSender : IMagicPacketSender
    {
        public (byte[] Mac, IPAddress Broadcast, int Port)? Sent { get; private set; }
        public Task SendAsync(byte[] macAddress, IPAddress broadcast, int port, CancellationToken cancellationToken) { Sent = (macAddress, broadcast, port); return Task.CompletedTask; }
    }

    private static readonly InteractiveSession Student = new(2, "student", SessionState.Active);
    private static readonly InteractiveSession Away = new(3, "staff", SessionState.Disconnected);

    private static TaskEnvelope Envelope(ManagementTaskType type, string parameters = "{}")
    {
        using var document = JsonDocument.Parse(parameters);
        var now = DateTimeOffset.UtcNow;
        return new TaskEnvelope(3, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, type, document.RootElement.Clone(), now, now.AddMinutes(5));
    }

    private static Task NoProgress(int percent, string message, CancellationToken ct) => System.Threading.Tasks.Task.CompletedTask;

    [Fact]
    public async Task Restart_is_skipped_by_default_when_someone_is_signed_in()
    {
        var power = new FakePower();
        var handler = new PowerTaskHandler(ManagementTaskType.RestartDevice, power, new FakeSessions(Student));
        var outcome = await handler.ExecuteAsync(Envelope(ManagementTaskType.RestartDevice), NoProgress, CancellationToken.None);
        Assert.Equal(PowerOutcomes.Skipped, outcome.Outcome);
        Assert.Equal("UserSignedIn", outcome.Code);
        Assert.Empty(power.Calls);
    }

    [Fact]
    public async Task Restart_proceeds_after_the_delay_when_explicitly_requested_or_nobody_is_active()
    {
        var power = new FakePower();
        var withUser = new PowerTaskHandler(ManagementTaskType.RestartDevice, power, new FakeSessions(Student));
        var outcome = await withUser.ExecuteAsync(Envelope(ManagementTaskType.RestartDevice, """{"DelaySeconds":600,"Message":"Maintenance","WhenUserActive":"Proceed"}"""), NoProgress, CancellationToken.None);
        Assert.Equal(TaskOutcome.Succeeded, outcome.Outcome);
        Assert.Equal("RestartScheduled", outcome.Code);
        Assert.Equal("restart 600 Maintenance", power.Calls.Single());

        // A disconnected session is not someone at the keyboard.
        var idle = new PowerTaskHandler(ManagementTaskType.ShutdownDevice, power, new FakeSessions(Away));
        Assert.Equal(TaskOutcome.Succeeded, (await idle.ExecuteAsync(Envelope(ManagementTaskType.ShutdownDevice), NoProgress, CancellationToken.None)).Outcome);
        Assert.Equal("shutdown 300", power.Calls[1]);
    }

    [Theory]
    [InlineData("""{"DelaySeconds":5}""")]
    [InlineData("""{"DelaySeconds":"300"}""")]
    [InlineData("""{"WhenUserActive":"Force"}""")]
    [InlineData("""{"Command":"shutdown /r"}""")]
    [InlineData("""{"Message":"line\nbreak"}""")]
    [InlineData("[]")]
    public async Task Unknown_or_out_of_range_parameters_are_rejected_without_acting(string parameters)
    {
        var power = new FakePower();
        var handler = new PowerTaskHandler(ManagementTaskType.RestartDevice, power, new FakeSessions());
        var outcome = await handler.ExecuteAsync(Envelope(ManagementTaskType.RestartDevice, parameters), NoProgress, CancellationToken.None);
        Assert.Equal(TaskOutcome.Rejected, outcome.Outcome);
        Assert.Empty(power.Calls);
    }

    [Fact]
    public async Task Unknown_session_state_fails_closed()
    {
        var power = new FakePower();
        var handler = new PowerTaskHandler(ManagementTaskType.SleepDevice, power, new FakeSessions { Throw = true });
        var outcome = await handler.ExecuteAsync(Envelope(ManagementTaskType.SleepDevice), NoProgress, CancellationToken.None);
        Assert.Equal(TaskOutcome.Failed, outcome.Outcome);
        Assert.Equal("SessionCheckFailed", outcome.Code);
        Assert.Empty(power.Calls);
        Assert.Throws<PlatformNotSupportedException>(() => new UnsupportedInteractiveSessions().GetSessions());
    }

    [Fact]
    public async Task Refused_power_request_is_reported_as_a_failure()
    {
        var handler = new PowerTaskHandler(ManagementTaskType.SleepDevice, new FakePower { Accept = false }, new FakeSessions());
        var outcome = await handler.ExecuteAsync(Envelope(ManagementTaskType.SleepDevice), NoProgress, CancellationToken.None);
        Assert.Equal(TaskOutcome.Failed, outcome.Outcome);
        Assert.Equal("ShutdownRefused", outcome.Code);
        Assert.False(new UnsupportedPowerControl().ScheduleRestart(TimeSpan.FromMinutes(1), null).Accepted);
    }

    [Fact]
    public async Task Lock_targets_active_sessions_and_skips_when_nobody_is_signed_in()
    {
        var power = new FakePower();
        var outcome = await new LockWorkstationHandler(power, new FakeSessions(Student, Away)).ExecuteAsync(Envelope(ManagementTaskType.LockWorkstation), NoProgress, CancellationToken.None);
        Assert.Equal(TaskOutcome.Succeeded, outcome.Outcome);
        Assert.Equal("lock 2", power.Calls.Single());
        var empty = await new LockWorkstationHandler(power, new FakeSessions()).ExecuteAsync(Envelope(ManagementTaskType.LockWorkstation), NoProgress, CancellationToken.None);
        Assert.Equal(PowerOutcomes.Skipped, empty.Outcome);
        var extra = await new LockWorkstationHandler(power, new FakeSessions(Student)).ExecuteAsync(Envelope(ManagementTaskType.LockWorkstation, """{"User":"x"}"""), NoProgress, CancellationToken.None);
        Assert.Equal(TaskOutcome.Rejected, extra.Outcome);
    }

    [Fact]
    public async Task Wake_on_lan_sends_a_standard_magic_packet_to_a_broadcast_address_only()
    {
        var sender = new FakeSender();
        var handler = new WakeOnLanRelayHandler(sender);
        var outcome = await handler.ExecuteAsync(Envelope(ManagementTaskType.WakeOnLanRelay, """{"MacAddress":"00-1A-2B-3C-4D-5E","BroadcastAddress":"192.168.10.255"}"""), NoProgress, CancellationToken.None);
        Assert.Equal(TaskOutcome.Succeeded, outcome.Outcome);
        Assert.Equal(Convert.FromHexString("001A2B3C4D5E"), sender.Sent!.Value.Mac);
        Assert.Equal(IPAddress.Parse("192.168.10.255"), sender.Sent.Value.Broadcast);
        Assert.Equal(9, sender.Sent.Value.Port);

        var packet = WakeOnLanRelayHandler.MagicPacket(Convert.FromHexString("001A2B3C4D5E"));
        Assert.Equal(102, packet.Length);
        Assert.All(packet[..6], b => Assert.Equal(0xff, b));
        Assert.Equal(Convert.FromHexString("001A2B3C4D5E"), packet[96..102]);
    }

    [Theory]
    [InlineData("""{"MacAddress":"FF-FF-FF-FF-FF-FF"}""")]
    [InlineData("""{"MacAddress":"00-00-00-00-00-00"}""")]
    [InlineData("""{"MacAddress":"00-1A-2B-3C-4D"}""")]
    [InlineData("""{"MacAddress":"00-1A-2B-3C-4D-5E","BroadcastAddress":"10.0.0.7"}""")]
    [InlineData("""{"MacAddress":"00-1A-2B-3C-4D-5E","Port":53}""")]
    [InlineData("""{"MacAddress":"00-1A-2B-3C-4D-5E","Target":"10.0.0.1"}""")]
    public async Task Wake_on_lan_refuses_anything_but_a_unicast_mac_and_a_broadcast_destination(string parameters)
    {
        var sender = new FakeSender();
        var outcome = await new WakeOnLanRelayHandler(sender).ExecuteAsync(Envelope(ManagementTaskType.WakeOnLanRelay, parameters), NoProgress, CancellationToken.None);
        Assert.Equal(TaskOutcome.Rejected, outcome.Outcome);
        Assert.Null(sender.Sent);
    }
}
