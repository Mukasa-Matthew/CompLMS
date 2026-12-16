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
using LabMonitor.Server.SoftwareCatalog;
using LabMonitor.Server.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaskStates = LabMonitor.Server.Management.TaskStates;

namespace LabMonitor.Server.Tests;

/// <summary>
/// Single-computer deployment end to end: approved package → readiness → signed task → authenticated
/// download → checksum → (simulated) installer → registry verification → result and audit. The
/// Windows-specific parts (process, registry, disk) are fakes; real execution awaits Windows verification.
/// </summary>
public sealed class DeploymentTests : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Reason = "Downloaded from the publisher's official release page; checksum compared with the published value.";
    private readonly string root = Directory.CreateTempSubdirectory("labmonitor-deploy-").FullName;
    private LabMonitorTestServer server = null!;
    private FakeClamd clamd = null!;
    private ManagementSigningKey key = null!;

    public async ValueTask DisposeAsync()
    {
        if (server is not null) await server.DisposeAsync();
        if (clamd is not null) await clamd.DisposeAsync();
        Directory.Delete(root, recursive: true);
    }

    private sealed class Runner(Apps apps) : IProcessRunner
    {
        public List<(string File, bool Existed)> Runs { get; } = [];
        public Task<ProcessRunResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct)
        {
            Runs.Add((fileName, File.Exists(fileName)));
            apps.Installed.Add(new RegisteredApplication("Git", "2.56.1.2"));
            return Task.FromResult(new ProcessRunResult(0, false));
        }
    }

    private sealed class Apps : IInstalledApplications
    {
        public List<RegisteredApplication> Installed { get; } = [];
        public IReadOnlyList<RegisteredApplication> List() => Installed;
    }

    private sealed class NoRestart : IPendingRestart { public bool IsPending() => false; }
    private sealed class PlentyOfDisk : ISystemDiskSpace { public long? FreeBytes() => 50L << 30; }
    private sealed class Storage(string directory) : IDeploymentStorage
    {
        public string PathFor(Guid taskId, string extension) { Directory.CreateDirectory(directory); return Path.Combine(directory, taskId.ToString("N") + extension); }
        public string MsiExecPath => "msiexec.exe";
    }

    private sealed record Computer(Guid Id, ManagementTaskProcessor Processor, Runner Runner, HttpClient Client);

    // A computer may support monitoring refresh without supporting installation. This lets
    // readiness tests observe a valid agent capability report while keeping installs disabled.
    private sealed class RefreshHandler : IManagementTaskHandler
    {
        public ManagementTaskType Type => ManagementTaskType.RefreshInventory;
        public Task<TaskOutcome> ExecuteAsync(TaskEnvelope task, Func<int, string, CancellationToken, Task> progress, CancellationToken ct) =>
            Task.FromResult(new TaskOutcome(TaskOutcome.Succeeded, "Done"));
    }

    private async Task StartAsync(bool verified = true)
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("Catalog storage and the fake scanner require Unix.");
        clamd = new FakeClamd();
        var settings = new Dictionary<string, string?>
        {
            ["LabMonitor:CatalogDirectory"] = Path.Combine(root, "catalog"),
            ["LabMonitor:CatalogMaxFileBytes"] = "65536",
            ["LabMonitor:CatalogQuotaBytes"] = "1048576",
            ["LabMonitor:ClamAvSocket"] = clamd.Path,
            ["LabMonitor:ClamAvMaxSignatureAge"] = "36500.00:00:00",
            ["LabMonitor:ManagementKeyDirectory"] = Path.Combine(root, "keys"),
            ["LabMonitor:ManagementDispatchEnabled"] = "true",
        };
        if (verified) settings["LabMonitor:WindowsVerifiedTaskTypes:0"] = "InstallSoftware";
        server = await LabMonitorTestServer.StartAsync(settings: settings);
        Assert.True(await server.WithDbAsync(db => new ManagementRoles(db, server.Clock).BootstrapAsync("admin", Ct)));
        await using (var scope = server.Services.CreateAsyncScope())
            key = await scope.ServiceProvider.GetRequiredService<ManagementKeyStore>().CreateAsync("test-operator", Ct);
        (await server.Admin.PostAsync($"/api/ui/management/keys/{key.KeyId}/activate", null, Ct)).EnsureSuccessStatusCode();
        (await server.Admin.PostAsync("/api/ui/management/activate", null, Ct)).EnsureSuccessStatusCode();
    }

    private async Task<Guid> ApprovedVersionAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/ui/catalog/artifacts") { Content = new ByteArrayContent(TestPe.Unsigned(fill: 7)) };
        request.Headers.Add("X-Installer-Name", "Git-2.56.1.2-64-bit.exe");
        using var upload = await server.Admin.SendAsync(request, Ct);
        var artifact = (await upload.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        await server.Services.GetServices<IHostedService>().OfType<CatalogAnalysisService>().Single().ProcessOneAsync(Ct);
        var package = (await (await server.Admin.PostAsJsonAsync("/api/ui/catalog/packages", new { name = "Git for Windows" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        var version = (await (await server.Admin.PostAsJsonAsync($"/api/ui/catalog/packages/{package}/versions", new { artifactId = artifact, version = "2.56.1.2" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        async Task Post(string path, object? body = null) => (await server.Admin.PostAsJsonAsync($"/api/ui/catalog/versions/{version}/{path}", body ?? new { }, Ct)).EnsureSuccessStatusCode();
        await Post("security-review", new { signatureException = Reason });
        (await server.Admin.PutAsJsonAsync($"/api/ui/catalog/versions/{version}/profile", new
        {
            installArguments = new[] { "/VERYSILENT", "/NORESTART" }, successExitCodes = new[] { 0 }, rebootExitCodes = new[] { 3010 }, timeoutMinutes = 30, minFreeDiskMb = 1024,
            detectionDisplayName = "Git", detectionVersion = "2.56.1.2", detectionVersionMatch = "Exact", uninstallArguments = (string[]?)null, requiresLicense = false,
        }, Ct)).EnsureSuccessStatusCode();
        await Post("ready-for-testing");
        await Post("test-result", new { passed = true, evidence = "Installed on isolated LAB-TEST-01; Git 2.56.1.2 listed in Apps." });
        await Post("approve");
        return version;
    }

    private async Task<Computer> ComputerAsync(params string[] allowed)
    {
        var (deviceId, client) = await server.EnrollDeviceAsync(Guid.NewGuid());
        var directory = Path.Combine(root, "agent-" + deviceId.ToString("N"));
        var credentials = new InMemoryDeviceCredentialStore();
        await credentials.SaveAsync(new DeviceCredential("Bearer", client.DefaultRequestHeaders.Authorization!.Parameter!), Ct);
        var api = new HttpAgentApiClient(new ManagementPipelineTests.TestClientFactory(server), Options.Create(new AgentOptions { ServerUrl = "https://localhost/" }), credentials,
            new AgentRuntimeInfo("test-agent", "Test", false, false, DateTimeOffset.UtcNow), TimeProvider.System, NullLogger<HttpAgentApiClient>.Instance);
        var apps = new Apps();
        var runner = new Runner(apps);
        var lease = new ActiveLease();
        var handler = new InstallSoftwareHandler(api, new Storage(Path.Combine(directory, "downloads")), runner, apps, new NoRestart(), new PlentyOfDisk(), lease, TimeProvider.System);
        var processor = new ManagementTaskProcessor(api, new FileExecutionJournal(new AgentPaths(directory)), new FileTrustStateStore(new AgentPaths(directory)), [handler, new RefreshHandler()],
            Options.Create(new ManagementOptions { Enabled = true, AllowedTaskTypes = ["RefreshInventory", .. allowed], TrustedSigningKeys = [Convert.ToBase64String(key.PublicKey)] }),
            new ManagementPipelineTests.FixedIdentity(deviceId), TimeProvider.System, NullLogger<ManagementTaskProcessor>.Instance, lease);
        Assert.Equal(ManagementCycleOutcome.NoTask, await processor.RunOnceAsync(Ct));
        return new Computer(deviceId, processor, runner, client);
    }

    private async Task<JsonElement> ReadinessAsync(Guid version, Guid device) =>
        await server.Admin.GetFromJsonAsync<JsonElement>($"/api/ui/catalog/versions/{version}/readiness?deviceId={device}", Ct);

    private static string Check(JsonElement readiness, string name) =>
        readiness.GetProperty("checks").EnumerateArray().Single(c => c.GetProperty("name").GetString() == name).GetProperty("status").GetString()!;

    [Fact]
    public async Task An_approved_package_is_delivered_verified_installed_once_and_audited()
    {
        await StartAsync();
        var version = await ApprovedVersionAsync();
        var pc = await ComputerAsync("InstallSoftware");

        var readiness = await ReadinessAsync(version, pc.Id);
        Assert.True(readiness.GetProperty("canDeploy").GetBoolean());
        Assert.Equal("Pass", Check(readiness, "Approval"));
        Assert.Equal("Pass", Check(readiness, "Agent"));

        using var created = await server.Admin.PostAsJsonAsync("/api/ui/deployments", new { versionId = version, deviceId = pc.Id }, Ct);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        using (var duplicate = await server.Admin.PostAsJsonAsync("/api/ui/deployments", new { versionId = version, deviceId = pc.Id }, Ct))
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        Assert.Equal(ManagementCycleOutcome.Completed, await pc.Processor.RunOnceAsync(Ct));
        var run = Assert.Single(pc.Runner.Runs);
        Assert.True(run.Existed);
        Assert.Equal(ManagementCycleOutcome.NoTask, await pc.Processor.RunOnceAsync(Ct));
        Assert.Single(pc.Runner.Runs);

        var deployments = await server.Admin.GetFromJsonAsync<JsonElement>($"/api/ui/deployments?deviceId={pc.Id}", Ct);
        var deployment = deployments[0];
        Assert.Equal(TaskStates.Succeeded, deployment.GetProperty("state").GetString());
        Assert.Equal("Installed", deployment.GetProperty("resultCode").GetString());
        Assert.Contains("verified Git 2.56.1.2", deployment.GetProperty("resultDetail").GetString());
        Assert.Equal("Git for Windows", deployment.GetProperty("package").GetString());
        var actions = await server.WithDbAsync(db => db.AuditEvents.Where(a => a.Action.StartsWith("deployment.")).Select(a => a.Action).ToListAsync(Ct));
        Assert.Equal(["deployment.created", "deployment.artifact_delivered", "deployment.completed"], actions);
    }

    [Fact]
    public async Task Revoking_approval_after_queueing_stops_delivery_and_nothing_runs()
    {
        await StartAsync();
        var version = await ApprovedVersionAsync();
        var pc = await ComputerAsync("InstallSoftware");
        (await server.Admin.PostAsJsonAsync("/api/ui/deployments", new { versionId = version, deviceId = pc.Id }, Ct)).EnsureSuccessStatusCode();
        (await server.Admin.PostAsJsonAsync($"/api/ui/catalog/versions/{version}/revoke", new { reason = "Publisher withdrew this release." }, Ct)).EnsureSuccessStatusCode();

        Assert.Equal(ManagementCycleOutcome.Completed, await pc.Processor.RunOnceAsync(Ct));
        Assert.Empty(pc.Runner.Runs);
        var deployment = (await server.Admin.GetFromJsonAsync<JsonElement>($"/api/ui/deployments?deviceId={pc.Id}", Ct))[0];
        Assert.Equal(TaskStates.Failed, deployment.GetProperty("state").GetString());
        Assert.Equal("DownloadFailed", deployment.GetProperty("resultCode").GetString());
    }

    [Fact]
    public async Task A_stored_installer_changed_after_approval_is_refused_by_the_computer()
    {
        if (OperatingSystem.IsWindows()) { Assert.Skip("Catalog storage requires Unix permissions."); return; }
        await StartAsync();
        var version = await ApprovedVersionAsync();
        var pc = await ComputerAsync("InstallSoftware");
        (await server.Admin.PostAsJsonAsync("/api/ui/deployments", new { versionId = version, deviceId = pc.Id }, Ct)).EnsureSuccessStatusCode();
        var file = Directory.GetFiles(Path.Combine(root, "catalog")).Single();
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var bytes = await File.ReadAllBytesAsync(file, Ct);
        bytes[^1] ^= 0xff;
        await File.WriteAllBytesAsync(file, bytes, Ct);

        Assert.Equal(ManagementCycleOutcome.Completed, await pc.Processor.RunOnceAsync(Ct));
        Assert.Empty(pc.Runner.Runs);
        Assert.Equal("ChecksumMismatch", (await server.Admin.GetFromJsonAsync<JsonElement>($"/api/ui/deployments?deviceId={pc.Id}", Ct))[0].GetProperty("resultCode").GetString());
    }

    [Fact]
    public async Task Readiness_explains_every_blocker_and_creation_is_refused()
    {
        await StartAsync(verified: false);
        var version = await ApprovedVersionAsync();
        var pc = await ComputerAsync();
        var readiness = await ReadinessAsync(version, pc.Id);
        Assert.False(readiness.GetProperty("canDeploy").GetBoolean());
        Assert.Equal("Fail", Check(readiness, "Server"));
        Assert.Equal("Fail", Check(readiness, "Agent"));
        using var refused = await server.Admin.PostAsJsonAsync("/api/ui/deployments", new { versionId = version, deviceId = pc.Id }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("awaiting Windows verification", (await refused.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task Another_computer_cannot_download_the_installer()
    {
        await StartAsync();
        var version = await ApprovedVersionAsync();
        var pc = await ComputerAsync("InstallSoftware");
        using var created = await server.Admin.PostAsJsonAsync("/api/ui/deployments", new { versionId = version, deviceId = pc.Id }, Ct);
        var taskId = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("taskId").GetGuid();
        var (_, intruder) = await server.EnrollDeviceAsync(Guid.NewGuid());
        using var stolen = await intruder.PostAsJsonAsync($"/api/v1/agents/management/tasks/{taskId}/artifact", new { leaseId = Guid.NewGuid() }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, stolen.StatusCode);
        using var anonymous = await server.CreateClient().PostAsJsonAsync($"/api/v1/agents/management/tasks/{taskId}/artifact", new { leaseId = Guid.NewGuid() }, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [Fact]
    public async Task Expired_lease_cannot_download_an_approved_installer()
    {
        await StartAsync();
        var version = await ApprovedVersionAsync();
        var pc = await ComputerAsync("InstallSoftware");
        using var created = await server.Admin.PostAsJsonAsync("/api/ui/deployments", new { versionId = version, deviceId = pc.Id }, Ct);
        var taskId = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("taskId").GetGuid();
        var leaseId = Guid.NewGuid();
        await server.WithDbAsync(async db =>
        {
            var task = await db.DeviceTasks.SingleAsync(t => t.Id == taskId, Ct);
            task.State = TaskStates.Running;
            task.LeaseId = leaseId;
            task.LeaseUntil = server.Clock.GetUtcNow().AddSeconds(-1);
            return await db.SaveChangesAsync(Ct);
        });
        using var response = await pc.Client.PostAsJsonAsync($"/api/v1/agents/management/tasks/{taskId}/artifact", new { leaseId }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        await server.WithDbAsync(async db =>
        {
            var task = await db.DeviceTasks.SingleAsync(t => t.Id == taskId, Ct);
            task.LeaseUntil = server.Clock.GetUtcNow().AddMinutes(1);
            task.ExpiresAt = server.Clock.GetUtcNow().AddSeconds(-1);
            return await db.SaveChangesAsync(Ct);
        });
        using var expiredTask = await pc.Client.PostAsJsonAsync($"/api/v1/agents/management/tasks/{taskId}/artifact", new { leaseId }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, expiredTask.StatusCode);
    }
}
