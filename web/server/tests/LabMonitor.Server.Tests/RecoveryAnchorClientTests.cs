using System.Net;
using System.Net.Sockets;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using LabMonitor.Server.Management;
using LabMonitor.Server.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LabMonitor.Server.Tests;

public sealed class RecoveryAnchorClientTests
{
    private static readonly string EmptyKeyHash = Convert.ToHexString(SHA256.HashData([]));
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(handler(request));
    }

    [Fact]
    public async Task Reads_matching_identity_and_sends_bearer_token()
    {
        var installation = Guid.NewGuid();
        var options = new ServerOptions { RecoveryAnchorUrl = "https://anchor.example/", RecoveryAnchorToken = new string('A', 43), RecoveryInstallationId = installation };
        var http = new HttpClient(new Handler(request =>
        {
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            Assert.Equal(options.RecoveryAnchorToken, request.Headers.Authorization.Parameter);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($$"""{"installation":"{{installation}}","epoch":2,"sequence":3,"generation":"{{Guid.Empty}}","revoked":[],"keyHash":"{{EmptyKeyHash}}"}""") };
        }));
        var result = await new RecoveryAnchorClient(options, http).ReadAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Available", result.Status);
        Assert.Equal(2, result.Value!.Epoch);
    }

    [Theory]
    [InlineData("{\"installation\":\"not-a-guid\",\"epoch\":2,\"sequence\":3,\"generation\":\"00000000-0000-0000-0000-000000000000\"}")]
    [InlineData("{\"epoch\":1,\"epoch\":2,\"sequence\":3,\"generation\":\"00000000-0000-0000-0000-000000000000\"}")]
    public async Task Malformed_response_never_produces_an_anchor(string body)
    {
        var options = new ServerOptions { RecoveryAnchorUrl = "https://anchor.example/", RecoveryAnchorToken = new string('A', 43), RecoveryInstallationId = Guid.NewGuid() };
        var http = new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8) }));
        Assert.Null((await new RecoveryAnchorClient(options, http).ReadAsync(TestContext.Current.CancellationToken)).Value);
    }

    [Fact]
    public async Task Rejects_plaintext_remote_configuration_and_counter_regression()
    {
        var id = Guid.NewGuid();
        var options = new ServerOptions { RecoveryAnchorUrl = "http://anchor.example/", RecoveryAnchorToken = new string('A', 43), RecoveryInstallationId = id };
        var client = new RecoveryAnchorClient(options);
        Assert.Equal("NotConfigured", (await client.ReadAsync(TestContext.Current.CancellationToken)).Status);
        var current = new RecoveryAnchorClient.State(id, 2, 2, Guid.NewGuid(), [], EmptyKeyHash);
        Assert.Equal("InvalidRequest", (await client.CompareAndSetAsync(current, current with { Epoch = 1 }, TestContext.Current.CancellationToken)).Status);
    }

    [Fact]
    public async Task Unreachable_anchor_and_wrong_installation_fail_closed()
    {
        var options = new ServerOptions { RecoveryAnchorUrl = "https://anchor.example/", RecoveryAnchorToken = new string('A', 43), RecoveryInstallationId = Guid.NewGuid() };
        var offline = new HttpClient(new Handler(_ => throw new HttpRequestException("offline")));
        var result = await new RecoveryAnchorClient(options, offline).ReadAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Unavailable", result.Status);
        Assert.Null(result.Value);
        var wrong = new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($$"""{"installation":"{{Guid.NewGuid()}}","epoch":1,"sequence":1,"generation":"{{Guid.NewGuid()}}","revoked":[],"keyHash":"{{EmptyKeyHash}}"}""")
        }));
        result = await new RecoveryAnchorClient(options, wrong).ReadAsync(TestContext.Current.CancellationToken);
        Assert.Equal("InvalidResponse", result.Status);
        Assert.Null(result.Value);
    }

    [Fact]
    public async Task Client_can_compare_and_set_against_a_separate_local_anchor_process()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "recovery-anchor", "anchor.py"))) root = root.Parent;
        Assert.NotNull(root);
        var script = Path.Combine(root.FullName, "recovery-anchor", "anchor.py");
        var directory = Path.Combine(Path.GetTempPath(), "labmonitor-anchor-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "state.sqlite");
        var installation = Guid.NewGuid();
        var token = new string('A', 43);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        Process? service = null;
        try
        {
            var init = new ProcessStartInfo("python3") { UseShellExecute = false };
            foreach (var argument in new[] { script, "init", path, installation.ToString() }) init.ArgumentList.Add(argument);
            using (var process = Process.Start(init)!)
            {
                await process.WaitForExitAsync(TestContext.Current.CancellationToken);
                Assert.Equal(0, process.ExitCode);
            }
            var start = new ProcessStartInfo("python3") { UseShellExecute = false };
            foreach (var argument in new[] { script, "serve", path, "--port", port.ToString() }) start.ArgumentList.Add(argument);
            start.Environment["LABMONITOR_ANCHOR_TOKEN"] = token;
            service = Process.Start(start)!;
            var client = new RecoveryAnchorClient(new ServerOptions { RecoveryAnchorUrl = $"http://127.0.0.1:{port}/", RecoveryAnchorToken = token, RecoveryInstallationId = installation });
            RecoveryAnchorClient.ReadResult? read = null;
            for (var attempt = 0; attempt < 30; attempt++)
            {
                read = await client.ReadAsync(TestContext.Current.CancellationToken);
                if (read.Value is not null) break;
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }
            Assert.NotNull(read?.Value);
            var desired = read.Value with { Epoch = 1, Sequence = 1, Generation = Guid.NewGuid() };
            var updated = (await client.CompareAndSetAsync(read.Value, desired, TestContext.Current.CancellationToken)).Value;
            Assert.NotNull(updated);
            Assert.Equal(desired.Epoch, updated.Epoch);
            Assert.Equal(desired.Generation, updated.Generation);
            Assert.Equal(desired.Epoch, (await client.ReadAsync(TestContext.Current.CancellationToken)).Value!.Epoch);
            Assert.Equal("Conflict", (await client.CompareAndSetAsync(read.Value, desired with { Epoch = 2 }, TestContext.Current.CancellationToken)).Status);
            var revokedKeyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(new string('A', 64) + ":Revoked:AQ==\n")));
            var revoked = desired with { Sequence = 2, Revoked = [new string('A', 64)], KeyHash = revokedKeyHash };
            Assert.NotNull((await client.CompareAndSetAsync(desired, revoked, TestContext.Current.CancellationToken)).Value);
            Assert.Equal([new string('A', 64)], (await client.ReadAsync(TestContext.Current.CancellationToken)).Value!.Revoked);
            Assert.Equal("InvalidRequest", (await client.CompareAndSetAsync(revoked, revoked with { Sequence = 3, Revoked = [] }, TestContext.Current.CancellationToken)).Status);
            desired = revoked;

            // Exercise the actual dashboard status against PostgreSQL and a separate anchor process.
            var ct = TestContext.Current.CancellationToken;
            await using var server = await LabMonitorTestServer.StartAsync(settings: new Dictionary<string, string?>
            {
                ["LabMonitor:RecoveryAnchorUrl"] = $"http://127.0.0.1:{port}/",
                ["LabMonitor:RecoveryAnchorToken"] = token,
                ["LabMonitor:RecoveryInstallationId"] = installation.ToString(),
                ["LabMonitor:ManagementKeyDirectory"] = Path.Combine(directory, "keys"),
            });
            Assert.True(await server.WithDbAsync(db => new ManagementRoles(db, server.Clock).BootstrapAsync("admin", ct)));
            await server.WithDbAsync(async db =>
            {
                var state = await ManagementRecovery.GetOrCreateStateAsync(db, ct);
                state.Epoch = desired.Epoch;
                state.TrustSequence = desired.Sequence;
                state.Generation = desired.Generation;
                // Legacy reports are not proof and must not exhaust a verified anchor's sequence.
                state.HighestReportedTrustSequence = long.MaxValue;
                db.ManagementSigningKeys.Add(new ManagementSigningKey { KeyId = new string('A', 64), PublicKey = [1], State = SigningKeyStates.Revoked,
                    CreatedBy = "test", CreatedAt = server.Clock.GetUtcNow() });
                return await db.SaveChangesAsync(ct);
            });
            var status = await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/management/status", ct);
            Assert.Equal("Available", status.GetProperty("anchorStatus").GetString());
            Assert.False(status.GetProperty("executionEnabled").GetBoolean());
            await server.WithDbAsync(async db =>
            {
                var key = await db.ManagementSigningKeys.SingleAsync(k => k.KeyId == new string('A', 64), ct);
                key.PublicKey = [2];
                return await db.SaveChangesAsync(ct);
            });
            status = await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/management/status", ct);
            Assert.Equal("Mismatch", status.GetProperty("anchorStatus").GetString());
            await server.WithDbAsync(async db =>
            {
                var key = await db.ManagementSigningKeys.SingleAsync(k => k.KeyId == new string('A', 64), ct);
                key.PublicKey = [1];
                return await db.SaveChangesAsync(ct);
            });
            string previouslyActiveKey;
            await using (var scope = server.Services.CreateAsyncScope())
            {
                var keyStore = scope.ServiceProvider.GetRequiredService<ManagementKeyStore>();
                var key = await keyStore.CreateAsync("admin", ct);
                previouslyActiveKey = key.KeyId;
                Assert.Null(await keyStore.ActivateAsync(key.KeyId, "admin", ct));
            }
            const string backup = "/tmp/labmonitor-anchor-test.dump";
            await server.BackupAsync(backup);
            string revokedKey;
            await using (var scope = server.Services.CreateAsyncScope())
            {
                var keyStore = scope.ServiceProvider.GetRequiredService<ManagementKeyStore>();
                Assert.Null(await keyStore.RevokeAsync(previouslyActiveKey, "admin", ct));
                var key = await keyStore.CreateAsync("admin", ct);
                revokedKey = key.KeyId;
                Assert.Null(await keyStore.RevokeAsync(key.KeyId, "admin", ct));
                var anchored = (await client.ReadAsync(ct)).Value;
                Assert.Contains(key.KeyId, anchored!.Revoked!);
                status = await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/management/status", ct);
                Assert.Equal("Available", status.GetProperty("anchorStatus").GetString());
            }
            await server.RestoreAsync(backup);
            Assert.Contains(revokedKey, (await client.ReadAsync(ct)).Value!.Revoked!);
            Assert.Contains(previouslyActiveKey, (await client.ReadAsync(ct)).Value!.Revoked!);
            Assert.Equal(SigningKeyStates.Active, await server.WithDbAsync(db => db.ManagementSigningKeys.Where(k => k.KeyId == previouslyActiveKey).Select(k => k.State).SingleAsync(ct)));
            status = await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/management/status", ct);
            Assert.Equal("Mismatch", status.GetProperty("anchorStatus").GetString());
            Assert.False(status.GetProperty("executionEnabled").GetBoolean());
            using (var recovery = await server.Admin.PostAsync("/api/ui/management/recovery/begin", null, ct))
                Assert.Equal(HttpStatusCode.NoContent, recovery.StatusCode);
            status = await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/management/status", ct);
            Assert.Equal("Available", status.GetProperty("anchorStatus").GetString());
            Assert.False(status.GetProperty("executionEnabled").GetBoolean());
            Assert.True(status.GetProperty("epoch").GetInt64() > desired.Epoch);
            Assert.Equal(SigningKeyStates.Revoked, await server.WithDbAsync(db => db.ManagementSigningKeys.Where(k => k.KeyId == revokedKey).Select(k => k.State).SingleAsync(ct)));
            Assert.Equal(SigningKeyStates.Revoked, await server.WithDbAsync(db => db.ManagementSigningKeys.Where(k => k.KeyId == previouslyActiveKey).Select(k => k.State).SingleAsync(ct)));
            Assert.True(await server.WithDbAsync(db => db.AuditEvents.AnyAsync(a => a.Action == "management.recovery.started", ct)));
            // Simulate a crash after anchor advancement but before PostgreSQL commits.
            await server.WithDbAsync(async db =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                await ManagementRoles.LockAsync(db, ct);
                var coordinator = new RecoveryAnchorCoordinator(db, new ServerOptions
                {
                    RecoveryAnchorUrl = $"http://127.0.0.1:{port}/", RecoveryAnchorToken = token, RecoveryInstallationId = installation,
                });
                var prior = await coordinator.PrepareAsync(ct);
                var state = await db.ManagementRecoveryStates.SingleAsync(ct);
                state.TrustSequence++;
                await db.SaveChangesAsync(ct);
                await coordinator.AdvanceAsync(prior, ct);
                await tx.RollbackAsync(ct);
                return true;
            });
            status = await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/management/status", ct);
            Assert.Equal("Mismatch", status.GetProperty("anchorStatus").GetString());
            Assert.False(status.GetProperty("executionEnabled").GetBoolean());
            using (var recovery = await server.Admin.PostAsync("/api/ui/management/recovery/begin", null, ct))
                Assert.Equal(HttpStatusCode.NoContent, recovery.StatusCode);
            status = await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/management/status", ct);
            Assert.Equal("Available", status.GetProperty("anchorStatus").GetString());
            using var health = await server.Admin.GetAsync("/healthz", ct);
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        }
        finally
        {
            if (service is not null)
            {
                if (!service.HasExited) service.Kill(entireProcessTree: true);
                await service.WaitForExitAsync(TestContext.Current.CancellationToken);
                service.Dispose();
            }
            Directory.Delete(directory, recursive: true);
        }
    }
}
