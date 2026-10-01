using System.Text;
using LabMonitor.Core.Configuration;
using LabMonitor.Core.Persistence;
using LabMonitor.Infrastructure.Persistence;
using LabMonitor.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace LabMonitor.Tests.Persistence;

public sealed class OutboxTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 10, 1, 12, 0, 0, TimeSpan.Zero);
    private readonly TempDirectory _temp = new();
    private readonly FakeTimeProvider _time = new(Now);

    public void Dispose() => _temp.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Policy_removes_expired_items_by_kind_specific_retention()
    {
        var options = new QueueOptions { TelemetryRetention = TimeSpan.FromHours(24), InventoryRetention = TimeSpan.FromDays(14) };
        var items = new[]
        {
            Item(OutboxItemKind.Telemetry, Now.AddHours(-25)),
            Item(OutboxItemKind.Telemetry, Now.AddHours(-1)),
            Item(OutboxItemKind.SoftwareInventory, Now.AddDays(-10)),
            Item(OutboxItemKind.HardwareInventory, Now.AddDays(-15)),
        };

        var evicted = OutboxPolicy.SelectEvictions(items, Now, options);

        Assert.Equal([items[0], items[3]], evicted);
    }

    [Fact]
    public void Policy_evicts_oldest_telemetry_before_any_inventory_when_over_limits()
    {
        var options = new QueueOptions { MaxItems = 10, MaxTotalBytes = 10_000 };
        var inventory = Item(OutboxItemKind.SoftwareInventory, Now.AddHours(-5));
        var telemetry = Enumerable.Range(0, 12).Select(i => Item(OutboxItemKind.Telemetry, Now.AddMinutes(-60 + i))).ToArray();

        var evicted = OutboxPolicy.SelectEvictions([inventory, .. telemetry], Now, options);

        Assert.Equal(3, evicted.Count);
        Assert.Equal(telemetry.Take(3), evicted);
        Assert.DoesNotContain(inventory, evicted);
    }

    [Fact]
    public void Policy_enforces_byte_budget()
    {
        var options = new QueueOptions { MaxItems = 1000, MaxTotalBytes = 2500 };
        var items = Enumerable.Range(0, 5).Select(i => Item(OutboxItemKind.Telemetry, Now.AddMinutes(i), size: 1000)).ToArray();

        var evicted = OutboxPolicy.SelectEvictions(items, Now.AddMinutes(10), options);

        Assert.Equal(3, evicted.Count);
    }

    [Fact]
    public void Delivery_order_is_inventory_first_then_oldest_telemetry()
    {
        var t1 = Item(OutboxItemKind.Telemetry, Now.AddMinutes(-10));
        var inv = Item(OutboxItemKind.HardwareInventory, Now.AddMinutes(-1));
        var t2 = Item(OutboxItemKind.Telemetry, Now.AddMinutes(-5));

        Assert.Equal([inv, t1, t2], OutboxPolicy.DeliveryOrder([t2, inv, t1]));
    }

    [Fact]
    public async Task Queued_items_survive_a_restart()
    {
        var first = CreateOutbox();
        await first.EnqueueAsync(OutboxItemKind.Telemetry, Payload("a"), Ct);
        _time.Advance(TimeSpan.FromMinutes(1));
        await first.EnqueueAsync(OutboxItemKind.SoftwareInventory, Payload("b"), Ct);

        var restarted = CreateOutbox();
        var items = restarted.Peek(10);

        Assert.Equal([OutboxItemKind.SoftwareInventory, OutboxItemKind.Telemetry], items.Select(i => i.Kind));
        Assert.Equal("b", Encoding.UTF8.GetString((await restarted.ReadAsync(items[0], Ct))!));
    }

    [Fact]
    public async Task Newer_inventory_snapshot_replaces_older_one_of_same_section()
    {
        var outbox = CreateOutbox();
        await outbox.EnqueueAsync(OutboxItemKind.SoftwareInventory, Payload("old"), Ct);
        await outbox.EnqueueAsync(OutboxItemKind.HardwareInventory, Payload("hw"), Ct);
        await outbox.EnqueueAsync(OutboxItemKind.SoftwareInventory, Payload("new"), Ct);

        var software = Assert.Single(outbox.Peek(10, OutboxItemKind.SoftwareInventory));
        Assert.Equal("new", Encoding.UTF8.GetString((await outbox.ReadAsync(software, Ct))!));
        Assert.Equal(2, outbox.GetStatistics().Count);
        Assert.Equal(2, Directory.GetFiles(_temp.Paths.QueueDirectory).Length);
    }

    [Fact]
    public async Task Queue_never_exceeds_max_items_on_disk()
    {
        var outbox = CreateOutbox(new QueueOptions { MaxItems = 10 });
        for (var i = 0; i < 25; i++)
        {
            await outbox.EnqueueAsync(OutboxItemKind.Telemetry, Payload($"t{i}"), Ct);
            _time.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Equal(10, outbox.GetStatistics().Count);
        Assert.Equal(10, Directory.GetFiles(_temp.Paths.QueueDirectory).Length);
        var oldestKept = outbox.Peek(1)[0];
        Assert.Equal("t15", Encoding.UTF8.GetString((await outbox.ReadAsync(oldestKept, Ct))!));
    }

    [Fact]
    public async Task Expired_items_are_removed_on_peek_without_new_enqueues()
    {
        var outbox = CreateOutbox(new QueueOptions { TelemetryRetention = TimeSpan.FromHours(1) });
        await outbox.EnqueueAsync(OutboxItemKind.Telemetry, Payload("x"), Ct);

        _time.Advance(TimeSpan.FromHours(2));

        Assert.Empty(outbox.Peek(10));
        Assert.Empty(Directory.GetFiles(_temp.Paths.QueueDirectory));
    }

    [Fact]
    public async Task Payload_larger_than_whole_budget_is_refused()
    {
        var outbox = CreateOutbox(new QueueOptions { MaxTotalBytes = 1024 * 1024 });

        var accepted = await outbox.EnqueueAsync(OutboxItemKind.Telemetry, new byte[(1024 * 1024) + 1], Ct);

        Assert.False(accepted);
        Assert.Equal(0, outbox.GetStatistics().Count);
    }

    [Fact]
    public async Task Interrupted_writes_and_foreign_files_are_cleaned_on_load()
    {
        var dir = _temp.Paths.QueueDirectory;
        await File.WriteAllTextAsync(Path.Combine(dir, "0638634528000000000-telemetry-0123456789abcdef0123456789abcdef.json.tmp"), "partial", Ct);
        await File.WriteAllTextAsync(Path.Combine(dir, "notes.txt"), "x", Ct);
        await File.WriteAllTextAsync(Path.Combine(dir, "0638634528000000000-unknownkind-0123456789abcdef0123456789abcdef.json"), "x", Ct);

        var outbox = CreateOutbox();

        Assert.Equal(0, outbox.GetStatistics().Count);
        Assert.Empty(Directory.GetFiles(dir));
    }

    [Fact]
    public async Task Removed_items_are_deleted_from_disk()
    {
        var outbox = CreateOutbox();
        await outbox.EnqueueAsync(OutboxItemKind.Telemetry, Payload("x"), Ct);

        outbox.Remove(outbox.Peek(10));

        Assert.Equal(0, outbox.GetStatistics().Count);
        Assert.Empty(Directory.GetFiles(_temp.Paths.QueueDirectory));
    }

    private FileOutbox CreateOutbox(QueueOptions? queue = null) =>
        new(_temp.Paths, Options.Create(new AgentOptions { Queue = queue ?? new QueueOptions() }), _time, NullLogger<FileOutbox>.Instance);

    private static byte[] Payload(string text) => Encoding.UTF8.GetBytes(text);

    private static OutboxItem Item(OutboxItemKind kind, DateTimeOffset created, long size = 100) =>
        new(Guid.NewGuid().ToString("N"), kind, created, size);
}
