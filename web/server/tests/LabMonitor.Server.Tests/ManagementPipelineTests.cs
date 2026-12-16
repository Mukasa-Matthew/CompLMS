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
/// The full management path with the real server, PostgreSQL, signing key storage and the real
/// agent processor, HTTPS client and file journal. Only the inventory collection step is replaced
/// by a recording handler, because the collectors require Windows.
/// </summary>
public sealed class ManagementPipelineTests : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly string keyDirectory = Path.Combine(Path.GetTempPath(), "labmonitor-keys-" + Guid.NewGuid().ToString("N"));
    private readonly string agentDirectory = Path.Combine(Path.GetTempPath(), "labmonitor-agent-" + Guid.NewGuid().ToString("N"));
    private LabMonitorTestServer server = null!;

    public async ValueTask DisposeAsync()
    {
        if (server is not null) await server.DisposeAsync();
        foreach (var directory in new[] { keyDirectory, agentDirectory })
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }

    private async Task StartAsync(bool dispatchEnabled = true)
    {
        server = await LabMonitorTestServer.StartAsync(settings: new Dictionary<string, string?>
        {
            ["LabMonitor:ManagementKeyDirectory"] = keyDirectory,
            ["LabMonitor:ManagementDispatchEnabled"] = dispatchEnabled ? "true" : "false",
        });
        Assert.True(await server.WithDbAsync(db => new ManagementRoles(db, server.Clock).BootstrapAsync("admin", Ct)));
    }

    private async Task<ManagementSigningKey> CreateKeyAsync()
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ManagementKeyStore>().CreateAsync("test-operator", Ct);
    }

    private async Task<JsonElement> StatusAsync() => await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/management/status", Ct);

    private async Task<HttpResponseMessage> CreateTaskAsync(Guid device, string type = "RefreshInventory") =>
        await server.Admin.PostAsJsonAsync("/api/ui/management/tasks", new { deviceId = device, type }, Ct);

    private async Task ActivateAsync(string keyId)
    {
        using (var key = await server.Admin.PostAsync($"/api/ui/management/keys/{keyId}/activate", null, Ct))
            Assert.True(key.StatusCode == HttpStatusCode.NoContent, $"Key activation: {key.StatusCode} {await key.Content.ReadAsStringAsync(Ct)}");
        using var activate = await server.Admin.PostAsync("/api/ui/management/activate", null, Ct);
        Assert.True(activate.StatusCode == HttpStatusCode.NoContent, $"Management activation: {activate.StatusCode} {await activate.Content.ReadAsStringAsync(Ct)}");
    }

    private sealed class Agent
    {
        public required ManagementTaskProcessor Processor { get; init; }
        public required RecordingInventoryHandler Handler { get; init; }
    }

    private Agent CreateAgent(Guid deviceId, string credential, params byte[][] trustedKeys)
    {
        var credentials = new InMemoryDeviceCredentialStore();
        credentials.SaveAsync(new DeviceCredential("Bearer", credential), Ct).GetAwaiter().GetResult();
        var agentOptions = Options.Create(new AgentOptions { ServerUrl = "https://localhost/" });
        var client = new HttpAgentApiClient(new TestClientFactory(server), agentOptions, credentials,
            new AgentRuntimeInfo("test-agent", "Test", false, false, DateTimeOffset.UtcNow), TimeProvider.System, NullLogger<HttpAgentApiClient>.Instance);
        var handler = new RecordingInventoryHandler();
        var processor = new ManagementTaskProcessor(client, new FileExecutionJournal(new AgentPaths(agentDirectory)), new FileTrustStateStore(new AgentPaths(agentDirectory)), [handler],
            Options.Create(new ManagementOptions
            {
                Enabled = true, AllowedTaskTypes = ["RefreshInventory"],
                TrustedSigningKeys = [.. trustedKeys.Select(Convert.ToBase64String)],
            }),
            new FixedIdentity(deviceId), TimeProvider.System, NullLogger<ManagementTaskProcessor>.Instance);
        return new Agent { Processor = processor, Handler = handler };
    }

    [Fact]
    public async Task Management_cannot_activate_without_an_integrated_recovery_anchor()
    {
        await StartAsync();
        var key = await CreateKeyAsync();
        using (var keyActivation = await server.Admin.PostAsync($"/api/ui/management/keys/{key.KeyId}/activate", null, Ct))
            Assert.Equal(HttpStatusCode.NoContent, keyActivation.StatusCode);
        using var response = await server.Admin.PostAsync("/api/ui/management/activate", null, Ct);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var status = await StatusAsync();
        Assert.False(status.GetProperty("executionEnabled").GetBoolean());
        Assert.Contains(status.GetProperty("blockers").EnumerateArray(), b => b.GetString()!.Contains("independent recovery anchor"));
        Assert.Equal(HttpStatusCode.OK, (await server.Admin.GetAsync("/healthz", Ct)).StatusCode);
        var (_, client) = await server.EnrollDeviceAsync(Guid.NewGuid());
        using var poll = await client.PostAsJsonAsync("/api/v1/agents/management/poll",
            new { protocolVersion = 3, capabilities = new[] { "RefreshInventory" }, trustSequence = 0, highestEpoch = 0 }, Ct);
        Assert.Equal(HttpStatusCode.NoContent, poll.StatusCode);
    }

    [Fact]
    public async Task Existing_lease_cannot_be_acknowledged_when_recovery_integrity_is_unavailable()
    {
        await StartAsync();
        var (deviceId, client) = await server.EnrollDeviceAsync(Guid.NewGuid());
        var taskId = Guid.NewGuid();
        var now = server.Clock.GetUtcNow();
        await server.WithDbAsync(async db =>
        {
            db.DeviceTasks.Add(new DeviceTask { Id = taskId, DeviceId = deviceId, Type = "RefreshInventory", State = TaskStates.Queued,
                CreatedAt = now, ExpiresAt = now.AddMinutes(10) });
            return await db.SaveChangesAsync(Ct);
        });
        var lease = (await server.WithDbAsync(db => new TaskQueue(db).TryLeaseAsync(taskId, deviceId, now, TimeSpan.FromMinutes(5), Ct)))!.Value;
        using var response = await client.PostAsJsonAsync($"/api/v1/agents/management/tasks/{taskId}/ack", new { leaseId = lease }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(TaskStates.Leased, await server.WithDbAsync(async db => (await db.DeviceTasks.SingleAsync(t => t.Id == taskId, Ct)).State));
    }

    [Fact]
    public async Task Dashboard_to_agent_and_back_runs_a_signed_inventory_refresh_once_with_full_audit()
    {
        await StartAsync();
        var key = await CreateKeyAsync();
        Assert.False((await StatusAsync()).GetProperty("executionEnabled").GetBoolean());
        var (deviceId, deviceClient) = await server.EnrollDeviceAsync(Guid.NewGuid());
        var credential = deviceClient.DefaultRequestHeaders.Authorization!.Parameter!;

        using (var early = await CreateTaskAsync(deviceId))
            Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);

        await ActivateAsync(key.KeyId);
        var status = await StatusAsync();
        Assert.True(status.GetProperty("executionEnabled").GetBoolean());
        Assert.False(status.GetProperty("privilegedExecutionEnabled").GetBoolean());

        // The computer has not polled yet, so it has not declared that it allows the task.
        using (var unsupported = await CreateTaskAsync(deviceId))
            Assert.Equal(HttpStatusCode.Conflict, unsupported.StatusCode);
        var agent = CreateAgent(deviceId, credential, key.PublicKey);
        Assert.Equal(ManagementCycleOutcome.NoTask, await agent.Processor.RunOnceAsync(Ct));

        using (var privileged = await CreateTaskAsync(deviceId, "RestartDevice"))
            Assert.Equal(HttpStatusCode.BadRequest, privileged.StatusCode);
        using (var shell = await CreateTaskAsync(deviceId, "RunShell"))
            Assert.Equal(HttpStatusCode.BadRequest, shell.StatusCode);
        using var created = await CreateTaskAsync(deviceId);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var taskId = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        using (var duplicate = await CreateTaskAsync(deviceId))
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        Assert.Equal(ManagementCycleOutcome.Completed, await agent.Processor.RunOnceAsync(Ct));
        Assert.Equal([taskId], agent.Handler.Runs);
        Assert.Equal(ManagementCycleOutcome.NoTask, await agent.Processor.RunOnceAsync(Ct));
        Assert.Single(agent.Handler.Runs);

        var tasks = await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/management/tasks", Ct);
        var task = tasks.EnumerateArray().Single(t => t.GetProperty("id").GetGuid() == taskId);
        Assert.Equal(TaskStates.Succeeded, task.GetProperty("state").GetString());
        Assert.Equal("Succeeded", task.GetProperty("outcome").GetString());
        Assert.Equal("InventoryQueued", task.GetProperty("resultCode").GetString());
        Assert.Equal(100, task.GetProperty("progressPercent").GetInt32());
        Assert.Equal(key.KeyId, task.GetProperty("signingKeyId").GetString());
        Assert.Equal("admin", task.GetProperty("createdBy").GetString());
        foreach (var field in new[] { "leasedAt", "startedAt", "completedAt" })
            Assert.NotEqual(JsonValueKind.Null, task.GetProperty(field).ValueKind);

        var audit = await server.WithDbAsync(db => db.AuditEvents.Select(a => a.Action).ToListAsync(Ct));
        Assert.Contains("management.key.created", audit);
        Assert.Contains("management.key.activated", audit);
        Assert.Contains("management.activated", audit);
        Assert.Contains("management.task.created", audit);
        Assert.Contains("management.task.leased", audit);
        Assert.Contains("management.task.completed", audit);

        // Finished task records go with a deleted computer; the audit trail stays.
        using (var delete = await server.Admin.DeleteAsync($"/api/ui/devices/{deviceId}", Ct))
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Contains("management.task.completed", await server.WithDbAsync(db => db.AuditEvents.Select(a => a.Action).ToListAsync(Ct)));
    }

    private async Task<Guid> SendRefreshAsync(Guid deviceId)
    {
        using var created = await CreateTaskAsync(deviceId);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        return (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task Exhausted_recovery_counters_cannot_wrap_and_activate_management()
    {
        await StartAsync();
        var key = await CreateKeyAsync();
        await ActivateAsync(key.KeyId);
        using (var begin = await server.Admin.PostAsync("/api/ui/management/recovery/begin", null, Ct))
            Assert.Equal(HttpStatusCode.NoContent, begin.StatusCode);
        await server.WithDbAsync(async db =>
        {
            var state = await db.ManagementRecoveryStates.SingleAsync(Ct);
            state.HighestReportedEpoch = long.MaxValue;
            state.HighestReportedTrustSequence = long.MaxValue;
            return await db.SaveChangesAsync(Ct);
        });
        using var activate = await server.Admin.PostAsync("/api/ui/management/activate", null, Ct);
        Assert.Equal(HttpStatusCode.Conflict, activate.StatusCode);
        var status = await StatusAsync();
        Assert.False(status.GetProperty("executionEnabled").GetBoolean());
        Assert.True(status.GetProperty("epoch").GetInt64() > 0);
    }

    [Fact]
    public async Task Unverified_extreme_agent_counters_cannot_change_global_recovery_or_block_another_device()
    {
        await StartAsync();
        var key = await CreateKeyAsync();
        await ActivateAsync(key.KeyId);
        var (_, malicious) = await server.EnrollDeviceAsync(Guid.NewGuid());
        var (deviceId, normalClient) = await server.EnrollDeviceAsync(Guid.NewGuid());
        var normal = CreateAgent(deviceId, normalClient.DefaultRequestHeaders.Authorization!.Parameter!, key.PublicKey);
        Assert.Equal(ManagementCycleOutcome.NoTask, await normal.Processor.RunOnceAsync(Ct));
        var before = await StatusAsync();
        using var response = await malicious.PostAsJsonAsync("/api/v1/agents/management/poll",
            new { protocolVersion = 3, capabilities = new[] { "RefreshInventory" }, highestEpoch = long.MaxValue, trustSequence = long.MaxValue }, Ct);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var after = await StatusAsync();
        Assert.Equal(before.GetProperty("epoch").GetInt64(), after.GetProperty("epoch").GetInt64());
        Assert.Equal(ManagementStatuses.Active, after.GetProperty("status").GetString());
        Assert.True(after.GetProperty("executionEnabled").GetBoolean());
        var task = await SendRefreshAsync(deviceId);
        Assert.Equal(ManagementCycleOutcome.Completed, await normal.Processor.RunOnceAsync(Ct));
        Assert.Contains(task, normal.Handler.Runs);
    }

    [Fact]
    public async Task A_device_reporting_newer_state_is_quarantined_without_changing_global_recovery()
    {
        await StartAsync();
        var key = await CreateKeyAsync();
        await ActivateAsync(key.KeyId);
        var (deviceId, deviceClient) = await server.EnrollDeviceAsync(Guid.NewGuid());
        var agent = CreateAgent(deviceId, deviceClient.DefaultRequestHeaders.Authorization!.Parameter!, key.PublicKey);
        Assert.Equal(ManagementCycleOutcome.NoTask, await agent.Processor.RunOnceAsync(Ct));
        await SendRefreshAsync(deviceId);
        Assert.Equal(ManagementCycleOutcome.Completed, await agent.Processor.RunOnceAsync(Ct));
        var epoch = (await StatusAsync()).GetProperty("epoch").GetInt64();
        Assert.True(epoch >= 1);

        // Simulate restoring a backup taken before the current epoch and trust sequence.
        await server.WithDbAsync(async db =>
        {
            var state = await db.ManagementRecoveryStates.SingleAsync(Ct);
            state.Epoch = epoch - 1;
            state.TrustSequence = 0;
            state.HighestReportedEpoch = 0;
            state.HighestReportedTrustSequence = 0;
            return await db.SaveChangesAsync(Ct);
        });
        await SendRefreshAsync(deviceId);

        Assert.Equal(ManagementCycleOutcome.NoTask, await agent.Processor.RunOnceAsync(Ct));
        Assert.Single(agent.Handler.Runs);
        var status = await StatusAsync();
        Assert.Equal(ManagementStatuses.Active, status.GetProperty("status").GetString());
        Assert.True(status.GetProperty("executionEnabled").GetBoolean());
        Assert.False(await server.WithDbAsync(db => db.AuditEvents.AnyAsync(a => a.Action == "management.rollback.detected", Ct)));
        Assert.Equal(epoch - 1, status.GetProperty("epoch").GetInt64());
        // This is only device-local quarantine, not proof of fleet-wide rollback detection.
        // An operator must initiate recovery after a restore until an independent anchor exists.
    }

    [Fact]
    public async Task Keys_rotate_and_revoke_through_signed_trust_updates_the_agent_verifies()
    {
        await StartAsync();
        var first = await CreateKeyAsync();
        await ActivateAsync(first.KeyId);
        var (deviceId, deviceClient) = await server.EnrollDeviceAsync(Guid.NewGuid());
        // The agent is configured with the first key only.
        var agent = CreateAgent(deviceId, deviceClient.DefaultRequestHeaders.Authorization!.Parameter!, first.PublicKey);

        // A standby key is created; the next poll delivers it in a bundle signed by the first key.
        var second = await CreateKeyAsync();
        Assert.Equal(ManagementCycleOutcome.NoTask, await agent.Processor.RunOnceAsync(Ct));
        using (var rotate = await server.Admin.PostAsync($"/api/ui/management/keys/{second.KeyId}/activate", null, Ct))
            Assert.Equal(HttpStatusCode.NoContent, rotate.StatusCode);
        var signedBySecond = await SendRefreshAsync(deviceId);
        Assert.Equal(ManagementCycleOutcome.Completed, await agent.Processor.RunOnceAsync(Ct));
        Assert.Equal([signedBySecond], agent.Handler.Runs);
        Assert.Equal(second.KeyId, await server.WithDbAsync(db => db.DeviceTasks.Where(t => t.Id == signedBySecond).Select(t => t.SigningKeyId).SingleAsync(Ct)));

        // Revoking the first key reaches the agent in a bundle signed by the second key and is persisted.
        using (var revoke = await server.Admin.PostAsync($"/api/ui/management/keys/{first.KeyId}/revoke", null, Ct))
            Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        Assert.Equal(ManagementCycleOutcome.NoTask, await agent.Processor.RunOnceAsync(Ct));
        var stored = await new FileTrustStateStore(new AgentPaths(agentDirectory)).LoadAsync(Ct);
        Assert.Contains(first.KeyId, stored.State!.RevokedKeyIds);
        Assert.Equal((await StatusAsync()).GetProperty("trustSequence").GetInt64(), stored.State.Sequence);
    }

    [Fact]
    public async Task Another_device_cannot_acknowledge_or_report_a_task_and_old_generations_never_dispatch()
    {
        await StartAsync();
        var key = await CreateKeyAsync();
        await ActivateAsync(key.KeyId);
        var (deviceId, deviceClient) = await server.EnrollDeviceAsync(Guid.NewGuid());
        var (_, otherClient) = await server.EnrollDeviceAsync(Guid.NewGuid());
        // A real agent reports the trust sequence it accepted; this one is already up to date.
        var trustSequence = (await StatusAsync()).GetProperty("trustSequence").GetInt64();
        var poll = new { protocolVersion = 3, capabilities = new[] { "RefreshInventory" }, trustSequence };
        using (var first = await deviceClient.PostAsJsonAsync("/api/v1/agents/management/poll", poll, Ct))
            Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        using var created = await CreateTaskAsync(deviceId);
        var taskId = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();

        using (var stolen = await otherClient.PostAsJsonAsync("/api/v1/agents/management/poll", poll, Ct))
            Assert.Equal(HttpStatusCode.NoContent, stolen.StatusCode);
        using var leased = await deviceClient.PostAsJsonAsync("/api/v1/agents/management/poll", poll, Ct);
        var lease = await leased.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var leaseId = lease.GetProperty("leaseId").GetGuid();
        using (var ack = await otherClient.PostAsJsonAsync($"/api/v1/agents/management/tasks/{taskId}/ack", new { leaseId }, Ct))
            Assert.Equal(HttpStatusCode.Conflict, ack.StatusCode);
        using (var result = await otherClient.PostAsJsonAsync($"/api/v1/agents/management/tasks/{taskId}/result", new { leaseId, outcome = "Succeeded", code = "Done" }, Ct))
            Assert.Equal(HttpStatusCode.Conflict, result.StatusCode);
        using (var wrongLease = await deviceClient.PostAsJsonAsync($"/api/v1/agents/management/tasks/{taskId}/ack", new { leaseId = Guid.NewGuid() }, Ct))
            Assert.Equal(HttpStatusCode.Conflict, wrongLease.StatusCode);
        using (var unauthenticated = await server.CreateClient().PostAsJsonAsync("/api/v1/agents/management/poll", poll, Ct))
            Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);

        // Recovery moves the leased task to review and starts a new generation; nothing old is offered again.
        using (var begin = await server.Admin.PostAsync("/api/ui/management/recovery/begin", null, Ct))
            Assert.Equal(HttpStatusCode.NoContent, begin.StatusCode);
        Assert.False((await StatusAsync()).GetProperty("executionEnabled").GetBoolean());
        using (var blocked = await CreateTaskAsync(deviceId))
            Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal(TaskStates.NeedsReview, await server.WithDbAsync(db => db.DeviceTasks.Where(t => t.Id == taskId).Select(t => t.State).SingleAsync(Ct)));

        // The agent's late result reconciles the reviewed task with an audit note.
        using (var late = await deviceClient.PostAsJsonAsync($"/api/v1/agents/management/tasks/{taskId}/result", new { leaseId, outcome = "Interrupted", code = "AgentStoppedDuringTask" }, Ct))
            Assert.Equal(HttpStatusCode.OK, late.StatusCode);
        Assert.Equal(TaskStates.Failed, await server.WithDbAsync(db => db.DeviceTasks.Where(t => t.Id == taskId).Select(t => t.State).SingleAsync(Ct)));
        Assert.True(await server.WithDbAsync(db => db.AuditEvents.AnyAsync(a => a.Detail!.Contains("reconciled after review flag"), Ct)));

        using (var reactivate = await server.Admin.PostAsync("/api/ui/management/activate", null, Ct))
            Assert.Equal(HttpStatusCode.NoContent, reactivate.StatusCode);
        await server.WithDbAsync(async db =>
        {
            db.DeviceTasks.Add(new DeviceTask { Id = Guid.NewGuid(), DeviceId = deviceId, Type = "RefreshInventory", State = TaskStates.Queued,
                CreatedAt = server.Clock.GetUtcNow(), ExpiresAt = server.Clock.GetUtcNow().AddMinutes(30), Generation = Guid.NewGuid(), CreatedBy = "forged" });
            return await db.SaveChangesAsync(Ct);
        });
        // Reactivation raised the trust sequence, so the answer may carry a newer trust bundle, but no task.
        using (var forged = await deviceClient.PostAsJsonAsync("/api/v1/agents/management/poll", poll, Ct))
        {
            if (forged.StatusCode != HttpStatusCode.NoContent)
            {
                var body = await forged.Content.ReadFromJsonAsync<JsonElement>(Ct);
                Assert.Equal(JsonValueKind.Null, body.GetProperty("taskId").ValueKind);
                Assert.Equal(JsonValueKind.Object, body.GetProperty("trust").ValueKind);
            }
        }

        // A computer with unfinished management work cannot be deleted.
        using (var delete = await server.Admin.DeleteAsync($"/api/ui/devices/{deviceId}", Ct))
            Assert.Equal(HttpStatusCode.Conflict, delete.StatusCode);
    }

    [Fact]
    public async Task Key_rotation_requires_agents_to_trust_the_new_key_and_revocation_stops_dispatch()
    {
        await StartAsync();
        var oldKey = await CreateKeyAsync();
        await ActivateAsync(oldKey.KeyId);
        var (deviceId, deviceClient) = await server.EnrollDeviceAsync(Guid.NewGuid());
        var credential = deviceClient.DefaultRequestHeaders.Authorization!.Parameter!;
        var oldOnly = CreateAgent(deviceId, credential, oldKey.PublicKey);
        Assert.Equal(ManagementCycleOutcome.NoTask, await oldOnly.Processor.RunOnceAsync(Ct));

        var newKey = await CreateKeyAsync();
        using (var rotate = await server.Admin.PostAsync($"/api/ui/management/keys/{newKey.KeyId}/activate", null, Ct))
            Assert.Equal(HttpStatusCode.NoContent, rotate.StatusCode);
        Assert.Equal(SigningKeyStates.Retired, await server.WithDbAsync(db => db.ManagementSigningKeys.Where(k => k.KeyId == oldKey.KeyId).Select(k => k.State).SingleAsync(Ct)));

        using (var created = await CreateTaskAsync(deviceId))
            Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        Assert.Equal(ManagementCycleOutcome.Rejected, await oldOnly.Processor.RunOnceAsync(Ct));
        Assert.Empty(oldOnly.Handler.Runs);
        var rejected = await server.WithDbAsync(db => db.DeviceTasks.SingleAsync(Ct));
        Assert.Equal(("Rejected", AdmissionResult.VerificationFailed), (rejected.Outcome, rejected.ResultCode));

        var rotated = CreateAgent(deviceId, credential, oldKey.PublicKey, newKey.PublicKey);
        using (var again = await CreateTaskAsync(deviceId))
            Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(ManagementCycleOutcome.Completed, await rotated.Processor.RunOnceAsync(Ct));
        Assert.Single(rotated.Handler.Runs);

        using (var revoke = await server.Admin.PostAsync($"/api/ui/management/keys/{newKey.KeyId}/revoke", null, Ct))
            Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        var status = await StatusAsync();
        Assert.False(status.GetProperty("executionEnabled").GetBoolean());
        using (var blocked = await CreateTaskAsync(deviceId))
            Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        using (var reuse = await server.Admin.PostAsync($"/api/ui/management/keys/{newKey.KeyId}/activate", null, Ct))
            Assert.Equal(HttpStatusCode.Conflict, reuse.StatusCode);
        Assert.True(await server.WithDbAsync(db => db.AuditEvents.AnyAsync(a => a.Action == "management.key.revoked", Ct)));
    }

    [Fact]
    public async Task Dispatch_stays_off_unless_configured_and_requires_task_permission()
    {
        await StartAsync(dispatchEnabled: false);
        var key = await CreateKeyAsync();
        using (var activateKey = await server.Admin.PostAsync($"/api/ui/management/keys/{key.KeyId}/activate", null, Ct))
            Assert.Equal(HttpStatusCode.NoContent, activateKey.StatusCode);
        using (var activate = await server.Admin.PostAsync("/api/ui/management/activate", null, Ct))
            Assert.Equal(HttpStatusCode.Conflict, activate.StatusCode);
        Assert.Contains("ManagementDispatchEnabled", (await StatusAsync()).GetProperty("blockers")[0].GetString());

        using var create = await server.Admin.PostAsJsonAsync("/api/ui/users", new { username = "auditor", password = "A strong password 123" }, Ct);
        var auditor = await server.WithDbAsync(db => db.AdminUsers.SingleAsync(u => u.Username == "auditor", Ct));
        using (var grant = await server.Admin.PostAsJsonAsync("/api/ui/management/roles/grant", new { userId = auditor.Id, role = "ManagementAuditor" }, Ct))
            Assert.Equal(HttpStatusCode.NoContent, grant.StatusCode);
        var client = server.CreateClient();
        using (var login = await client.PostAsJsonAsync("/api/ui/auth/login", new { username = "auditor", password = "A strong password 123" }, Ct))
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        using (var tasks = await client.GetAsync("/api/ui/management/tasks", Ct))
            Assert.Equal(HttpStatusCode.OK, tasks.StatusCode);
        using (var denied = await client.PostAsJsonAsync("/api/ui/management/tasks", new { deviceId = Guid.NewGuid(), type = "RefreshInventory" }, Ct))
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using (var keyDenied = await client.PostAsync($"/api/ui/management/keys/{key.KeyId}/revoke", null, Ct))
            Assert.Equal(HttpStatusCode.Forbidden, keyDenied.StatusCode);
    }

    [Fact]
    public async Task Key_storage_must_be_private_and_outside_the_web_root()
    {
        if (OperatingSystem.IsWindows()) { Assert.Skip("Unix permissions only."); return; }
        await StartAsync();
        Directory.CreateDirectory(keyDirectory);
        File.SetUnixFileMode(keyDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        await Assert.ThrowsAsync<InvalidOperationException>(CreateKeyAsync);
        File.SetUnixFileMode(keyDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var key = await CreateKeyAsync();
        var file = Path.Combine(keyDirectory, key.KeyId + ".pem");
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        using var refused = await server.Admin.PostAsync($"/api/ui/management/keys/{key.KeyId}/activate", null, Ct);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var keys = await server.Admin.GetStringAsync("/api/ui/management/keys", Ct);
        Assert.DoesNotContain("PRIVATE", keys);
    }

    internal sealed class RecordingInventoryHandler : IManagementTaskHandler
    {
        public List<Guid> Runs { get; } = [];
        public ManagementTaskType Type => ManagementTaskType.RefreshInventory;

        public async Task<TaskOutcome> ExecuteAsync(TaskEnvelope task, Func<int, string, CancellationToken, Task> progress, CancellationToken ct)
        {
            Runs.Add(task.TaskId);
            await progress(50, "Collecting inventory", ct);
            return new TaskOutcome(TaskOutcome.Succeeded, "InventoryQueued", "Hardware: Submitted; software: Submitted");
        }
    }

    internal sealed class FixedIdentity(Guid deviceId) : IAgentIdentityProvider
    {
        public AgentIdentity Current { get; } = new() { InstallationId = Guid.NewGuid(), DeviceId = deviceId.ToString(), CreatedAtUtc = DateTimeOffset.UtcNow };
        public Task<AgentIdentity> InitializeAsync(CancellationToken cancellationToken) => Task.FromResult(Current);
        public Task<AgentIdentity> SetDeviceIdAsync(string? deviceId, CancellationToken cancellationToken) => Task.FromResult(Current);
    }

    internal sealed class TestClientFactory(LabMonitorTestServer server) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => server.CreateClient();
    }
}
