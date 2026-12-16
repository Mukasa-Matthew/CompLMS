using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LabMonitor.Server.Data;
using LabMonitor.Server.Management;
using LabMonitor.Server.SoftwareCatalog;
using LabMonitor.Server.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace LabMonitor.Server.Tests;

/// <summary>
/// The rollout rules as pure functions, plus the refusals that work while management is closed.
/// End-to-end delivery needs active management, which stays blocked until the recovery protocol is
/// integrated; those paths are exercised through <see cref="Rollouts.Decide"/> here.
/// </summary>
public sealed class RolloutRuleTests
{
    private static SoftwareRollout Rollout(string state = RolloutStates.Canary, int maxConcurrent = 2, int maxFailures = 2, int acknowledged = 0) => new()
    {
        Id = Guid.NewGuid(), CreatedBy = "admin", State = state, CanarySize = 2, MaxConcurrent = maxConcurrent, MaxFailures = maxFailures, AcknowledgedFailures = acknowledged, TargetCount = 6,
    };

    private static List<SoftwareRolloutTarget> Targets(params string[] states) =>
        states.Select((s, i) => new SoftwareRolloutTarget { Id = Guid.NewGuid(), Order = i, IsCanary = i < 2, State = s }).ToList();

    private const string P = RolloutTargetStates.Pending, Q = RolloutTargetStates.Queued, S = RolloutTargetStates.Succeeded, F = RolloutTargetStates.Failed, K = RolloutTargetStates.Skipped;

    [Fact]
    public void Only_the_first_group_runs_until_an_operator_continues()
    {
        var targets = Targets(P, P, P, P, P, P);
        Assert.Equal([0, 1], Rollouts.Eligible(Rollout(), targets).Select(t => t.Order));
        Assert.Null(Rollouts.Decide(Rollout(), Targets(Q, S, P, P, P, P)));
        Assert.Equal(RolloutStates.AwaitingApproval, Rollouts.Decide(Rollout(), Targets(S, S, P, P, P, P))?.State);
        Assert.Equal([2, 3, 4, 5], Rollouts.Eligible(Rollout(RolloutStates.Running), Targets(S, S, P, P, P, P)).Select(t => t.Order));
        Assert.Empty(Rollouts.Eligible(Rollout(RolloutStates.AwaitingApproval), Targets(S, S, P, P, P, P)));
    }

    [Fact]
    public void A_failure_in_the_first_group_pauses_before_anything_else_is_sent()
    {
        var decision = Rollouts.Decide(Rollout(maxFailures: 5), Targets(S, F, P, P, P, P));
        Assert.Equal(RolloutStates.Paused, decision?.State);
        Assert.Contains("first group failed", decision?.Reason);
    }

    [Fact]
    public void A_first_group_that_was_entirely_skipped_gives_no_evidence_and_pauses()
    {
        var decision = Rollouts.Decide(Rollout(), Targets(K, K, P, P, P, P));
        Assert.Equal(RolloutStates.Paused, decision?.State);
        Assert.Contains("no evidence", decision?.Reason);
    }

    [Fact]
    public void Reaching_the_failure_limit_pauses_and_continuing_counts_only_new_failures()
    {
        Assert.Equal(RolloutStates.Paused, Rollouts.Decide(Rollout(RolloutStates.Running), Targets(S, S, F, F, Q, P))?.State);
        // The operator reviewed those two failures and continued.
        Assert.Null(Rollouts.Decide(Rollout(RolloutStates.Running, acknowledged: 2), Targets(S, S, F, F, Q, P)));
        Assert.Equal(RolloutStates.Paused, Rollouts.Decide(Rollout(RolloutStates.Running, acknowledged: 2), Targets(S, S, F, F, F, F))?.State);
    }

    [Fact]
    public void At_most_the_concurrency_limit_runs_at_once()
    {
        Assert.Equal(1, Rollouts.Capacity(Rollout(RolloutStates.Running, maxConcurrent: 2), Targets(S, S, Q, P, P, P)));
        Assert.Equal(0, Rollouts.Capacity(Rollout(RolloutStates.Running, maxConcurrent: 2), Targets(S, S, Q, Q, P, P)));
    }

    [Fact]
    public void Finishes_when_nothing_is_pending_or_running()
    {
        Assert.Null(Rollouts.Decide(Rollout(RolloutStates.Running), Targets(S, S, S, Q, P, P)));
        Assert.Equal(RolloutStates.Completed, Rollouts.Decide(Rollout(RolloutStates.Running), Targets(S, S, S, K, S, F))?.State);
        Assert.Null(Rollouts.Decide(Rollout(RolloutStates.Paused), Targets(S, S, S, S, S, S)));
    }
}

public sealed class RolloutAndUninstallTests : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Reason = "Downloaded from the publisher's official release page; checksum compared with the published value.";
    private readonly string root = Directory.CreateTempSubdirectory("labmonitor-rollout-").FullName;
    private LabMonitorTestServer server = null!;
    private FakeClamd clamd = null!;

    public async ValueTask DisposeAsync()
    {
        if (server is not null) await server.DisposeAsync();
        if (clamd is not null) await clamd.DisposeAsync();
        Directory.Delete(root, recursive: true);
    }

    /// <summary>Management is never activated here: these are the paths that must hold while it is closed.</summary>
    private async Task StartAsync(params string[] verified)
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
        for (var i = 0; i < verified.Length; i++) settings[$"LabMonitor:WindowsVerifiedTaskTypes:{i}"] = verified[i];
        server = await LabMonitorTestServer.StartAsync(settings: settings);
        Assert.True(await server.WithDbAsync(db => new ManagementRoles(db, server.Clock).BootstrapAsync("admin", Ct)));
    }

    private async Task<Guid> ApprovedVersionAsync(string[]? uninstallArguments)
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
            detectionDisplayName = "Git", detectionVersion = "2.56.1.2", detectionVersionMatch = "Exact", uninstallArguments, requiresLicense = false,
        }, Ct)).EnsureSuccessStatusCode();
        await Post("ready-for-testing");
        await Post("test-result", new { passed = true, evidence = "Installed and removed on isolated LAB-TEST-01; Git 2.56.1.2 appeared in and left Apps." });
        await Post("approve");
        return version;
    }

    private async Task<JsonElement> ReadinessAsync(Guid version, Guid device, string action) =>
        await server.Admin.GetFromJsonAsync<JsonElement>($"/api/ui/catalog/versions/{version}/readiness?deviceId={device}&action={action}", Ct);

    private static (string Status, string Detail) Check(JsonElement readiness, string name)
    {
        var check = readiness.GetProperty("checks").EnumerateArray().Single(c => c.GetProperty("name").GetString() == name);
        return (check.GetProperty("status").GetString()!, check.GetProperty("detail").GetString()!);
    }

    private Task<Guid> PackageOfAsync(Guid version) =>
        server.WithDbAsync(db => db.PackageVersions.Where(v => v.Id == version).Select(v => v.PackageId).SingleAsync(Ct));

    private Task HasAppAsync(Guid device, string name) => server.WithDbAsync(db =>
    {
        db.Inventories.Add(new DeviceInventory
        {
            DeviceId = device, Section = "software", CollectedAt = server.Clock.GetUtcNow(), ReceivedAt = server.Clock.GetUtcNow(), Fingerprint = Guid.NewGuid().ToString("N"),
            Data = $$"""{"applications":[{"name":"{{name}}","version":"2.40.0"},{"name":"7-Zip 24.08","version":"24.08"}]}""", Issues = "[]",
        });
        return db.SaveChangesAsync(Ct);
    });

    private async Task<HttpStatusCode> SetSeatsAsync(Guid package, int? seats)
    {
        using var response = await server.Admin.PutAsJsonAsync($"/api/ui/catalog/packages/{package}/licences", new { seats }, Ct);
        return response.StatusCode;
    }

    [Fact]
    public async Task Free_packages_are_not_counted()
    {
        await StartAsync();
        var (device, _) = await server.EnrollDeviceAsync(Guid.NewGuid());
        var version = await ApprovedVersionAsync(null);
        var checks = (await ReadinessAsync(version, device, "Install")).GetProperty("checks").EnumerateArray().Select(c => c.GetProperty("name").GetString());
        Assert.DoesNotContain("Licences", checks);
        var licences = await server.Admin.GetFromJsonAsync<JsonElement>($"/api/ui/catalog/packages/{await PackageOfAsync(version)}/licences", Ct);
        Assert.Equal(JsonValueKind.Null, licences.GetProperty("seats").ValueKind);
        Assert.Equal(0, licences.GetProperty("used").GetInt32());
    }

    [Fact]
    public async Task Licence_counts_are_validated_and_audited()
    {
        await StartAsync();
        var package = await PackageOfAsync(await ApprovedVersionAsync(null));
        Assert.Equal(HttpStatusCode.BadRequest, await SetSeatsAsync(package, 0));
        Assert.Equal(HttpStatusCode.BadRequest, await SetSeatsAsync(package, LicenseUsage.MaxSeats + 1));
        Assert.Equal(HttpStatusCode.NotFound, await SetSeatsAsync(Guid.NewGuid(), 5));
        Assert.Equal(HttpStatusCode.NoContent, await SetSeatsAsync(package, 5));
        Assert.Equal(5, (await server.Admin.GetFromJsonAsync<JsonElement>($"/api/ui/catalog/packages/{package}", Ct)).GetProperty("licenseSeats").GetInt32());
        Assert.Equal(HttpStatusCode.NoContent, await SetSeatsAsync(package, null));
        var audit = await server.WithDbAsync(db => db.AuditEvents.Where(a => a.Action == "package.licences_changed").OrderBy(a => a.Id).Select(a => a.Detail).ToListAsync(Ct));
        Assert.Equal(["not counted → 5", "5 → not counted"], audit);
    }

    [Fact]
    public async Task Installing_beyond_the_licences_owned_is_refused_but_removal_is_not()
    {
        await StartAsync("InstallSoftware");
        var version = await ApprovedVersionAsync(["/VERYSILENT"]);
        var package = await PackageOfAsync(version);
        var (hasIt, _) = await server.EnrollDeviceAsync(Guid.NewGuid());
        var (other, _) = await server.EnrollDeviceAsync(Guid.NewGuid());
        var (third, _) = await server.EnrollDeviceAsync(Guid.NewGuid());
        await HasAppAsync(hasIt, "Git");
        await HasAppAsync(other, "Gitter");   // a different application: must not count
        Assert.Equal(HttpStatusCode.NoContent, await SetSeatsAsync(package, 2));

        var licences = await server.Admin.GetFromJsonAsync<JsonElement>($"/api/ui/catalog/packages/{package}/licences", Ct);
        Assert.Equal(1, licences.GetProperty("used").GetInt32());
        var computer = Assert.Single(licences.GetProperty("computers").EnumerateArray());
        Assert.Equal(hasIt, computer.GetProperty("deviceId").GetGuid());
        Assert.Equal("Git 2.40.0", computer.GetProperty("application").GetString());

        Assert.Equal(("Pass", "1 of 2 licences in use; this computer will use one more."), Check(await ReadinessAsync(version, other, "Install"), "Licences"));
        Assert.Equal("Pass", Check(await ReadinessAsync(version, hasIt, "Install"), "Licences").Status);

        Assert.Equal(HttpStatusCode.NoContent, await SetSeatsAsync(package, 1));
        var full = Check(await ReadinessAsync(version, other, "Install"), "Licences");
        Assert.Equal("Fail", full.Status);
        Assert.StartsWith("All licences are in use (1 of 1).", full.Detail);
        Assert.Equal(("Pass", "This computer already counts as one of the licences in use (1 of 1)."), Check(await ReadinessAsync(version, hasIt, "Install"), "Licences"));
        Assert.DoesNotContain("Licences", (await ReadinessAsync(version, hasIt, "Uninstall")).GetProperty("checks").EnumerateArray().Select(c => c.GetProperty("name").GetString()));

        using var rollout = await server.Admin.PostAsJsonAsync("/api/ui/rollouts",
            new { versionId = version, deviceIds = new[] { hasIt, other, third }, canarySize = 1, maxConcurrent = 1, maxFailures = 1, confirmCount = 3 }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, rollout.StatusCode);
        Assert.Equal("This rollout needs 2 more licence(s), but only 0 of 1 are free.", (await rollout.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("error").GetString());
        Assert.Equal(0, await server.WithDbAsync(db => db.SoftwareRollouts.CountAsync(Ct)));
    }

    [Fact]
    public async Task Removal_requires_an_approved_silent_uninstall_and_stays_off_until_verified()
    {
        await StartAsync("InstallSoftware");
        var (device, _) = await server.EnrollDeviceAsync(Guid.NewGuid());
        var withoutUninstall = await ApprovedVersionAsync(null);
        var noUninstall = await ReadinessAsync(withoutUninstall, device, "Uninstall");
        Assert.Equal(("Fail", "The approved settings do not include a silent uninstall."), Check(noUninstall, "Approval"));
        Assert.Contains("removal is awaiting Windows verification", Check(noUninstall, "Server").Detail);
        Assert.False(noUninstall.GetProperty("canDeploy").GetBoolean());

        using var refused = await server.Admin.PostAsJsonAsync("/api/ui/deployments", new { versionId = withoutUninstall, deviceId = device, action = "Uninstall" }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(0, await server.WithDbAsync(db => db.DeviceTasks.CountAsync(Ct)));
    }

    [Fact]
    public async Task A_revoked_version_can_still_be_removed_but_not_installed()
    {
        await StartAsync();
        var (device, _) = await server.EnrollDeviceAsync(Guid.NewGuid());
        var version = await ApprovedVersionAsync(["/VERYSILENT", "/NORESTART"]);
        (await server.Admin.PostAsJsonAsync($"/api/ui/catalog/versions/{version}/revoke", new { reason = "Superseded by a security fix in the next release." }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal("Pass", Check(await ReadinessAsync(version, device, "Uninstall"), "Approval").Status);
        Assert.Equal("Fail", Check(await ReadinessAsync(version, device, "Install"), "Approval").Status);
        Assert.Equal("Warn", Check(await ReadinessAsync(version, device, "Uninstall"), "Installed").Status);
    }

    [Fact]
    public async Task Unknown_actions_are_refused()
    {
        await StartAsync();
        var (device, _) = await server.EnrollDeviceAsync(Guid.NewGuid());
        var version = await ApprovedVersionAsync(null);
        using var readiness = await server.Admin.GetAsync($"/api/ui/catalog/versions/{version}/readiness?deviceId={device}&action=Shell", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, readiness.StatusCode);
        using var deploy = await server.Admin.PostAsJsonAsync("/api/ui/deployments", new { versionId = version, deviceId = device, action = "Shell" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, deploy.StatusCode);
    }

    [Fact]
    public async Task Rollouts_check_their_settings_and_are_refused_while_management_is_closed()
    {
        await StartAsync("InstallSoftware");
        var version = await ApprovedVersionAsync(null);
        var devices = new List<Guid>();
        for (var i = 0; i < 3; i++) devices.Add((await server.EnrollDeviceAsync(Guid.NewGuid())).DeviceId);

        async Task<(HttpStatusCode Status, string Error)> Create(object body)
        {
            using var response = await server.Admin.PostAsJsonAsync("/api/ui/rollouts", body, Ct);
            return (response.StatusCode, (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("error").GetString()!);
        }
        var mismatch = await Create(new { versionId = version, deviceIds = devices, canarySize = 1, maxConcurrent = 2, maxFailures = 1, confirmCount = 2 });
        Assert.Equal((HttpStatusCode.BadRequest, "Confirmation does not match: this rollout affects 3 computer(s)."), mismatch);
        Assert.Equal(HttpStatusCode.BadRequest, (await Create(new { versionId = version, deviceIds = devices, canarySize = 4, maxConcurrent = 2, maxFailures = 1, confirmCount = 3 })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Create(new { versionId = version, deviceIds = devices, canarySize = 1, maxConcurrent = 0, maxFailures = 1, confirmCount = 3 })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Create(new { versionId = version, deviceIds = devices, lab = "Lab 1", canarySize = 1, maxConcurrent = 1, maxFailures = 1, confirmCount = 3 })).Status);

        var closed = await Create(new { versionId = version, deviceIds = devices, canarySize = 1, maxConcurrent = 2, maxFailures = 1, confirmCount = 3 });
        Assert.Equal(HttpStatusCode.Conflict, closed.Status);
        Assert.Contains("Remote management is not active", closed.Error);
        Assert.Equal(0, await server.WithDbAsync(db => db.SoftwareRollouts.CountAsync(Ct)));
        Assert.Equal(0, await server.WithDbAsync(db => db.DeviceTasks.CountAsync(Ct)));
    }

    [Fact]
    public async Task Rollouts_of_unverified_task_types_are_refused()
    {
        await StartAsync();
        var version = await ApprovedVersionAsync(["/S"]);
        var (device, _) = await server.EnrollDeviceAsync(Guid.NewGuid());
        using var response = await server.Admin.PostAsJsonAsync("/api/ui/rollouts", new { versionId = version, action = "Uninstall", deviceIds = new[] { device }, canarySize = 1, maxConcurrent = 1, maxFailures = 1, confirmCount = 1 }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("removal is awaiting Windows verification", (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("error").GetString());
    }
}
