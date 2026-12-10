using LabMonitor.Core.Communication;
using LabMonitor.Core.Configuration;
using LabMonitor.Core.Contracts;
using LabMonitor.Core.Models;
using LabMonitor.Core.Persistence;
using LabMonitor.Core.Services;
using LabMonitor.Infrastructure.Persistence;
using LabMonitor.Tests.Communication;
using LabMonitor.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace LabMonitor.Tests.Services;

public sealed class OutboundDispatcherTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeApiClient _api = new();
    private readonly RecordingListener _listener = new();
    private readonly FileOutbox _outbox;
    private readonly ConnectionHealth _health;
    private readonly OutboundDispatcher _dispatcher;

    public OutboundDispatcherTests()
    {
        var options = Options.Create(new AgentOptions { Queue = new QueueOptions { MaxTelemetryBatchSize = 50 } });
        _outbox = new FileOutbox(_temp.Paths, options, _time, NullLogger<FileOutbox>.Instance);
        _health = BackoffAndHealthTests.CreateHealth(_time, random: 0.0);
        _dispatcher = new OutboundDispatcher(_api, _outbox, _health, new DeliverySignal(), [_listener], options, NullLogger<OutboundDispatcher>.Instance);
    }

    public void Dispose() => _temp.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Online_payloads_are_sent_directly_without_touching_disk()
    {
        await _dispatcher.SubmitTelemetryAsync(Telemetry(), Ct);

        Assert.Single(_api.Telemetry);
        Assert.Equal(0, _outbox.GetStatistics().Count);
    }

    [Fact]
    public async Task Server_outage_queues_data_and_backs_off_instead_of_retrying_immediately()
    {
        _api.Offline();

        await _dispatcher.SubmitTelemetryAsync(Telemetry(), Ct);
        var attemptsAfterFirst = 0;
        _api.NextResult = _ => { attemptsAfterFirst++; return ApiResult.Transient("down"); };
        await _dispatcher.SubmitTelemetryAsync(Telemetry(), Ct);
        var drained = await _dispatcher.FlushAsync(Ct);

        Assert.False(drained);
        Assert.Equal(0, attemptsAfterFirst); // Backoff active: no request was made.
        Assert.Equal(2, _outbox.GetStatistics().Count);
    }

    [Fact]
    public async Task Recovery_delivers_inventory_first_then_telemetry_as_one_batch()
    {
        _api.Offline();
        await _dispatcher.SubmitTelemetryAsync(Telemetry(), Ct);
        _time.Advance(TimeSpan.FromMinutes(1));
        await _dispatcher.SubmitTelemetryAsync(Telemetry(), Ct);
        await _dispatcher.SubmitInventoryAsync(Inventory(InventorySection.Software), Ct);
        _time.Advance(TimeSpan.FromMinutes(1));
        await _dispatcher.SubmitTelemetryAsync(Telemetry(), Ct);

        _api.Online();
        _time.Advance(TimeSpan.FromMinutes(15));
        var drained = await _dispatcher.FlushAsync(Ct);

        Assert.True(drained);
        Assert.Single(_api.Inventories);
        var batch = Assert.Single(_api.Telemetry);
        Assert.Equal(3, batch.Samples.Count);
        Assert.True(batch.Samples.Zip(batch.Samples.Skip(1)).All(p => p.First.TimestampUtc <= p.Second.TimestampUtc));
        Assert.Equal(0, _outbox.GetStatistics().Count);
        Assert.True(_health.IsOnline);
        Assert.Single(_listener.Delivered);
    }

    [Fact]
    public async Task New_data_is_queued_behind_existing_backlog_to_preserve_order()
    {
        _api.Offline();
        await _dispatcher.SubmitTelemetryAsync(Telemetry(), Ct);

        _api.Online();
        _time.Advance(TimeSpan.FromMinutes(15));
        await _dispatcher.SubmitTelemetryAsync(Telemetry(), Ct);

        Assert.Empty(_api.Telemetry);
        Assert.Equal(2, _outbox.GetStatistics().Count);
    }

    [Fact]
    public async Task Rejected_payloads_are_dropped_not_retried_forever()
    {
        _api.NextResult = _ => ApiResult.Rejected("HTTP 400", 400);

        await _dispatcher.SubmitInventoryAsync(Inventory(InventorySection.Hardware), Ct);

        Assert.Equal(0, _outbox.GetStatistics().Count);
        Assert.Empty(_listener.Delivered);
        Assert.True(_health.IsOnline);
    }

    [Fact]
    public async Task Unconfigured_server_keeps_data_queued_without_backoff_errors()
    {
        _api.NextResult = _ => ApiResult.NotConfigured();

        await _dispatcher.SubmitTelemetryAsync(Telemetry(), Ct);
        var drained = await _dispatcher.FlushAsync(Ct);

        Assert.False(drained);
        Assert.Equal(1, _outbox.GetStatistics().Count);
        Assert.True(_health.IsOnline);
    }

    [Fact]
    public async Task Flush_stops_at_first_failure_and_keeps_remaining_items()
    {
        _api.Offline();
        await _dispatcher.SubmitInventoryAsync(Inventory(InventorySection.Hardware), Ct);
        await _dispatcher.SubmitInventoryAsync(Inventory(InventorySection.Software), Ct);
        _time.Advance(TimeSpan.FromMinutes(15));

        var calls = 0;
        _api.NextResult = _ => ++calls == 1 ? ApiResult.Success(200) : ApiResult.Transient("down again");
        var drained = await _dispatcher.FlushAsync(Ct);

        Assert.False(drained);
        Assert.Equal(2, calls);
        Assert.Equal(1, _outbox.GetStatistics().Count);
    }

    [Fact]
    public async Task Corrupt_queued_payload_is_discarded_and_delivery_continues()
    {
        await _outbox.EnqueueAsync(OutboxItemKind.HardwareInventory, "{ corrupt"u8.ToArray(), Ct);
        await _outbox.EnqueueAsync(OutboxItemKind.Telemetry, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(Telemetry(), Core.Serialization.AgentJson.Options), Ct);

        var drained = await _dispatcher.FlushAsync(Ct);

        Assert.True(drained);
        Assert.Single(_api.Telemetry);
    }

    private static TelemetryReport Telemetry() => HttpAgentApiClientTests.Telemetry(sampleCount: 1) with
    {
        Samples = [new PerformanceSample { TimestampUtc = DateTimeOffset.UtcNow, CpuPercent = 10 }],
    };

    private static InventoryReport Inventory(InventorySection section) => new()
    {
        ReportId = Guid.NewGuid(),
        InstallationId = Guid.NewGuid(),
        Hostname = "LAB1-PC-017",
        AgentVersion = "0.1.0",
        CollectedAtUtc = DateTimeOffset.UtcNow,
        Section = section,
        Fingerprint = "sha256:test",
    };

    private sealed class RecordingListener : IInventoryDeliveryListener
    {
        public List<InventoryReport> Delivered { get; } = [];

        public Task OnInventoryDeliveredAsync(InventoryReport report, CancellationToken cancellationToken)
        {
            Delivered.Add(report);
            return Task.CompletedTask;
        }
    }
}
