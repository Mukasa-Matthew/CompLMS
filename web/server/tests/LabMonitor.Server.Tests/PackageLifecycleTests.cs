using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LabMonitor.Server.Management;
using LabMonitor.Server.SoftwareCatalog;
using LabMonitor.Server.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace LabMonitor.Server.Tests;

public sealed class PackageLifecycleTests
{
    private const string Reason = "Downloaded from the publisher's official release page; checksum compared with the published value.";
    private const string Evidence = "Installed silently on isolated test PC LAB-TEST-01; Git 2.56.1.2 appeared in Apps and git --version matched.";

    private sealed class Fixture : IAsyncDisposable
    {
        public required LabMonitorTestServer Server { get; init; }
        public required FakeClamd Clamd { get; init; }
        public required string Directory { get; init; }
        public CancellationToken Ct => TestContext.Current.CancellationToken;

        public static async Task<Fixture> StartAsync(bool secondPerson = false)
        {
            var directory = Path.Combine(Path.GetTempPath(), "labmonitor-package-test-" + Guid.NewGuid().ToString("N"));
            var clamd = new FakeClamd();
            var server = await LabMonitorTestServer.StartAsync(settings: new Dictionary<string, string?>
            {
                ["LabMonitor:CatalogDirectory"] = directory,
                ["LabMonitor:CatalogMaxFileBytes"] = "65536",
                ["LabMonitor:CatalogQuotaBytes"] = "1048576",
                ["LabMonitor:ClamAvSocket"] = clamd.Path,
                ["LabMonitor:ClamAvMaxSignatureAge"] = "36500.00:00:00",
                ["LabMonitor:PackageApprovalRequiresSecondPerson"] = secondPerson ? "true" : "false",
            });
            Assert.True(await server.WithDbAsync(db => new ManagementRoles(db, server.Clock).BootstrapAsync("admin", TestContext.Current.CancellationToken)));
            return new Fixture { Server = server, Clamd = clamd, Directory = directory };
        }

        public async Task<Guid> UploadAsync(byte fill = 1)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/ui/catalog/artifacts") { Content = new ByteArrayContent(TestPe.Unsigned(fill: fill)) };
            request.Headers.Add("X-Installer-Name", "Git-2.56.1.2-64-bit.exe");
            using var response = await Server.Admin.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var id = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
            await AnalyzeAsync();
            return id;
        }

        public Task AnalyzeAsync() => Server.Services.GetServices<IHostedService>().OfType<CatalogAnalysisService>().Single().ProcessOneAsync(Ct);

        public async Task<HttpResponseMessage> PostAsync(string path, object? body = null) =>
            await Server.Admin.PostAsJsonAsync("/api/ui/" + path, body ?? new { }, Ct);

        public async Task<(Guid Package, Guid Version)> DraftAsync(Guid artifact)
        {
            using var created = await PostAsync("catalog/packages", new { name = "Git for Windows " + artifact.ToString("N")[..6], publisher = "The Git Development Community" });
            Assert.Equal(HttpStatusCode.OK, created.StatusCode);
            var package = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
            using var version = await PostAsync($"catalog/packages/{package}/versions", new { artifactId = artifact, version = "2.56.1.2" });
            Assert.Equal(HttpStatusCode.OK, version.StatusCode);
            return (package, (await version.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid());
        }

        public static object Profile(string version = "2.56.1.2", int timeout = 30) => new
        {
            installArguments = new[] { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/SP-" },
            successExitCodes = new[] { 0 }, rebootExitCodes = Array.Empty<int>(), timeoutMinutes = timeout, minFreeDiskMb = 1024,
            detectionDisplayName = "Git", detectionVersion = version, detectionVersionMatch = "Exact",
            uninstallArguments = new[] { "/VERYSILENT", "/NORESTART" }, requiresLicense = false, licenseNote = (string?)null,
        };

        public async Task<HttpResponseMessage> PutProfileAsync(Guid version, object profile) =>
            await Server.Admin.PutAsJsonAsync($"/api/ui/catalog/versions/{version}/profile", profile, Ct);

        public Task<PackageVersion> VersionAsync(Guid id) => Server.WithDbAsync(db => db.PackageVersions.AsNoTracking().SingleAsync(v => v.Id == id, Ct));

        public async Task<Guid> ApprovedAsync(Guid artifact)
        {
            var (_, version) = await DraftAsync(artifact);
            (await PostAsync($"catalog/versions/{version}/security-review", new { signatureException = Reason })).EnsureSuccessStatusCode();
            (await PutProfileAsync(version, Profile())).EnsureSuccessStatusCode();
            (await PostAsync($"catalog/versions/{version}/ready-for-testing")).EnsureSuccessStatusCode();
            (await PostAsync($"catalog/versions/{version}/test-result", new { passed = true, evidence = Evidence })).EnsureSuccessStatusCode();
            (await PostAsync($"catalog/versions/{version}/approve")).EnsureSuccessStatusCode();
            return version;
        }

        public async ValueTask DisposeAsync()
        {
            await Server.DisposeAsync();
            await Clamd.DisposeAsync();
            if (System.IO.Directory.Exists(Directory)) System.IO.Directory.Delete(Directory, recursive: true);
        }
    }

    [Fact]
    public async Task A_version_moves_through_every_gate_to_approval_and_each_step_is_audited()
    {
        if (OperatingSystem.IsWindows()) { Assert.Skip("Unix sockets and permissions."); return; }
        await using var f = await Fixture.StartAsync();
        var artifact = await f.UploadAsync();
        var stored = await f.Server.WithDbAsync(db => db.CatalogArtifacts.SingleAsync(a => a.Id == artifact, f.Ct));
        Assert.Equal(SignatureStatuses.Unsigned, stored.SignatureStatus);
        Assert.Equal(MalwareStatuses.Clean, stored.MalwareStatus);
        var (_, version) = await f.DraftAsync(artifact);

        using (var early = await f.PostAsync($"catalog/versions/{version}/approve")) Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        // Unsigned installers are never accepted silently: a written justification is required.
        using (var silent = await f.PostAsync($"catalog/versions/{version}/security-review")) Assert.Equal(HttpStatusCode.Conflict, silent.StatusCode);
        using (var reviewed = await f.PostAsync($"catalog/versions/{version}/security-review", new { signatureException = Reason })) Assert.Equal(HttpStatusCode.NoContent, reviewed.StatusCode);
        Assert.Equal(Reason, (await f.VersionAsync(version)).SignatureExceptionReason);

        using (var noDetection = await f.PostAsync($"catalog/versions/{version}/ready-for-testing")) Assert.Equal(HttpStatusCode.Conflict, noDetection.StatusCode);
        using (var badProfile = await f.PutProfileAsync(version, Fixture.Profile(timeout: 0))) Assert.Equal(HttpStatusCode.BadRequest, badProfile.StatusCode);
        using (var profile = await f.PutProfileAsync(version, Fixture.Profile())) Assert.Equal(HttpStatusCode.NoContent, profile.StatusCode);
        using (var ready = await f.PostAsync($"catalog/versions/{version}/ready-for-testing")) Assert.Equal(HttpStatusCode.NoContent, ready.StatusCode);

        using (var vague = await f.PostAsync($"catalog/versions/{version}/test-result", new { passed = true, evidence = "ok" })) Assert.Equal(HttpStatusCode.BadRequest, vague.StatusCode);
        using (var failed = await f.PostAsync($"catalog/versions/{version}/test-result", new { passed = false, evidence = "Installer showed a dialog and timed out on LAB-TEST-01." }))
            Assert.Equal(HttpStatusCode.NoContent, failed.StatusCode);
        Assert.Equal(VersionStates.ReadyForTesting, (await f.VersionAsync(version)).State);
        using (var passed = await f.PostAsync($"catalog/versions/{version}/test-result", new { passed = true, evidence = Evidence })) Assert.Equal(HttpStatusCode.NoContent, passed.StatusCode);
        using (var approved = await f.PostAsync($"catalog/versions/{version}/approve")) Assert.Equal(HttpStatusCode.NoContent, approved.StatusCode);

        var final = await f.VersionAsync(version);
        Assert.Equal(VersionStates.Approved, final.State);
        Assert.Equal(stored.Sha256, final.ApprovedSha256);
        Assert.Equal(final.ExecutionHash, final.ApprovedExecutionHash);
        Assert.Null(PackageLifecycle.DeploymentGate(final, stored));
        // The approved file is read-only on disk.
        Assert.Equal(UnixFileMode.UserRead, File.GetUnixFileMode(Path.Combine(f.Directory, artifact.ToString("N") + ".quarantine")));

        var actions = await f.Server.WithDbAsync(db => db.AuditEvents.Where(a => a.Target == version.ToString()).Select(a => a.Action).ToListAsync(f.Ct));
        Assert.Equal(["package.version.created", "package.version.security_reviewed", "package.version.profile_updated", "package.version.ready_for_testing",
            "package.version.test_failed", "package.version.test_passed", "package.version.approved"], actions);

        var details = await f.Server.Admin.GetFromJsonAsync<JsonElement>($"/api/ui/catalog/packages/{final.PackageId}", f.Ct);
        var shown = details.GetProperty("versions")[0];
        Assert.Equal("Approved", shown.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, shown.GetProperty("deploymentBlocker").ValueKind);
        // Seven version events plus the package's own creation.
        Assert.Equal(8, details.GetProperty("history").GetArrayLength());
    }

    [Fact]
    public async Task Changing_execution_settings_after_approval_withdraws_it()
    {
        if (OperatingSystem.IsWindows()) { Assert.Skip("Unix sockets and permissions."); return; }
        await using var f = await Fixture.StartAsync();
        var version = await f.ApprovedAsync(await f.UploadAsync());
        using (var same = await f.PutProfileAsync(version, Fixture.Profile())) Assert.Equal(HttpStatusCode.NoContent, same.StatusCode);
        Assert.Equal(VersionStates.Approved, (await f.VersionAsync(version)).State);

        using (var changed = await f.PutProfileAsync(version, Fixture.Profile(timeout: 45))) Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        var after = await f.VersionAsync(version);
        Assert.Equal(VersionStates.SecurityReviewed, after.State);
        Assert.Null(after.ApprovedAt);
        Assert.Null(after.TestedExecutionHash);
        Assert.True(await f.Server.WithDbAsync(db => db.AuditEvents.AnyAsync(a => a.Action == "package.version.invalidated" && a.Target == version.ToString(), f.Ct)));
    }

    [Fact]
    public async Task A_later_malware_match_withdraws_approval_and_rejects_the_installer()
    {
        if (OperatingSystem.IsWindows()) { Assert.Skip("Unix sockets and permissions."); return; }
        await using var f = await Fixture.StartAsync();
        var artifact = await f.UploadAsync();
        var version = await f.ApprovedAsync(artifact);

        f.Clamd.ScanReply = "stream: Win.Trojan.Example FOUND";
        using (var recheck = await f.PostAsync($"catalog/artifacts/{artifact}/recheck")) Assert.Equal(HttpStatusCode.Accepted, recheck.StatusCode);
        await f.AnalyzeAsync();

        var after = await f.VersionAsync(version);
        Assert.Equal(VersionStates.Draft, after.State);
        Assert.Null(after.ApprovedSha256);
        Assert.Equal(ArtifactStates.Rejected, await f.Server.WithDbAsync(async db => (await db.CatalogArtifacts.SingleAsync(a => a.Id == artifact, f.Ct)).State));
        using var review = await f.PostAsync($"catalog/versions/{version}/security-review", new { signatureException = Reason });
        Assert.Equal(HttpStatusCode.Conflict, review.StatusCode);
    }

    [Fact]
    public async Task Without_a_clean_scan_or_with_an_invalid_signature_review_is_refused()
    {
        if (OperatingSystem.IsWindows()) { Assert.Skip("Unix sockets and permissions."); return; }
        await using var f = await Fixture.StartAsync();
        f.Clamd.ScanReply = "stream: Can't allocate memory ERROR";
        var outdated = await f.UploadAsync(fill: 2);
        Assert.Equal(MalwareStatuses.ScanFailed, await f.Server.WithDbAsync(async db => (await db.CatalogArtifacts.SingleAsync(a => a.Id == outdated, f.Ct)).MalwareStatus));
        var (_, version) = await f.DraftAsync(outdated);
        using var refused = await f.PostAsync($"catalog/versions/{version}/security-review", new { signatureException = Reason });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("clean scan", (await refused.Content.ReadFromJsonAsync<JsonElement>(f.Ct)).GetProperty("error").GetString());

        // A broken signature cannot be excused, whatever the reason given.
        await f.Server.WithDbAsync(async db =>
        {
            var a = await db.CatalogArtifacts.SingleAsync(x => x.Id == outdated, f.Ct);
            a.MalwareStatus = MalwareStatuses.Clean;
            a.SignatureStatus = SignatureStatuses.Invalid;
            await db.SaveChangesAsync(f.Ct);
            return a.Id;
        });
        using var broken = await f.PostAsync($"catalog/versions/{version}/security-review", new { signatureException = Reason });
        Assert.Equal(HttpStatusCode.Conflict, broken.StatusCode);
        Assert.Equal(VersionStates.Draft, (await f.VersionAsync(version)).State);
    }

    [Fact]
    public async Task Software_managers_prepare_packages_but_only_administrators_approve()
    {
        if (OperatingSystem.IsWindows()) { Assert.Skip("Unix sockets and permissions."); return; }
        await using var f = await Fixture.StartAsync();
        var artifact = await f.UploadAsync();
        await f.Server.WithDbAsync(async db =>
        {
            var grant = await db.ManagementRoleGrants.SingleAsync(f.Ct);
            db.ManagementRoleGrants.Remove(grant);
            db.ManagementRoleGrants.Add(new ManagementRoleGrant { UserId = grant.UserId, Role = "SoftwareManager" });
            return await db.SaveChangesAsync(f.Ct);
        });
        var (_, version) = await f.DraftAsync(artifact);
        (await f.PostAsync($"catalog/versions/{version}/security-review", new { signatureException = Reason })).EnsureSuccessStatusCode();
        (await f.PutProfileAsync(version, Fixture.Profile())).EnsureSuccessStatusCode();
        (await f.PostAsync($"catalog/versions/{version}/ready-for-testing")).EnsureSuccessStatusCode();
        (await f.PostAsync($"catalog/versions/{version}/test-result", new { passed = true, evidence = Evidence })).EnsureSuccessStatusCode();
        using var approve = await f.PostAsync($"catalog/versions/{version}/approve");
        Assert.Equal(HttpStatusCode.Forbidden, approve.StatusCode);

        await f.Server.WithDbAsync(async db =>
        {
            var grant = await db.ManagementRoleGrants.SingleAsync(f.Ct);
            db.ManagementRoleGrants.Remove(grant);
            db.ManagementRoleGrants.Add(new ManagementRoleGrant { UserId = grant.UserId, Role = "ManagementOperator" });
            return await db.SaveChangesAsync(f.Ct);
        });
        using var create = await f.PostAsync("catalog/packages", new { name = "7-Zip" });
        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
    }

    [Fact]
    public async Task Second_person_rule_and_changed_stored_file_block_approval()
    {
        if (OperatingSystem.IsWindows()) { Assert.Skip("Unix sockets and permissions."); return; }
        await using var f = await Fixture.StartAsync(secondPerson: true);
        var artifact = await f.UploadAsync();
        var (_, version) = await f.DraftAsync(artifact);
        (await f.PostAsync($"catalog/versions/{version}/security-review", new { signatureException = Reason })).EnsureSuccessStatusCode();
        (await f.PutProfileAsync(version, Fixture.Profile())).EnsureSuccessStatusCode();
        (await f.PostAsync($"catalog/versions/{version}/ready-for-testing")).EnsureSuccessStatusCode();
        (await f.PostAsync($"catalog/versions/{version}/test-result", new { passed = true, evidence = Evidence })).EnsureSuccessStatusCode();
        using (var self = await f.PostAsync($"catalog/versions/{version}/approve")) Assert.Equal(HttpStatusCode.Conflict, self.StatusCode);

        var path = Path.Combine(f.Directory, artifact.ToString("N") + ".quarantine");
        var bytes = await File.ReadAllBytesAsync(path, f.Ct);
        bytes[^1] ^= 0xff;
        await File.WriteAllBytesAsync(path, bytes, f.Ct);
        await using var scope = f.Server.Services.CreateAsyncScope();
        var lifecycle = scope.ServiceProvider.GetRequiredService<PackageLifecycle>();
        var result = await lifecycle.ApproveAsync(version, "second-admin", f.Ct);
        Assert.Contains("checksum", result.Error);
        Assert.Equal(VersionStates.Tested, (await f.VersionAsync(version)).State);
    }

    [Theory]
    [InlineData("*", false)]
    [InlineData("G*", false)]
    [InlineData("Gi*t", false)]
    [InlineData("Git*", true)]
    [InlineData("Git", true)]
    public void Detection_names_must_be_specific(string name, bool valid)
    {
        var profile = new InstallProfile([], [0], [], 30, 0, name, "1.0", "Exact", null, false, null);
        Assert.Equal(valid, PackageLifecycle.ValidateProfile(profile) is null);
    }

    [Fact]
    public void Exit_codes_cannot_mean_both_success_and_restart()
    {
        var profile = new InstallProfile([], [0, 3010], [3010], 30, 0, "App", "1.0", "Exact", null, false, null);
        Assert.NotNull(PackageLifecycle.ValidateProfile(profile));
    }
}
