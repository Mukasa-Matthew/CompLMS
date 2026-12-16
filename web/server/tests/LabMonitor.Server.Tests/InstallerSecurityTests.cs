using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using LabMonitor.Server.Management;
using LabMonitor.Server.SoftwareCatalog;
using LabMonitor.Server.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace LabMonitor.Server.Tests;

public sealed class InstallerSecurityTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    private static ClamAvScanner Scanner(ServerOptions options, DateTimeOffset? now = null) =>
        new(Options.Create(options), new FakeTimeProvider(now ?? Now));

    [Theory]
    [InlineData("stream: OK", MalwareStatuses.Clean, null)]
    [InlineData("stream: Eicar-Test-Signature FOUND", MalwareStatuses.Infected, "Eicar-Test-Signature")]
    [InlineData("INSTREAM size limit exceeded. ERROR", MalwareStatuses.TooLarge, null)]
    [InlineData("stream: Can't allocate memory ERROR", MalwareStatuses.ScanFailed, null)]
    [InlineData("", MalwareStatuses.ScanFailed, null)]
    [InlineData("stream: OK extra", MalwareStatuses.ScanFailed, null)]
    public void Scanner_replies_map_to_explicit_states_and_unknown_replies_are_never_clean(string reply, string expected, string? signature)
    {
        var result = ClamAvScanner.Interpret(reply);
        Assert.Equal(expected, result.Status);
        Assert.Equal(signature, result.Signature);
    }

    [Fact]
    public void Version_reply_yields_engine_database_and_date()
    {
        Assert.True(ClamAvScanner.TryParseVersion("ClamAV 1.4.2/27471/Thu Dec 10 08:21:01 2026\n", out var engine, out var database, out var date));
        Assert.Equal("1.4.2", engine);
        Assert.Equal("27471", database);
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 8, 21, 1, TimeSpan.Zero), date);
        Assert.False(ClamAvScanner.TryParseVersion("hello", out _, out _, out _));
    }

    [Theory]
    [InlineData("10.0.0.5:3310")]
    [InlineData("203.0.113.9:3310")]
    [InlineData("scanner.example:3310")]
    public async Task Only_a_local_scanner_can_be_configured_so_installers_never_leave_the_server(string tcp)
    {
        var scanner = Scanner(new ServerOptions { ClamAvTcp = tcp });
        Assert.Null(scanner.Endpoint());
        Assert.Equal(ScannerHealth.NotConfigured, (await scanner.CheckHealthAsync(TestContext.Current.CancellationToken)).Status);
        Assert.NotNull(Scanner(new ServerOptions { ClamAvTcp = "127.0.0.1:3310" }).Endpoint());
    }

    [Fact]
    public async Task Unreachable_scanner_reports_unavailable_and_the_scan_is_not_clean()
    {
        var ct = TestContext.Current.CancellationToken;
        var scanner = Scanner(new ServerOptions { ClamAvSocket = "/nonexistent/clamd.sock" });
        Assert.Equal(ScannerHealth.Unavailable, (await scanner.CheckHealthAsync(ct)).Status);
        var file = Path.GetTempFileName();
        try { Assert.Equal(MalwareStatuses.ScannerUnavailable, (await scanner.ScanAsync(file, ct)).Status); }
        finally { File.Delete(file); }
    }

    // Ubuntu's default clamd.conf has EnableVersionCommand false. Without the version reply the definition
    // age cannot be checked, so nothing is scanned and the operator is told the exact setting.
    [Fact]
    public async Task Disabled_version_command_keeps_the_scanner_unavailable_and_names_the_setting()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var clamd = new FakeClamd { Version = "COMMAND UNAVAILABLE" };
        var scanner = Scanner(new ServerOptions { ClamAvSocket = clamd.Path });
        var health = await scanner.CheckHealthAsync(ct);
        Assert.Equal(ScannerHealth.Unavailable, health.Status);
        Assert.Contains("EnableVersionCommand", health.Detail);
        var file = Path.GetTempFileName();
        try { Assert.Equal(MalwareStatuses.ScannerUnavailable, (await scanner.ScanAsync(file, ct)).Status); }
        finally { File.Delete(file); }
        Assert.Equal(0, clamd.Scans);
    }

    [Fact]
    public async Task File_is_streamed_to_the_local_daemon_and_the_result_carries_database_evidence()
    {
        if (OperatingSystem.IsWindows()) { Assert.Skip("Unix sockets."); return; }
        var ct = TestContext.Current.CancellationToken;
        await using var clamd = new FakeClamd();
        var scanner = Scanner(new ServerOptions { ClamAvSocket = clamd.Path });
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(file, new byte[200_000], ct);
            var health = await scanner.CheckHealthAsync(ct);
            Assert.Equal(ScannerHealth.Ready, health.Status);
            var clean = await scanner.ScanAsync(file, ct);
            Assert.Equal(MalwareStatuses.Clean, clean.Status);
            Assert.Equal(200_000, clamd.BytesReceived);
            Assert.Equal("27471", clean.DatabaseVersion);
            Assert.Equal("1.4.2", clean.Engine);

            clamd.ScanReply = "stream: Eicar-Test-Signature FOUND";
            var infected = await scanner.ScanAsync(file, ct);
            Assert.Equal(MalwareStatuses.Infected, infected.Status);
            Assert.Equal("Eicar-Test-Signature", infected.Signature);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task Outdated_signature_database_fails_closed_without_scanning()
    {
        if (OperatingSystem.IsWindows()) { Assert.Skip("Unix sockets."); return; }
        var ct = TestContext.Current.CancellationToken;
        await using var clamd = new FakeClamd { Version = "ClamAV 1.4.2/27400/Mon Nov 30 08:00:00 2026" };
        var scanner = Scanner(new ServerOptions { ClamAvSocket = clamd.Path, ClamAvMaxSignatureAge = TimeSpan.FromDays(3) });
        Assert.Equal(ScannerHealth.Outdated, (await scanner.CheckHealthAsync(ct)).Status);
        var file = Path.GetTempFileName();
        try
        {
            var result = await scanner.ScanAsync(file, ct);
            Assert.Equal(MalwareStatuses.ScannerOutdated, result.Status);
            Assert.Equal(0, clamd.Scans);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task Infected_upload_is_rejected_stays_quarantined_and_cannot_be_rechecked()
    {
        if (OperatingSystem.IsWindows()) { Assert.Skip("Unix sockets and permissions."); return; }
        var ct = TestContext.Current.CancellationToken;
        var directory = Path.Combine(Path.GetTempPath(), "labmonitor-security-test-" + Guid.NewGuid().ToString("N"));
        await using var clamd = new FakeClamd { ScanReply = "stream: Eicar-Test-Signature FOUND" };
        try
        {
            await using var server = await LabMonitorTestServer.StartAsync(settings: new Dictionary<string, string?>
            {
                ["LabMonitor:CatalogDirectory"] = directory,
                ["LabMonitor:CatalogMaxFileBytes"] = "1024",
                ["LabMonitor:CatalogQuotaBytes"] = "4096",
                ["LabMonitor:ClamAvSocket"] = clamd.Path,
                // The fake daemon's database date is fixed; the test clock may differ.
                ["LabMonitor:ClamAvMaxSignatureAge"] = "36500.00:00:00",
            });
            Assert.True(await server.WithDbAsync(db => new ManagementRoles(db, server.Clock).BootstrapAsync("admin", ct)));
            var health = await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/catalog/security", ct);
            Assert.Equal("Ready", health.GetProperty("scanner").GetProperty("status").GetString());

            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/ui/catalog/artifacts") { Content = new ByteArrayContent([0x4d, 0x5a, 1, 2, 3, 4, 5, 6]) };
            request.Headers.Add("X-Installer-Name", "eicar.exe");
            using var upload = await server.Admin.SendAsync(request, ct);
            Assert.Equal(HttpStatusCode.OK, upload.StatusCode);
            var analyzer = server.Services.GetServices<IHostedService>().OfType<CatalogAnalysisService>().Single();
            await analyzer.ProcessOneAsync(ct);

            var artifact = await server.WithDbAsync(db => db.CatalogArtifacts.SingleAsync(ct));
            Assert.Equal(ArtifactStates.Rejected, artifact.State);
            Assert.Equal(MalwareStatuses.Infected, artifact.MalwareStatus);
            Assert.Equal(SignatureStatuses.Invalid, artifact.SignatureStatus);
            Assert.Single(Directory.GetFiles(directory));
            Assert.True(await server.WithDbAsync(db => db.AuditEvents.AnyAsync(a => a.Action == "catalog.artifact.malware_detected" && a.Detail == "Eicar-Test-Signature", ct)));

            var details = await server.Admin.GetFromJsonAsync<JsonElement>($"/api/ui/catalog/artifacts/{artifact.Id}", ct);
            Assert.Equal("Eicar-Test-Signature", details.GetProperty("malware").GetProperty("signature").GetString());
            Assert.Equal("27471", details.GetProperty("malware").GetProperty("databaseVersion").GetString());

            clamd.ScanReply = "stream: OK";
            using var recheck = await server.Admin.PostAsync($"/api/ui/catalog/artifacts/{artifact.Id}/recheck", null, ct);
            Assert.Equal(HttpStatusCode.Conflict, recheck.StatusCode);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task Recheck_requeues_a_quarantined_artifact_and_is_audited()
    {
        if (OperatingSystem.IsWindows()) { Assert.Skip("Unix permissions."); return; }
        var ct = TestContext.Current.CancellationToken;
        var directory = Path.Combine(Path.GetTempPath(), "labmonitor-security-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using var server = await LabMonitorTestServer.StartAsync(settings: new Dictionary<string, string?>
            {
                ["LabMonitor:CatalogDirectory"] = directory,
                ["LabMonitor:CatalogMaxFileBytes"] = "1024",
                ["LabMonitor:CatalogQuotaBytes"] = "4096",
            });
            Assert.True(await server.WithDbAsync(db => new ManagementRoles(db, server.Clock).BootstrapAsync("admin", ct)));
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/ui/catalog/artifacts") { Content = new ByteArrayContent([0x4d, 0x5a, 1, 2, 3, 4, 5, 6]) };
            request.Headers.Add("X-Installer-Name", "setup.exe");
            using var upload = await server.Admin.SendAsync(request, ct);
            var analyzer = server.Services.GetServices<IHostedService>().OfType<CatalogAnalysisService>().Single();
            await analyzer.ProcessOneAsync(ct);
            var artifact = await server.WithDbAsync(db => db.CatalogArtifacts.SingleAsync(ct));
            Assert.Equal(MalwareStatuses.ScannerUnavailable, artifact.MalwareStatus);

            using var recheck = await server.Admin.PostAsync($"/api/ui/catalog/artifacts/{artifact.Id}/recheck", null, ct);
            Assert.Equal(HttpStatusCode.Accepted, recheck.StatusCode);
            Assert.Equal("Queued", await server.WithDbAsync(async db => (await db.CatalogArtifacts.SingleAsync(ct)).AnalysisState));
            Assert.True(await server.WithDbAsync(db => db.AuditEvents.AnyAsync(a => a.Action == "catalog.artifact.recheck_requested", ct)));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    private static InstallerSecurity Security(ServerOptions options) =>
        new(Scanner(options), Options.Create(options), new FakeTimeProvider(Now), NullLogger<InstallerSecurity>.Instance);

    [Theory]
    [InlineData(".msi")]
    [InlineData(".msix")]
    public void Msi_and_msix_signatures_are_reported_as_unsupported_not_as_valid(string extension)
    {
        var report = Security(new ServerOptions()).VerifySignature("/nonexistent", extension);
        Assert.Equal(SignatureStatuses.Unsupported, report.Status);
    }

    [Fact]
    public void Configured_but_unusable_trust_roots_do_not_fall_back_to_the_system_store()
    {
        var empty = Directory.CreateTempSubdirectory("lm-roots-");
        try
        {
            var security = Security(new ServerOptions { CodeSigningRootsDirectory = empty.FullName });
            Assert.Equal(SignatureStatuses.VerificationUnavailable, security.VerifySignature("/nonexistent.exe", ".exe").Status);
            Assert.Equal("Unavailable", security.CodeSigningHealth().Status);
            Assert.Equal(SignatureStatuses.VerificationUnavailable,
                Security(new ServerOptions { CodeSigningRootsDirectory = "/nonexistent-roots" }).VerifySignature("/nonexistent.exe", ".exe").Status);
        }
        finally { empty.Delete(true); }
    }

    private static string? Sample(string variable) => Environment.GetEnvironmentVariable(variable) is { Length: > 0 } path ? path : null;

    [Fact]
    public void Git_installer_signature_is_cryptographically_verified_and_tampering_is_detected()
    {
        if (Sample("LABMONITOR_TEST_INSTALLER") is not { } path) { Assert.Skip("Set LABMONITOR_TEST_INSTALLER to the official Git for Windows installer."); return; }
        var report = AuthenticodeVerifier.VerifyPe(path, Now);
        // Valid when the issuing root is in this machine's store, Untrusted when it is not; never Invalid.
        Assert.Contains(report.Status, new[] { SignatureStatuses.Valid, SignatureStatuses.Untrusted });
        Assert.Equal("SHA-256", report.DigestAlgorithm);
        Assert.Contains("Johannes Schindelin", report.Publisher);
        Assert.NotNull(report.TimestampedAt);
        Assert.NotNull(report.Thumbprint);

        var tampered = Path.GetTempFileName();
        try
        {
            File.Copy(path, tampered, overwrite: true);
            using (var stream = File.Open(tampered, FileMode.Open, FileAccess.ReadWrite))
            {
                stream.Position = 5_000_000;
                var value = stream.ReadByte();
                stream.Position = 5_000_000;
                stream.WriteByte((byte)(value ^ 0xff));
            }
            Assert.Equal(SignatureStatuses.Invalid, AuthenticodeVerifier.VerifyPe(tampered, Now).Status);
        }
        finally { File.Delete(tampered); }
    }

    [Fact]
    public void Unsigned_installer_is_reported_as_unsigned()
    {
        if (Sample("LABMONITOR_TEST_SECOND_INSTALLER") is not { } path) { Assert.Skip("Set LABMONITOR_TEST_SECOND_INSTALLER to the official 7-Zip EXE installer."); return; }
        Assert.Equal(SignatureStatuses.Unsigned, AuthenticodeVerifier.VerifyPe(path, Now).Status);
    }

    [Fact]
    public void Non_pe_content_is_invalid()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(file, [0x4d, 0x5a, 1, 2, 3, 4, 5, 6]);
            Assert.Equal(SignatureStatuses.Invalid, AuthenticodeVerifier.VerifyPe(file, Now).Status);
        }
        finally { File.Delete(file); }
    }
}
