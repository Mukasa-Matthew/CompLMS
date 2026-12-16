using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LabMonitor.Core.Configuration;
using LabMonitor.Core.Identity;
using LabMonitor.Core.Management;
using LabMonitor.Core.Security;
using LabMonitor.Infrastructure.Communication;
using LabMonitor.Infrastructure.Persistence;
using LabMonitor.Infrastructure.Security;
using LabMonitor.Server.Management;
using LabMonitor.Server.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaskStates = LabMonitor.Server.Management.TaskStates;

namespace LabMonitor.Server.Tests;

/// <summary>
/// Power and session operations through the real server, signing and agent processor. The operating
/// system calls are replaced by recording fakes: real execution awaits Windows verification.
/// </summary>
public sealed class RemoteOperationsTests : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly string keyDirectory = Path.Combine(Path.GetTempPath(), "labmonitor-keys-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> agentDirectories = [];
    private LabMonitorTestServer server = null!;
    private ManagementSigningKey key = null!;

    public async ValueTask DisposeAsync()
    {
        if (server is not null) await server.DisposeAsync();
        foreach (var directory in agentDirectories.Append(keyDirectory))
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }

    private sealed class FakePower : IPowerControl
    {
        public List<string> Calls { get; } = [];
        public PowerActionResult ScheduleRestart(TimeSpan delay, string? message) { Calls.Add($"restart {delay.TotalSeconds}"); return new(true, "RestartScheduled"); }
        public PowerActionResult ScheduleShutdown(TimeSpan delay, string? message) { Calls.Add($"shutdown {delay.TotalSeconds}"); return new(true, "ShutdownScheduled"); }
        public PowerActionResult ScheduleSleep(TimeSpan delay) { Calls.Add("sleep"); return new(true, "SleepScheduled"); }
        public PowerActionResult LockSessions(IReadOnlyList<InteractiveSession> sessions) { Calls.Add("lock"); return new(true, "SessionsLocked"); }
    }

    private sealed class FakeSessions(bool someoneActive) : IInteractiveSessions
    {
        public IReadOnlyList<InteractiveSession> GetSessions() => someoneActive ? [new InteractiveSession(2, "student", SessionState.Active)] : [];
    }

    private sealed class FakeSender : IMagicPacketSender
    {
        public List<(string Mac, string Broadcast)> Sent { get; } = [];
        public Task SendAsync(byte[] mac, IPAddress broadcast, int port, CancellationToken ct) { Sent.Add((Convert.ToHexString(mac), broadcast.ToString())); return Task.CompletedTask; }
    }

    private sealed record Computer(Guid Id, ManagementTaskProcessor Processor, FakePower Power, FakeSender Sender);

    private async Task StartAsync(params string[] verified)
    {
        var settings = new Dictionary<string, string?>
        {
            ["LabMonitor:ManagementKeyDirectory"] = keyDirectory,
            ["LabMonitor:ManagementDispatchEnabled"] = "true",
        };
        for (var i = 0; i < verified.Length; i++) settings[$"LabMonitor:WindowsVerifiedTaskTypes:{i}"] = verified[i];
        server = await LabMonitorTestServer.StartAsync(settings: settings);
        Assert.True(await server.WithDbAsync(db => new ManagementRoles(db, server.Clock).BootstrapAsync("admin", Ct)));
        await using (var scope = server.Services.CreateAsyncScope())
            key = await scope.ServiceProvider.GetRequiredService<ManagementKeyStore>().CreateAsync("test-operator", Ct);
        (await server.Admin.PostAsync($"/api/ui/management/keys/{key.KeyId}/activate", null, Ct)).EnsureSuccessStatusCode();
        (await server.Admin.PostAsync("/api/ui/management/activate", null, Ct)).EnsureSuccessStatusCode();
    }

    private async Task<Computer> ComputerAsync(string hostname, string lab, string ip, string mac, bool someoneActive = false, params string[] allowed)
    {
        var (deviceId, client) = await server.EnrollDeviceAsync(Guid.NewGuid());
        await server.WithDbAsync(async db =>
        {
            var device = await db.Devices.SingleAsync(d => d.Id == deviceId, Ct);
            device.Hostname = hostname;
            device.Location = lab;
            device.PrimaryIpAddress = ip;
            device.PrimaryMacAddress = mac;
            return await db.SaveChangesAsync(Ct);
        });
        var directory = Path.Combine(Path.GetTempPath(), "labmonitor-agent-" + Guid.NewGuid().ToString("N"));
        agentDirectories.Add(directory);
        var credentials = new InMemoryDeviceCredentialStore();
        await credentials.SaveAsync(new DeviceCredential("Bearer", client.DefaultRequestHeaders.Authorization!.Parameter!), Ct);
        var api = new HttpAgentApiClient(new ManagementPipelineTests.TestClientFactory(server), Options.Create(new AgentOptions { ServerUrl = "https://localhost/" }), credentials,
            new AgentRuntimeInfo("test-agent", "Test", false, false, DateTimeOffset.UtcNow), TimeProvider.System, NullLogger<HttpAgentApiClient>.Instance);
        var power = new FakePower();
        var sender = new FakeSender();
        var sessions = new FakeSessions(someoneActive);
        IManagementTaskHandler[] handlers =
        [
            new PowerTaskHandler(ManagementTaskType.RestartDevice, power, sessions), new PowerTaskHandler(ManagementTaskType.ShutdownDevice, power, sessions),
            new LockWorkstationHandler(power, sessions), new WakeOnLanRelayHandler(sender),
        ];
        var processor = new ManagementTaskProcessor(api, new FileExecutionJournal(new AgentPaths(directory)), new FileTrustStateStore(new AgentPaths(directory)), handlers,
            Options.Create(new ManagementOptions { Enabled = true, AllowedTaskTypes = [.. allowed], TrustedSigningKeys = [Convert.ToBase64String(key.PublicKey)] }),
            new ManagementPipelineTests.FixedIdentity(deviceId), TimeProvider.System, NullLogger<ManagementTaskProcessor>.Instance);
        Assert.Equal(ManagementCycleOutcome.NoTask, await processor.RunOnceAsync(Ct));
        return new Computer(deviceId, processor, power, sender);
    }

    private async Task<HttpResponseMessage> OperateAsync(object body) => await server.Admin.PostAsJsonAsync("/api/ui/management/operations", body, Ct);

    [Fact]
    public async Task Operations_awaiting_windows_verification_cannot_be_created()
    {
        await StartAsync();
        var pc = await ComputerAsync("LAB1-PC01", "Lab 1", "10.1.1.11", "00-1A-2B-3C-4D-01", allowed: "RestartDevice");
        using var restart = await OperateAsync(new { operation = "RestartDevice", deviceIds = new[] { pc.Id }, confirmCount = 1 });
        Assert.Equal(HttpStatusCode.Conflict, restart.StatusCode);
        var status = await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/management/status", Ct);
        Assert.False(status.GetProperty("privilegedExecutionEnabled").GetBoolean());
        Assert.Contains("RestartDevice", status.GetProperty("awaitingWindowsVerification").EnumerateArray().Select(e => e.GetString()));
        using var shell = await OperateAsync(new { operation = "RunCommand", deviceIds = new[] { pc.Id }, confirmCount = 1 });
        Assert.Equal(HttpStatusCode.BadRequest, shell.StatusCode);
    }

    [Fact]
    public async Task A_lab_restart_reports_per_computer_results_and_protects_signed_in_users()
    {
        await StartAsync("RestartDevice");
        var idle = await ComputerAsync("LAB1-PC01", "Lab 1", "10.1.1.11", "00-1A-2B-3C-4D-01", allowed: "RestartDevice");
        var busy = await ComputerAsync("LAB1-PC02", "Lab 1", "10.1.1.12", "00-1A-2B-3C-4D-02", someoneActive: true, allowed: "RestartDevice");
        var notAllowed = await ComputerAsync("LAB1-PC03", "Lab 1", "10.1.1.13", "00-1A-2B-3C-4D-03", allowed: "LockWorkstation");
        var elsewhere = await ComputerAsync("LAB2-PC01", "Lab 2", "10.1.2.11", "00-1A-2B-3C-4D-04", allowed: "RestartDevice");

        using (var mismatch = await OperateAsync(new { operation = "RestartDevice", lab = "Lab 1", delaySeconds = 120, confirmCount = 2 }))
            Assert.Equal(HttpStatusCode.BadRequest, mismatch.StatusCode);
        using (var badDelay = await OperateAsync(new { operation = "RestartDevice", lab = "Lab 1", delaySeconds = 5, confirmCount = 3 }))
            Assert.Equal(HttpStatusCode.BadRequest, badDelay.StatusCode);
        using var created = await OperateAsync(new { operation = "RestartDevice", lab = "Lab 1", delaySeconds = 120, message = "Updates tonight", confirmCount = 3 });
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var result = await created.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var targets = result.GetProperty("targets").EnumerateArray().ToDictionary(t => t.GetProperty("hostname").GetString()!, t => t.GetProperty("status").GetString());
        Assert.Equal(new Dictionary<string, string?> { ["LAB1-PC01"] = "Queued", ["LAB1-PC02"] = "Queued", ["LAB1-PC03"] = "Skipped" }, targets);

        using (var duplicate = await OperateAsync(new { operation = "RestartDevice", deviceIds = new[] { idle.Id }, confirmCount = 1 }))
            Assert.Equal("Skipped", (await duplicate.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("targets")[0].GetProperty("status").GetString());

        Assert.Equal(ManagementCycleOutcome.Completed, await idle.Processor.RunOnceAsync(Ct));
        Assert.Equal(ManagementCycleOutcome.Completed, await busy.Processor.RunOnceAsync(Ct));
        Assert.Equal(ManagementCycleOutcome.NoTask, await elsewhere.Processor.RunOnceAsync(Ct));
        Assert.Equal(["restart 120"], idle.Power.Calls);
        Assert.Empty(busy.Power.Calls);
        Assert.Empty(elsewhere.Power.Calls);
        Assert.Empty(notAllowed.Power.Calls);

        var batch = await server.Admin.GetFromJsonAsync<JsonElement>($"/api/ui/management/batches/{result.GetProperty("batchId").GetGuid()}", Ct);
        var states = batch.GetProperty("tasks").EnumerateArray().ToDictionary(t => t.GetProperty("hostname").GetString()!, t => t.GetProperty("state").GetString());
        Assert.Equal(TaskStates.Succeeded, states["LAB1-PC01"]);
        Assert.Equal(TaskStates.Skipped, states["LAB1-PC02"]);
        Assert.True(await server.WithDbAsync(db => db.AuditEvents.AnyAsync(a => a.Action == "management.operation.created" && a.Target == "Lab 1", Ct)));
    }

    [Fact]
    public async Task Scheduled_operations_are_not_delivered_before_their_time()
    {
        await StartAsync("ShutdownDevice");
        var pc = await ComputerAsync("LAB1-PC01", "Lab 1", "10.1.1.11", "00-1A-2B-3C-4D-01", allowed: "ShutdownDevice");
        using var created = await OperateAsync(new { operation = "ShutdownDevice", deviceIds = new[] { pc.Id }, notBefore = server.Clock.GetUtcNow().AddMinutes(2), confirmCount = 1 });
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        Assert.Equal(ManagementCycleOutcome.NoTask, await pc.Processor.RunOnceAsync(Ct));
        server.Clock.Advance(TimeSpan.FromMinutes(3));
        Assert.Equal(ManagementCycleOutcome.Completed, await pc.Processor.RunOnceAsync(Ct));
        Assert.Equal(["shutdown 300"], pc.Power.Calls);
    }

    [Fact]
    public async Task Wake_on_lan_is_relayed_by_an_online_computer_on_the_same_network()
    {
        await StartAsync("WakeOnLanRelay");
        var relay = await ComputerAsync("LAB1-PC01", "Lab 1", "10.1.1.11", "00-1A-2B-3C-4D-01", allowed: "WakeOnLanRelay");
        var otherNetwork = await ComputerAsync("LAB2-PC01", "Lab 2", "10.1.2.11", "00-1A-2B-3C-4D-02", allowed: "WakeOnLanRelay");
        var (sleeping, _) = await server.EnrollDeviceAsync(Guid.NewGuid());
        var (unknownMac, _) = await server.EnrollDeviceAsync(Guid.NewGuid());
        await server.WithDbAsync(async db =>
        {
            foreach (var device in await db.Devices.Where(d => d.Id == sleeping || d.Id == unknownMac).ToListAsync(Ct))
            {
                device.Hostname = device.Id == sleeping ? "LAB1-PC09" : "LAB1-PC10";
                device.PrimaryIpAddress = "10.1.1.19";
                device.PrimaryMacAddress = device.Id == sleeping ? "00:1a:2b:3c:4d:09" : null;
            }
            return await db.SaveChangesAsync(Ct);
        });

        using var created = await OperateAsync(new { operation = "WakeOnLan", deviceIds = new[] { sleeping, unknownMac }, confirmCount = 2 });
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var targets = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("targets").EnumerateArray().ToList();
        Assert.Equal("Queued", targets.Single(t => t.GetProperty("deviceId").GetGuid() == sleeping).GetProperty("status").GetString());
        Assert.Equal("Skipped", targets.Single(t => t.GetProperty("deviceId").GetGuid() == unknownMac).GetProperty("status").GetString());

        Assert.Equal(ManagementCycleOutcome.NoTask, await otherNetwork.Processor.RunOnceAsync(Ct));
        Assert.Equal(ManagementCycleOutcome.Completed, await relay.Processor.RunOnceAsync(Ct));
        Assert.Equal([("001A2B3C4D09", "10.1.1.255")], relay.Sender.Sent);
    }

    [Fact]
    public void Parameters_are_built_from_typed_fields_only()
    {
        Assert.Null(RemoteOperations.BuildParameters(new OperationRequest("RestartDevice", null, null, 90, "Bye", "Proceed", null, 1), out var json));
        Assert.Equal("""{"DelaySeconds":90,"Message":"Bye","WhenUserActive":"Proceed"}""", json);
        Assert.Null(RemoteOperations.BuildParameters(new OperationRequest("LockWorkstation", null, null, null, "ignored", null, null, 1), out var lockJson));
        Assert.Equal("{}", lockJson);
        Assert.NotNull(RemoteOperations.BuildParameters(new OperationRequest("RestartDevice", null, null, 300, "two\nlines", null, null, 1), out _));
        Assert.NotNull(RemoteOperations.BuildParameters(new OperationRequest("SleepDevice", null, null, null, null, "Force", null, 1), out _));
    }
}
