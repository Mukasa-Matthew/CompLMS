using LabMonitor.Core.Configuration;

namespace LabMonitor.Core.Persistence;

public enum OutboxItemKind
{
    HardwareInventory,
    SoftwareInventory,
    Telemetry,
}

public sealed record OutboxItem(string Id, OutboxItemKind Kind, DateTimeOffset CreatedUtc, long SizeBytes);

public sealed record OutboxStatistics(int Count, long TotalBytes, DateTimeOffset? OldestUtc);

/// <summary>
/// Bounded local store of payloads that could not be delivered yet. Survives restarts.
/// </summary>
public interface IOutbox
{
    /// <returns>False when the payload was refused (larger than the whole queue budget).</returns>
    Task<bool> EnqueueAsync(OutboxItemKind kind, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken);

    /// <summary>Items in delivery order (inventory before telemetry, oldest first), after applying retention.</summary>
    IReadOnlyList<OutboxItem> Peek(int maxItems, OutboxItemKind? kind = null);

    /// <returns>Null when the item vanished or is unreadable (it is removed from the queue).</returns>
    Task<byte[]?> ReadAsync(OutboxItem item, CancellationToken cancellationToken);

    void Remove(IEnumerable<OutboxItem> items);

    OutboxStatistics GetStatistics();
}

/// <summary>Pure retention/eviction rules, kept separate from file I/O so they are easy to test.</summary>
public static class OutboxPolicy
{
    /// <summary>
    /// Inventory reports are full snapshots whose changes are computed against the last
    /// delivered snapshot, so only the newest undelivered report of each section matters.
    /// </summary>
    public static bool IsCoalescing(OutboxItemKind kind) => kind is OutboxItemKind.HardwareInventory or OutboxItemKind.SoftwareInventory;

    /// <summary>Lower is delivered first and evicted last.</summary>
    public static int Priority(OutboxItemKind kind) => kind == OutboxItemKind.Telemetry ? 1 : 0;

    public static IEnumerable<OutboxItem> DeliveryOrder(IEnumerable<OutboxItem> items) =>
        items.OrderBy(i => Priority(i.Kind)).ThenBy(i => i.CreatedUtc).ThenBy(i => i.Id, StringComparer.Ordinal);

    /// <summary>
    /// Items to delete: first everything past its retention, then, while the queue exceeds
    /// its item or byte budget, the oldest telemetry, and only then the oldest inventory.
    /// </summary>
    public static IReadOnlyList<OutboxItem> SelectEvictions(IReadOnlyCollection<OutboxItem> items, DateTimeOffset now, QueueOptions options)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(options);

        var evicted = new List<OutboxItem>();
        var remaining = new List<OutboxItem>();
        foreach (var item in items)
        {
            var retention = item.Kind == OutboxItemKind.Telemetry ? options.TelemetryRetention : options.InventoryRetention;
            if (now - item.CreatedUtc > retention)
            {
                evicted.Add(item);
            }
            else
            {
                remaining.Add(item);
            }
        }

        var count = remaining.Count;
        var bytes = remaining.Sum(i => i.SizeBytes);
        var evictionOrder = remaining
            .OrderByDescending(i => Priority(i.Kind))
            .ThenBy(i => i.CreatedUtc)
            .ThenBy(i => i.Id, StringComparer.Ordinal);

        foreach (var item in evictionOrder)
        {
            if (count <= options.MaxItems && bytes <= options.MaxTotalBytes)
            {
                break;
            }

            evicted.Add(item);
            count--;
            bytes -= item.SizeBytes;
        }

        return evicted;
    }
}
