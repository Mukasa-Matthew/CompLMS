using System.Net;
using System.Text;
using LabMonitor.Agent.Workers;
using LabMonitor.Core.Communication;
using LabMonitor.Core.Configuration;
using LabMonitor.Core.Persistence;
using LabMonitor.Core.Security;
using LabMonitor.Core.Services;
using LabMonitor.Infrastructure.Communication;
using LabMonitor.Infrastructure.Persistence;
using LabMonitor.Infrastructure.Security;
using LabMonitor.Tests.Communication;
using LabMonitor.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace LabMonitor.Tests.Security;

public sealed class SecurityHardeningTests : IDisposable
{
    private const string Token = "lm_dev_7f3a9c2e1b5d4f60a8e2c9b1d3f5a7e9";
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Dpapi_store_round_trips_credential()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("DPAPI is Windows-only; run this test on Windows.");
            return;
        }

        var store = new DpapiDeviceCredentialStore(_temp.Paths, NullLogger<DpapiDeviceCredentialStore>.Instance);
        Assert.Null(await store.GetAsync(Ct));

        await store.SaveAsync(new DeviceCredential("Bearer", Token), Ct);
        var reloaded = await new DpapiDeviceCredentialStore(_temp.Paths, NullLogger<DpapiDeviceCredentialStore>.Instance).GetAsync(Ct);

        Assert.Equal(new DeviceCredential("Bearer", Token), reloaded);

        await store.DeleteAsync(Ct);
        Assert.False(File.Exists(store.FilePath));
    }

    [Fact]
    public async Task Dpapi_enrollment_code_store_round_trips_without_plain_text()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("DPAPI is Windows-only; run this test on Windows.");
            return;
        }

        const string code = "K7QM-2XRP-9TWD-HC4B";
        var store = new DpapiEnrollmentCodeStore(_temp.Paths, NullLogger<DpapiEnrollmentCodeStore>.Instance);
        Assert.Null(await store.GetAsync(Ct));

        await store.SaveAsync(code.ToLowerInvariant(), Ct);

        Assert.Equal(code, await new DpapiEnrollmentCodeStore(_temp.Paths, NullLogger<DpapiEnrollmentCodeStore>.Instance).GetAsync(Ct));
        Assert.DoesNotContain(code, Encoding.UTF8.GetString(await File.ReadAllBytesAsync(store.FilePath, Ct)), StringComparison.Ordinal);

        await File.WriteAllBytesAsync(store.FilePath, [1, 2, 3], Ct);
        Assert.Null(await store.GetAsync(Ct));
    }

    [Fact]
    public async Task Dpapi_store_never_writes_the_token_in_plain_text()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("DPAPI is Windows-only; run this test on Windows.");
            return;
        }

        var store = new DpapiDeviceCredentialStore(_temp.Paths, NullLogger<DpapiDeviceCredentialStore>.Instance);
        await store.SaveAsync(new DeviceCredential("Bearer", Token), Ct);

        var bytes = await File.ReadAllBytesAsync(store.FilePath, Ct);
        Assert.DoesNotContain(Token, Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        Assert.DoesNotContain(Token, Encoding.Unicode.GetString(bytes), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dpapi_store_treats_tampered_file_as_not_enrolled_without_logging_content()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("DPAPI is Windows-only; run this test on Windows.");
            return;
        }

        var logger = new ListLogger<DpapiDeviceCredentialStore>();
        await new DpapiDeviceCredentialStore(_temp.Paths, logger).SaveAsync(new DeviceCredential("Bearer", Token), Ct);
        var path = Path.Combine(_temp.Paths.SecretsDirectory, "device-credential.bin");
        var bytes = await File.ReadAllBytesAsync(path, Ct);
        bytes[^5] ^= 0xFF;
        await File.WriteAllBytesAsync(path, bytes, Ct);

        var reloaded = await new DpapiDeviceCredentialStore(_temp.Paths, logger).GetAsync(Ct);

        Assert.Null(reloaded);
        Assert.DoesNotContain(Token, logger.AllText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Credential_and_server_text_never_reach_logs_or_results_unsanitized()
    {
        var healthLogger = new ListLogger<ConnectionHealth>();
        var health = new ConnectionHealth(
            Options.Create(new AgentOptions()), new FakeTimeProvider(), healthLogger);
        var responses = new Queue<HttpResponseMessage>(
        [
            new HttpResponseMessage(HttpStatusCode.Unauthorized),
            new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { ReasonPhrase = "Down\u001b[2J\u0007\tInjected" },
            new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent($"{{\"echo\":\"{Token}\"}}") },
        ]);
        var handler = FakeHttpHandler.Returning(() => responses.Dequeue());
        var clientLogger = new ListLogger<HttpAgentApiClient>();
        var client = new HttpAgentApiClient(
            new FakeHttpClientFactory(handler),
            Options.Create(new AgentOptions { ServerUrl = "https://server.example/" }),
            new StaticCredential(new DeviceCredential("Bearer", Token)),
            HttpAgentApiClientTests.Runtime,
            TimeProvider.System,
            clientLogger);

        var results = new List<ApiResult>();
        for (var i = 0; i < 3; i++)
        {
            var result = await client.SendHeartbeatAsync(HttpAgentApiClientTests.Heartbeat(), Ct);
            health.RecordFailure(result);
            results.Add(result);
        }

        var everything = string.Join('\n', results.Select(r => r.ToString())) + healthLogger.AllText + clientLogger.AllText;
        Assert.DoesNotContain(Token, everything, StringComparison.Ordinal);
        Assert.Equal(ApiOutcome.AuthenticationFailure, results[0].Outcome);
        Assert.DoesNotContain(results[1].Detail!, char.IsControl);
        Assert.Contains("Injected", results[1].Detail!, StringComparison.Ordinal);
        Assert.Equal(ApiOutcome.Rejected, results[2].Outcome);
    }

    [Fact]
    public void Config_audit_is_quiet_for_missing_files_and_non_windows()
    {
        Assert.Empty(ConfigurationFileAudit.FindUnsafeWriters(Path.Combine(_temp.Paths.DataDirectory, "missing.json")));
    }

    [Fact]
    public async Task Status_file_records_running_then_clean_stop()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero));
        var options = Options.Create(new AgentOptions());
        var store = new FileLocalAgentStatusStore(_temp.Paths);
        var health = new ConnectionHealth(options, time, NullLogger<ConnectionHealth>.Instance);
        var worker = new StatusFileWorker(
            store,
            HttpAgentApiClientTests.Runtime,
            health,
            new FileOutbox(_temp.Paths, options, time, NullLogger<FileOutbox>.Instance),
            new AgentStatusTracker(),
            time,
            NullLogger<StatusFileWorker>.Instance);

        await worker.StartAsync(Ct);
        var running = await store.ReadAsync(Ct);
        health.RecordSuccess();
        await worker.StopAsync(Ct);
        var stopped = await store.ReadAsync(Ct);

        Assert.Equal(AgentRunState.Running, running!.State);
        Assert.False(running.CleanShutdown);
        Assert.Null(running.LastSuccessfulContactUtc);
        Assert.Equal(AgentRunState.Stopped, stopped!.State);
        Assert.True(stopped.CleanShutdown);
        Assert.Equal(time.GetUtcNow(), stopped.LastSuccessfulContactUtc);
        Assert.Equal("0.1.0", stopped.AgentVersion);
    }

    [Fact]
    public async Task Unreadable_status_file_is_ignored()
    {
        var store = new FileLocalAgentStatusStore(_temp.Paths);
        await File.WriteAllTextAsync(store.FilePath, "{ broken", Ct);

        Assert.Null(await store.ReadAsync(Ct));
    }

    [Fact]
    public void Failed_collection_keeps_last_known_fingerprint()
    {
        var tracker = new AgentStatusTracker();
        tracker.RecordSoftware("sha256:abc", 0);
        tracker.RecordSoftware(null, 1);

        var snapshot = tracker.Snapshot(0, 100);

        Assert.Equal("sha256:abc", snapshot.SoftwareFingerprint);
        Assert.Contains("collector-issues", snapshot.Reasons);
    }

    private sealed class StaticCredential(DeviceCredential credential) : IDeviceCredentialProvider
    {
        public Task<DeviceCredential?> GetAsync(CancellationToken cancellationToken) => Task.FromResult<DeviceCredential?>(credential);
    }
}
