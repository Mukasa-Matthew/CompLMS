using System.Globalization;
using LabMonitor.Core.Configuration;
using LabMonitor.Core.Persistence;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LabMonitor.Infrastructure.Persistence;

/// <summary>
/// One JSON file per queued payload in <c>queue\</c>, named
/// <c>{createdTicks}-{kind}-{id}.json</c> so the index is rebuilt from file names alone
/// (no file reads) after a restart. Files are written atomically; limits are enforced on
/// every enqueue and peek, so the queue can never grow without bound.
/// </summary>
public sealed class FileOutbox : IOutbox
{
    private const string Extension = ".json";

    private readonly string _directory;
    private readonly QueueOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<FileOutbox> _logger;
    private readonly Lock _gate = new();
    private List<OutboxItem>? _index;

    public FileOutbox(AgentPaths paths, IOptions<AgentOptions> options, TimeProvider timeProvider, ILogger<FileOutbox> logger)
    {
        _directory = paths.QueueDirectory;
        _options = options.Value.Queue;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<bool> EnqueueAsync(OutboxItemKind kind, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
    {
        if (payload.Length > _options.MaxTotalBytes)
        {
            _logger.LogError("Refusing to queue {Kind} payload of {Bytes} bytes: larger than the queue budget.", kind, payload.Length);
            return false;
        }

        var item = new OutboxItem(Guid.NewGuid().ToString("N"), kind, _timeProvider.GetUtcNow(), payload.Length);
        Directory.CreateDirectory(_directory);
        await AtomicFile.WriteAllBytesAsync(PathOf(item), payload, cancellationToken).ConfigureAwait(false);

        lock (_gate)
        {
            var index = EnsureIndex();
            if (OutboxPolicy.IsCoalescing(kind))
            {
                var superseded = index.Where(i => i.Kind == kind).ToList();
                DeleteLocked(index, superseded);
                if (superseded.Count > 0)
                {
                    _logger.LogDebug("Replaced {Count} older queued {Kind} report(s) with the newest snapshot.", superseded.Count, kind);
                }
            }

            index.Add(item);
            PruneLocked(index);
        }

        _logger.LogDebug("Queued {Kind} payload ({Bytes} bytes).", kind, payload.Length);
        return true;
    }

    public IReadOnlyList<OutboxItem> Peek(int maxItems, OutboxItemKind? kind = null)
    {
        lock (_gate)
        {
            var index = EnsureIndex();
            PruneLocked(index);
            return OutboxPolicy.DeliveryOrder(index)
                .Where(i => kind is null || i.Kind == kind)
                .Take(Math.Max(0, maxItems))
                .ToArray();
        }
    }

    public async Task<byte[]?> ReadAsync(OutboxItem item, CancellationToken cancellationToken)
    {
        try
        {
            return await File.ReadAllBytesAsync(PathOf(item), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Queued item {ItemId} is unreadable and will be discarded: {Reason}", item.Id, ex.Message);
            Remove([item]);
            return null;
        }
    }

    public void Remove(IEnumerable<OutboxItem> items)
    {
        var list = items.ToList();
        lock (_gate)
        {
            DeleteLocked(EnsureIndex(), list);
        }
    }

    public OutboxStatistics GetStatistics()
    {
        lock (_gate)
        {
            var index = EnsureIndex();
            return new OutboxStatistics(
                index.Count,
                index.Sum(i => i.SizeBytes),
                index.Count == 0 ? null : index.Min(i => i.CreatedUtc));
        }
    }

    private void PruneLocked(List<OutboxItem> index)
    {
        var evictions = OutboxPolicy.SelectEvictions(index, _timeProvider.GetUtcNow(), _options);
        if (evictions.Count == 0)
        {
            return;
        }

        DeleteLocked(index, evictions);
        _logger.LogWarning(
            "Queue limits reached: discarded {Count} item(s) ({Telemetry} telemetry, {Inventory} inventory) to stay within retention/size limits.",
            evictions.Count,
            evictions.Count(e => e.Kind == OutboxItemKind.Telemetry),
            evictions.Count(e => e.Kind != OutboxItemKind.Telemetry));
    }

    private void DeleteLocked(List<OutboxItem> index, IReadOnlyCollection<OutboxItem> items)
    {
        foreach (var item in items)
        {
            AtomicFile.TryDelete(PathOf(item));
            index.RemoveAll(i => i.Id == item.Id);
        }
    }

    private List<OutboxItem> EnsureIndex()
    {
        if (_index is not null)
        {
            return _index;
        }

        var index = new List<OutboxItem>();
        if (Directory.Exists(_directory))
        {
            foreach (var file in Directory.EnumerateFiles(_directory))
            {
                var name = Path.GetFileName(file);
                if (name.EndsWith(AtomicFile.TempExtension, StringComparison.OrdinalIgnoreCase))
                {
                    AtomicFile.TryDelete(file); // Interrupted write.
                    continue;
                }

                if (TryParse(name, out var item, file))
                {
                    index.Add(item);
                }
                else
                {
                    _logger.LogWarning("Removing unrecognized file from queue directory: {File}", name);
                    AtomicFile.TryDelete(file);
                }
            }
        }

        _index = index;
        if (index.Count > 0)
        {
            _logger.LogInformation("Loaded {Count} queued item(s) from a previous run.", index.Count);
        }

        return index;
    }

    private string PathOf(OutboxItem item) =>
        Path.Combine(_directory, $"{item.CreatedUtc.UtcTicks:D19}-{item.Kind.ToString().ToLowerInvariant()}-{item.Id}{Extension}");

    private static bool TryParse(string fileName, out OutboxItem item, string fullPath)
    {
        item = null!;
        if (!fileName.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var parts = fileName[..^Extension.Length].Split('-');
        if (parts.Length != 3
            || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            || ticks <= 0 || ticks > DateTimeOffset.MaxValue.UtcTicks
            || !Enum.TryParse<OutboxItemKind>(parts[1], ignoreCase: true, out var kind)
            || !Guid.TryParseExact(parts[2], "N", out _))
        {
            return false;
        }

        item = new OutboxItem(parts[2], kind, new DateTimeOffset(ticks, TimeSpan.Zero), new FileInfo(fullPath).Length);
        return true;
    }
}
