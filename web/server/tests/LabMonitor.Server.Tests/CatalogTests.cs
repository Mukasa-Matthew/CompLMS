using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using LabMonitor.Server.Management;
using LabMonitor.Server.SoftwareCatalog;
using LabMonitor.Server.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace LabMonitor.Server.Tests;

public sealed class CatalogTests
{
    [Fact]
    public async Task Official_git_sample_can_be_uploaded_and_inspected_when_supplied()
    {
        if (OperatingSystem.IsWindows()) { Assert.Skip("Catalog storage currently requires Unix permissions."); return; }
        var sample = Environment.GetEnvironmentVariable("LABMONITOR_TEST_INSTALLER");
        if (string.IsNullOrWhiteSpace(sample)) { Assert.Skip("Set LABMONITOR_TEST_INSTALLER to the official Git installer."); return; }
        var ct = TestContext.Current.CancellationToken;
        var directory = Path.Combine(Path.GetTempPath(), "labmonitor-git-catalog-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using var server = await LabMonitorTestServer.StartAsync(settings: new Dictionary<string, string?>
            {
                ["LabMonitor:CatalogDirectory"] = directory,
                ["LabMonitor:CatalogMaxFileBytes"] = "100000000",
                ["LabMonitor:CatalogQuotaBytes"] = "200000000"
            });
            Assert.True(await server.WithDbAsync(db => new ManagementRoles(db, server.Clock).BootstrapAsync("admin", ct)));
            await using var source = File.OpenRead(sample);
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/ui/catalog/artifacts") { Content = new StreamContent(source) };
            request.Headers.Add("X-Installer-Name", Path.GetFileName(sample));
            using var result = await server.Admin.SendAsync(request, ct);
            Assert.Equal(HttpStatusCode.OK, result.StatusCode);
            var analyzer = server.Services.GetServices<IHostedService>().OfType<CatalogAnalysisService>().Single();
            await analyzer.ProcessOneAsync(ct);
            var artifact = await server.WithDbAsync(db => db.CatalogArtifacts.SingleAsync(ct));
            Assert.Equal("x64", artifact.Architecture);
            Assert.Equal("PE COFF machine", artifact.ArchitectureSource);
            Assert.Equal("Quarantined", artifact.State);
            Assert.Equal("NeedsReview", artifact.AnalysisState);
            Assert.Equal("ScannerUnavailable", artifact.MalwareStatus);
            Assert.Contains(artifact.SignatureStatus, new[] { "Valid", "Untrusted" });
            Assert.Contains("Johannes Schindelin", artifact.SignatureDetails);
            Assert.Equal("ExtractedUnverified", artifact.MetadataStatus);
            using var metadata = JsonDocument.Parse(artifact.ExtractedMetadata!);
            Assert.Equal("Git", metadata.RootElement.GetProperty("ProductName").GetProperty("value").GetString());
            Assert.Equal("2.56.1.2", metadata.RootElement.GetProperty("ProductVersion").GetProperty("value").GetString());
            Assert.Equal("Inno Setup", artifact.InstallerTechnology);
            Assert.Equal("image/png", artifact.IconContentType);
            Assert.NotNull(artifact.Suggestions);
            Assert.True(await server.WithDbAsync(db => db.AuditEvents.AnyAsync(a => a.Action == "catalog.artifact.analyzed", ct)));

            var details = await server.Admin.GetFromJsonAsync<JsonElement>($"/api/ui/catalog/artifacts/{artifact.Id}", ct);
            Assert.Equal("PE version resource (sandboxed 7-Zip)", details.GetProperty("extracted").GetProperty("ProductName").GetProperty("source").GetString());
            Assert.Contains(details.GetProperty("suggestions").EnumerateArray(), s => s.GetProperty("kind").GetString() == "SilentInstall");
            Assert.StartsWith("Not tested", details.GetProperty("verified").GetProperty("installation").GetString());
            Assert.True(details.GetProperty("hasIcon").GetBoolean());
            using var icon = await server.Admin.GetAsync($"/api/ui/catalog/artifacts/{artifact.Id}/icon", ct);
            Assert.Equal(HttpStatusCode.OK, icon.StatusCode);
            Assert.Equal("image/png", icon.Content.Headers.ContentType?.MediaType);
            Assert.Equal("nosniff", icon.Headers.GetValues("X-Content-Type-Options").Single());
            var listing = await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/catalog/artifacts", ct);
            Assert.False(listing.GetProperty("items")[0].TryGetProperty("icon", out _));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task Upload_requires_permission_valid_content_and_stays_quarantined()
    {
        if (OperatingSystem.IsWindows()) { Assert.Skip("Catalog storage currently requires Unix permissions."); return; }
        var ct = TestContext.Current.CancellationToken;
        var directory = Path.Combine(Path.GetTempPath(), "labmonitor-catalog-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using var server = await LabMonitorTestServer.StartAsync(settings: new Dictionary<string, string?>
            {
                ["LabMonitor:CatalogDirectory"] = directory,
                ["LabMonitor:CatalogMaxFileBytes"] = "1024",
                ["LabMonitor:CatalogQuotaBytes"] = "2048"
            });
            var bytes = new byte[] { 0x4d, 0x5a, 1, 2, 3, 4, 5, 6 };
            async Task<HttpResponseMessage> Send(string name, byte[] data)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/api/ui/catalog/artifacts") { Content = new ByteArrayContent(data) };
                request.Headers.Add("X-Installer-Name", name);
                return await server.Admin.SendAsync(request, ct);
            }
            using var denied = await Send("setup.exe", bytes);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            Assert.True(await server.WithDbAsync(db => new ManagementRoles(db, server.Clock).BootstrapAsync("admin", ct)));
            using var traversal = await Send("../setup.exe", bytes);
            Assert.Equal(HttpStatusCode.BadRequest, traversal.StatusCode);
            using var wrongContent = await Send("setup.msi", bytes);
            Assert.Equal(HttpStatusCode.BadRequest, wrongContent.StatusCode);
            using var oversized = await Send("setup.exe", new byte[1025]);
            Assert.Equal(HttpStatusCode.BadRequest, oversized.StatusCode);
            using var uploaded = await Send("setup.exe", bytes);
            Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
            var result = await uploaded.Content.ReadFromJsonAsync<JsonElement>(ct);
            Assert.Equal("Quarantined", result.GetProperty("state").GetString());
            Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), result.GetProperty("sha256").GetString());
            Assert.Single(Directory.GetFiles(directory));
            var listing = await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/catalog/artifacts", ct);
            Assert.Equal(1, listing.GetProperty("total").GetInt32());
            Assert.True(await server.WithDbAsync(db => db.AuditEvents.AnyAsync(a => a.Action == "catalog.artifact.uploaded", ct)));
            var analyzer = server.Services.GetServices<IHostedService>().OfType<CatalogAnalysisService>().Single();
            await analyzer.ProcessOneAsync(ct);
            var stored = await server.WithDbAsync(db => db.CatalogArtifacts.SingleAsync(ct));
            Assert.Equal("NeedsReview", stored.AnalysisState);
            Assert.Null(stored.Architecture);
            Assert.Equal("ScannerUnavailable", stored.MalwareStatus);
            // "MZ" followed by junk is not a PE image, so it cannot carry a valid signature.
            Assert.Equal("Invalid", stored.SignatureStatus);

            await File.WriteAllBytesAsync(Directory.GetFiles(directory).Single(), new byte[] { 0x4d, 0x5a, 8, 7, 6, 5, 4, 3 }, ct);
            await server.WithDbAsync(async db => { var artifact = await db.CatalogArtifacts.SingleAsync(ct); artifact.AnalysisState = "Queued"; return await db.SaveChangesAsync(ct); });
            await analyzer.ProcessOneAsync(ct);
            Assert.Equal("AnalysisFailed", await server.WithDbAsync(async db => (await db.CatalogArtifacts.SingleAsync(ct)).AnalysisState));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task Uploading_the_same_installer_again_points_to_the_existing_record_without_storing_a_copy()
    {
        if (OperatingSystem.IsWindows()) { Assert.Skip("Catalog storage currently requires Unix permissions."); return; }
        var ct = TestContext.Current.CancellationToken;
        var directory = Path.Combine(Path.GetTempPath(), "labmonitor-catalog-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using var server = await LabMonitorTestServer.StartAsync(settings: new Dictionary<string, string?>
            {
                ["LabMonitor:CatalogDirectory"] = directory,
                ["LabMonitor:CatalogMaxFileBytes"] = "1024",
                ["LabMonitor:CatalogQuotaBytes"] = "4096"
            });
            Assert.True(await server.WithDbAsync(db => new ManagementRoles(db, server.Clock).BootstrapAsync("admin", ct)));
            async Task<HttpResponseMessage> Send(string name, byte[] data)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/api/ui/catalog/artifacts") { Content = new ByteArrayContent(data) };
                request.Headers.Add("X-Installer-Name", name);
                return await server.Admin.SendAsync(request, ct);
            }
            var bytes = new byte[] { 0x4d, 0x5a, 1, 2, 3, 4, 5, 6 };
            using var first = await Send("setup.exe", bytes);
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            var firstId = (await first.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetGuid();

            // Same content under another name is still the same installer.
            using var again = await Send("setup-copy.exe", bytes);
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
            var conflict = await again.Content.ReadFromJsonAsync<JsonElement>(ct);
            Assert.Equal(firstId, conflict.GetProperty("existingId").GetGuid());
            Assert.Single(Directory.GetFiles(directory));
            Assert.Equal(1, await server.WithDbAsync(db => db.CatalogArtifacts.CountAsync(ct)));
            Assert.Equal(1, await server.WithDbAsync(db => db.AuditEvents.CountAsync(a => a.Action == "catalog.artifact.uploaded", ct)));

            using var different = await Send("setup.exe", [0x4d, 0x5a, 9, 9, 9, 9, 9, 9]);
            Assert.Equal(HttpStatusCode.OK, different.StatusCode);
            Assert.Equal(2, Directory.GetFiles(directory).Length);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }
}
