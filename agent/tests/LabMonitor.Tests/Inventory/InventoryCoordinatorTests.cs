using LabMonitor.Core.Collectors;
using LabMonitor.Core.Communication;
using LabMonitor.Core.Configuration;
using LabMonitor.Core.Contracts;
using LabMonitor.Core.Identity;
using LabMonitor.Core.Inventory;
using LabMonitor.Core.Models;
using LabMonitor.Core.Services;
using LabMonitor.Infrastructure.Persistence;
using LabMonitor.Tests.Communication;
using LabMonitor.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using static LabMonitor.Tests.TestSupport.SampleInventory;

namespace LabMonitor.Tests.Inventory;

public sealed class InventoryCoordinatorTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 10, 1, 8, 0, 0, TimeSpan.Zero));
    private readonly FakeApiClient _api = new();
    private readonly FileOutbox _outbox;
    private readonly FileInventoryBaselineStore _baselines;
    private readonly FixedIdentity _identity = new();
    private readonly AgentStatusTracker _status = new();
    private readonly AgentOptions _options = new() { ServerUrl = "https://old-server:5443/", InventoryResendInterval = TimeSpan.FromHours(24) };

    private readonly Stub<ComputerInfo> _computer = new();
    private readonly Stub<OperatingSystemInfo> _os = new();
    private readonly Stub<ProcessorInfo> _cpu = new();
    private readonly Stub<MemoryInfo> _memory = new();
    private readonly Stub<StorageInfo> _storage = new();
    private readonly Stub<NetworkInfo> _network = new();
    private readonly Stub<SoftwareInventory> _software = new();
    private readonly InventoryCoordinator _coordinator;
    private readonly OutboundDispatcher _dispatcher;

    public InventoryCoordinatorTests()
    {
        var options = Options.Create(_options);
        _outbox = new FileOutbox(_temp.Paths, options, _time, NullLogger<FileOutbox>.Instance);
        _baselines = new FileInventoryBaselineStore(_temp.Paths, NullLogger<FileInventoryBaselineStore>.Instance);
        var health = BackoffAndHealthTests.CreateHealth(_time, random: 0.0);
        var updater = new InventoryBaselineUpdater(_baselines, HttpAgentApiClientTests.Runtime, options, _identity, _time, NullLogger<InventoryBaselineUpdater>.Instance);
        _dispatcher = new OutboundDispatcher(_api, _outbox, health, new DeliverySignal(), [updater], options, NullLogger<OutboundDispatcher>.Instance);
        var payloads = new PayloadFactory(_identity, HttpAgentApiClientTests.Runtime, _time);

        var hardware = new HardwareInventoryService(_computer, _os, _cpu, _memory, _storage, _network, _time, NullLogger<HardwareInventoryService>.Instance);
        var software = new SoftwareInventoryService(_software, _time, NullLogger<SoftwareInventoryService>.Instance);
        _coordinator = new InventoryCoordinator(
            hardware, software, _baselines, payloads, _dispatcher, _status, _identity, options, _time, NullLogger<InventoryCoordinator>.Instance);

        SetHardware(HardwareWith());
        _software.Value = SoftwareWith(("Google Chrome", "129.0"), ("Cisco Packet Tracer", "8.2.2"));
    }

    public void Dispose() => _temp.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task First_run_sends_full_report_without_changes_and_records_baseline()
    {
        var result = await _coordinator.RunSoftwareAsync(Ct);

        Assert.Equal(InventoryRunOutcome.Submitted, result.Outcome);
        var report = Assert.Single(_api.Inventories);
        Assert.Equal(InventorySection.Software, report.Section);
        Assert.Null(report.BaselineFingerprint);
        Assert.Empty(report.Changes);
        Assert.Equal(2, report.Software!.Applications.Count);
        Assert.Equal(report.Fingerprint, (await _baselines.LoadSoftwareAsync(Ct))!.Fingerprint);
        Assert.Equal(report.Fingerprint, _status.Snapshot(0, 100).SoftwareFingerprint);
    }

    [Fact]
    public async Task Unchanged_inventory_is_not_resent_until_refresh_interval()
    {
        await _coordinator.RunHardwareAsync(Ct);
        _time.Advance(TimeSpan.FromHours(6));

        Assert.Equal(InventoryRunOutcome.Unchanged, (await _coordinator.RunHardwareAsync(Ct)).Outcome);
        Assert.Single(_api.Inventories);

        _time.Advance(TimeSpan.FromHours(18));
        var refresh = await _coordinator.RunHardwareAsync(Ct);

        Assert.Equal(InventoryRunOutcome.Submitted, refresh.Outcome);
        Assert.Equal(2, _api.Inventories.Count);
        Assert.Empty(_api.Inventories[1].Changes);
        Assert.Equal(_api.Inventories[0].Fingerprint, _api.Inventories[1].BaselineFingerprint);
    }

    [Fact]
    public async Task Overlapping_runs_are_serialized_so_a_change_is_reported_once()
    {
        // A management "refresh inventory" task can arrive while the scheduled worker is collecting.
        await _coordinator.RunSoftwareAsync(Ct);
        _software.Value = SoftwareWith(("Google Chrome", "129.0"), ("Cisco Packet Tracer", "8.2.2"), ("Visual Studio Code", "1.94.0"));
        _software.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var before = _software.Collections;

        var scheduled = _coordinator.RunSoftwareAsync(Ct);
        var requested = _coordinator.RunSoftwareAsync(Ct, force: true);
        await Task.Delay(100, Ct);
        Assert.Equal(before + 1, Volatile.Read(ref _software.Collections));

        _software.Gate.SetResult();
        await Task.WhenAll(scheduled, requested);

        var installed = _api.Inventories.SelectMany(r => r.Changes).Count(c => c.Summary == "Visual Studio Code installed");
        Assert.Equal(1, installed);
        Assert.Equal(_api.Inventories[^2].Fingerprint, _api.Inventories[^1].BaselineFingerprint);
    }

    [Fact]
    public async Task Installed_and_removed_software_is_reported_against_baseline()
    {
        await _coordinator.RunSoftwareAsync(Ct);
        _software.Value = SoftwareWith(("Google Chrome", "129.0"), ("Visual Studio Code", "1.94.0"));

        await _coordinator.RunSoftwareAsync(Ct);

        var report = _api.Inventories[^1];
        Assert.Equal(_api.Inventories[0].Fingerprint, report.BaselineFingerprint);
        Assert.Equal(["Cisco Packet Tracer removed", "Visual Studio Code installed"], report.Changes.Select(c => c.Summary).Order());
    }

    [Fact]
    public async Task Changes_made_while_offline_are_merged_into_one_report_against_last_delivered_baseline()
    {
        await _coordinator.RunSoftwareAsync(Ct);
        _api.Offline();

        _software.Value = SoftwareWith(("Google Chrome", "129.0"), ("Cisco Packet Tracer", "8.2.2"), ("Visual Studio Code", "1.94.0"));
        await _coordinator.RunSoftwareAsync(Ct);
        _time.Advance(TimeSpan.FromHours(6));
        _software.Value = SoftwareWith(("Google Chrome", "130.0"), ("Visual Studio Code", "1.94.0"));
        await _coordinator.RunSoftwareAsync(Ct);

        Assert.Equal(1, _outbox.GetStatistics().Count); // Older snapshot was replaced.

        _api.Online();
        _time.Advance(TimeSpan.FromMinutes(15));
        await _dispatcher.FlushAsync(Ct);

        var delivered = _api.Inventories[^1];
        Assert.Equal(
            ["Cisco Packet Tracer removed", "Google Chrome version changed from 129.0 to 130.0", "Visual Studio Code installed"],
            delivered.Changes.Select(c => c.Summary).Order());
        Assert.Equal(InventoryRunOutcome.Unchanged, (await _coordinator.RunSoftwareAsync(Ct)).Outcome);
    }

    [Fact]
    public async Task Ram_downgrade_is_reported()
    {
        await _coordinator.RunHardwareAsync(Ct);
        SetHardware(HardwareWith(ramGiB: 8));

        await _coordinator.RunHardwareAsync(Ct);

        Assert.Contains(_api.Inventories[^1].Changes, c => c.Summary == "RAM changed from 16 GB to 8 GB");
    }

    [Fact]
    public async Task Collector_failure_is_not_reported_as_removed_hardware()
    {
        await _coordinator.RunHardwareAsync(Ct);
        _storage.Fail = true;
        _memory.Fail = true;

        var result = await _coordinator.RunHardwareAsync(Ct);

        Assert.Equal(InventoryRunOutcome.Unchanged, result.Outcome);
        Assert.Empty(result.Changes);
        Assert.Contains("collector-issues", _status.Snapshot(0, 100).Reasons);
    }

    [Fact]
    public async Task Failed_software_collection_sends_nothing()
    {
        await _coordinator.RunSoftwareAsync(Ct);
        _software.Fail = true;

        var result = await _coordinator.RunSoftwareAsync(Ct);

        Assert.Equal(InventoryRunOutcome.CollectionFailed, result.Outcome);
        Assert.Single(_api.Inventories);
        Assert.NotNull(_status.Snapshot(0, 100).SoftwareFingerprint);
    }

    [Fact]
    public async Task Rejected_report_does_not_advance_baseline()
    {
        _api.NextResult = _ => ApiResult.Rejected("HTTP 400", 400);

        await _coordinator.RunSoftwareAsync(Ct);

        Assert.Null(await _baselines.LoadSoftwareAsync(Ct));
    }

    [Fact]
    public async Task Baseline_from_previous_installation_is_ignored()
    {
        await _coordinator.RunSoftwareAsync(Ct);
        _identity.Regenerate();
        _software.Value = SoftwareWith(("Google Chrome", "129.0"));

        await _coordinator.RunSoftwareAsync(Ct);

        var report = _api.Inventories[^1];
        Assert.Null(report.BaselineFingerprint);
        Assert.Empty(report.Changes);
    }

    [Fact]
    public async Task Corrupt_baseline_file_leads_to_full_report()
    {
        await _coordinator.RunSoftwareAsync(Ct);
        await File.WriteAllTextAsync(_baselines.SoftwarePath, "{ not json", Ct);

        var result = await _coordinator.RunSoftwareAsync(Ct);

        Assert.Equal(InventoryRunOutcome.Submitted, result.Outcome);
        Assert.Null(_api.Inventories[^1].BaselineFingerprint);
    }

    [Fact]
    public async Task Server_switch_resends_unchanged_hardware_and_software()
    {
        await _coordinator.RunHardwareAsync(Ct);
        await _coordinator.RunSoftwareAsync(Ct);
        _options.ServerUrl = "https://new-server:5443/";
        Assert.Equal(InventoryRunOutcome.Submitted, (await _coordinator.RunHardwareAsync(Ct)).Outcome);
        Assert.Equal(InventoryRunOutcome.Submitted, (await _coordinator.RunSoftwareAsync(Ct)).Outcome);
        Assert.All(_api.Inventories.Skip(2), report => Assert.Null(report.BaselineFingerprint));
        Assert.Equal(InventoryRunOutcome.Unchanged, (await _coordinator.RunHardwareAsync(Ct)).Outcome);
        Assert.Equal(InventoryRunOutcome.Unchanged, (await _coordinator.RunSoftwareAsync(Ct)).Outcome);
    }

    [Fact]
    public async Task New_enrollment_resends_unchanged_inventory()
    {
        await _coordinator.RunHardwareAsync(Ct);
        await _coordinator.RunSoftwareAsync(Ct);
        await _identity.SetDeviceIdAsync("new-device", Ct);
        Assert.Equal(InventoryRunOutcome.Submitted, (await _coordinator.RunHardwareAsync(Ct)).Outcome);
        Assert.Equal(InventoryRunOutcome.Submitted, (await _coordinator.RunSoftwareAsync(Ct)).Outcome);
        Assert.All(_api.Inventories.Skip(2), report => Assert.Null(report.BaselineFingerprint));
    }

    [Fact]
    public async Task Legacy_baseline_without_server_binding_is_resent()
    {
        await _coordinator.RunSoftwareAsync(Ct);
        var baseline = (await _baselines.LoadSoftwareAsync(Ct))!;
        await _baselines.SaveSoftwareAsync(baseline with { ServerUrl = null }, Ct);
        Assert.Equal(InventoryRunOutcome.Submitted, (await _coordinator.RunSoftwareAsync(Ct)).Outcome);
        Assert.Null(_api.Inventories[^1].BaselineFingerprint);
    }

    [Fact]
    public async Task Startup_resends_even_a_recent_baseline_for_same_server()
    {
        var profile = InventoryProjection.ToProfile(_software.Value!);
        await _baselines.SaveSoftwareAsync(new InventoryBaseline<SoftwareProfile>(
            _identity.Current.InstallationId, InventoryFingerprint.Compute(profile), _time.GetUtcNow(),
            profile, _options.ServerUrl!.TrimEnd('/'), _identity.Current.DeviceId), Ct);
        Assert.Equal(InventoryRunOutcome.Submitted, (await _coordinator.RunSoftwareAsync(Ct)).Outcome);
        Assert.Equal(InventoryRunOutcome.Unchanged, (await _coordinator.RunSoftwareAsync(Ct)).Outcome);
    }

    private void SetHardware(HardwareInventory inventory)
    {
        _computer.Value = inventory.Computer;
        _os.Value = inventory.OperatingSystem;
        _cpu.Value = inventory.Processor;
        _memory.Value = inventory.Memory;
        _storage.Value = inventory.Storage;
        _network.Value = inventory.Network;
    }

    private sealed class Stub<T> : ICollector<T>
        where T : class
    {
        public T? Value { get; set; }

        public bool Fail { get; set; }

        public string Component => typeof(T).Name;

        /// <summary>When set, each collection waits for it, so a test can hold a run in progress.</summary>
        public TaskCompletionSource? Gate { get; set; }

        public int Collections;

        public async Task<T> CollectAsync(CollectionContext context, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Collections);
            if (Gate is not null) await Gate.Task.WaitAsync(cancellationToken);
            return Fail || Value is null ? throw new InvalidOperationException("WMI query failed") : Value;
        }
    }

    private sealed class FixedIdentity : IAgentIdentityProvider
    {
        public AgentIdentity Current { get; private set; } = new() { InstallationId = Guid.NewGuid(), CreatedAtUtc = DateTimeOffset.UtcNow };

        public Task<AgentIdentity> InitializeAsync(CancellationToken cancellationToken) => Task.FromResult(Current);

        public Task<AgentIdentity> SetDeviceIdAsync(string? deviceId, CancellationToken cancellationToken) =>
            Task.FromResult(Current = Current with { DeviceId = deviceId });

        public void Regenerate() => Current = new AgentIdentity
        {
            InstallationId = Guid.NewGuid(),
            CreatedAtUtc = DateTimeOffset.UtcNow,
            PreviousInstallationId = Current.InstallationId,
        };
    }
}
