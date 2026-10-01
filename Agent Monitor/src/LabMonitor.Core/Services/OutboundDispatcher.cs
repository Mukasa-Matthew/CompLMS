using System.Text.Json;
using LabMonitor.Core.Communication;
using LabMonitor.Core.Configuration;
using LabMonitor.Core.Contracts;
using LabMonitor.Core.Persistence;
using LabMonitor.Core.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LabMonitor.Core.Services;

/// <summary>
/// "Send or spool": inventory and telemetry are sent directly when the server is reachable
/// and nothing is waiting; otherwise they go to the bounded outbox and are delivered in
/// order once connectivity returns. Rejected payloads are dropped (retrying cannot help).
/// </summary>
public sealed class OutboundDispatcher(
    IAgentApiClient apiClient,
    IOutbox outbox,
    ConnectionHealth health,
    DeliverySignal signal,
    IEnumerable<IInventoryDeliveryListener> listeners,
    IOptions<AgentOptions> options,
    ILogger<OutboundDispatcher> logger)
{
    private readonly IInventoryDeliveryListener[] _listeners = [.. listeners];
    private readonly SemaphoreSlim _flushGate = new(1, 1);

    public Task SubmitTelemetryAsync(TelemetryReport report, CancellationToken cancellationToken) =>
        SubmitAsync(
            OutboxItemKind.Telemetry,
            report,
            ct => apiClient.SendTelemetryAsync(report, ct),
            _ => Task.CompletedTask,
            cancellationToken);

    public Task SubmitInventoryAsync(InventoryReport report, CancellationToken cancellationToken) =>
        SubmitAsync(
            report.Section == InventorySection.Hardware ? OutboxItemKind.HardwareInventory : OutboxItemKind.SoftwareInventory,
            report,
            ct => apiClient.SendInventoryAsync(report, ct),
            ct => NotifyDeliveredAsync(report, ct),
            cancellationToken);

    /// <summary>Delivers queued items in priority order until the queue is empty or a send fails.</summary>
    /// <returns>True when the queue is empty afterwards.</returns>
    public async Task<bool> FlushAsync(CancellationToken cancellationToken)
    {
        await _flushGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            while (true)
            {
                var next = outbox.Peek(1).FirstOrDefault();
                if (next is null)
                {
                    return true;
                }

                if (!health.CanAttempt())
                {
                    return false;
                }

                var delivered = next.Kind == OutboxItemKind.Telemetry
                    ? await FlushTelemetryBatchAsync(cancellationToken).ConfigureAwait(false)
                    : await FlushInventoryAsync(next, cancellationToken).ConfigureAwait(false);

                if (!delivered)
                {
                    return false;
                }
            }
        }
        finally
        {
            _flushGate.Release();
        }
    }

    private async Task SubmitAsync<T>(
        OutboxItemKind kind,
        T payload,
        Func<CancellationToken, Task<ApiResult>> send,
        Func<CancellationToken, Task> onDelivered,
        CancellationToken cancellationToken)
    {
        if (outbox.GetStatistics().Count == 0 && health.CanAttempt())
        {
            var result = await send(cancellationToken).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                health.RecordSuccess();
                await onDelivered(cancellationToken).ConfigureAwait(false);
                logger.LogDebug("{Kind} delivered.", kind);
                return;
            }

            if (result.Outcome == ApiOutcome.Rejected)
            {
                logger.LogError("Server rejected {Kind} payload permanently ({Detail}); it was discarded.", kind, result.Detail);
                return;
            }

            health.RecordFailure(result);
        }

        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, AgentJson.Options);
        await outbox.EnqueueAsync(kind, bytes, cancellationToken).ConfigureAwait(false);
        signal.Set();
    }

    private async Task<bool> FlushInventoryAsync(OutboxItem item, CancellationToken cancellationToken)
    {
        var report = await ReadAsync<InventoryReport>(item, cancellationToken).ConfigureAwait(false);
        if (report is null)
        {
            return true; // Unreadable item was removed; continue with the next one.
        }

        var result = await apiClient.SendInventoryAsync(report, cancellationToken).ConfigureAwait(false);
        if (!HandleResult(result, [item], item.Kind))
        {
            return false;
        }

        if (result.IsSuccess)
        {
            await NotifyDeliveredAsync(report, cancellationToken).ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>Merges up to MaxTelemetryBatchSize queued telemetry reports into a single upload.</summary>
    private async Task<bool> FlushTelemetryBatchAsync(CancellationToken cancellationToken)
    {
        var items = outbox.Peek(options.Value.Queue.MaxTelemetryBatchSize, OutboxItemKind.Telemetry);
        var reports = new List<TelemetryReport>(items.Count);
        var readable = new List<OutboxItem>(items.Count);
        foreach (var item in items)
        {
            var report = await ReadAsync<TelemetryReport>(item, cancellationToken).ConfigureAwait(false);
            if (report is not null)
            {
                reports.Add(report);
                readable.Add(item);
            }
        }

        if (reports.Count == 0)
        {
            return true;
        }

        var merged = reports[0] with
        {
            ReportId = reports.Count == 1 ? reports[0].ReportId : Guid.NewGuid(),
            Samples = [.. reports.SelectMany(r => r.Samples).OrderBy(s => s.TimestampUtc)],
        };

        var result = await apiClient.SendTelemetryAsync(merged, cancellationToken).ConfigureAwait(false);
        var proceed = HandleResult(result, readable, OutboxItemKind.Telemetry);
        if (result.IsSuccess && reports.Count > 1)
        {
            logger.LogInformation("Delivered {SampleCount} queued telemetry sample(s) in one batch.", merged.Samples.Count);
        }

        return proceed;
    }

    /// <returns>False when delivery should stop for now.</returns>
    private bool HandleResult(ApiResult result, IReadOnlyCollection<OutboxItem> items, OutboxItemKind kind)
    {
        if (result.IsSuccess)
        {
            health.RecordSuccess();
            outbox.Remove(items);
            return true;
        }

        if (result.Outcome == ApiOutcome.Rejected)
        {
            logger.LogError("Server rejected queued {Kind} payload permanently ({Detail}); {Count} item(s) discarded.", kind, result.Detail, items.Count);
            outbox.Remove(items);
            return true;
        }

        health.RecordFailure(result);
        return false;
    }

    private async Task<T?> ReadAsync<T>(OutboxItem item, CancellationToken cancellationToken)
        where T : class
    {
        var bytes = await outbox.ReadAsync(item, cancellationToken).ConfigureAwait(false);
        if (bytes is null)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(bytes, AgentJson.Options)
                   ?? throw new JsonException("Empty payload");
        }
        catch (JsonException ex)
        {
            logger.LogWarning("Discarding corrupt queued {Kind} item {ItemId}: {Reason}", item.Kind, item.Id, ex.Message);
            outbox.Remove([item]);
            return null;
        }
    }

    private async Task NotifyDeliveredAsync(InventoryReport report, CancellationToken cancellationToken)
    {
        foreach (var listener in _listeners)
        {
            try
            {
                await listener.OnInventoryDeliveredAsync(report, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Post-delivery processing failed for {Section} inventory.", report.Section);
            }
        }
    }
}
