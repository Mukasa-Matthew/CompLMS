using LabMonitor.Core.Collectors;
using LabMonitor.Core.Communication;
using LabMonitor.Core.Persistence;
using Microsoft.Extensions.Logging;

namespace LabMonitor.Core.Services;

/// <summary>
/// Builds and sends heartbeats. Heartbeats are never queued: a stale heartbeat has no value,
/// so a failed one is simply replaced by the next. While the server is in backoff the
/// heartbeat is skipped, so an outage never turns into a request storm.
/// </summary>
public sealed class HeartbeatService(
    IAgentApiClient apiClient,
    PayloadFactory payloads,
    AgentStatusTracker status,
    ISystemMetrics metrics,
    IOutbox outbox,
    ConnectionHealth health,
    ILogger<HeartbeatService> logger)
{
    public const int QueueBacklogThreshold = 100;

    /// <returns>Null when skipped because of backoff.</returns>
    public async Task<ApiResult?> SendAsync(CancellationToken cancellationToken)
    {
        if (!health.CanAttempt())
        {
            logger.LogDebug("Heartbeat skipped: server backoff active for another {Remaining}.", health.TimeUntilNextAttempt());
            return null;
        }

        var queue = outbox.GetStatistics();
        var snapshot = status.Snapshot(queue.Count, QueueBacklogThreshold);
        var request = payloads.CreateHeartbeat((long)metrics.GetUptime().TotalSeconds, snapshot, queue.Count, queue.OldestUtc);

        var result = await apiClient.SendHeartbeatAsync(request, cancellationToken).ConfigureAwait(false);
        switch (result.Outcome)
        {
            case ApiOutcome.Success:
                health.RecordSuccess();
                logger.LogDebug("Heartbeat sent. Status={Status} Queue={QueueCount}", request.Status, queue.Count);
                break;
            case ApiOutcome.NotConfigured:
                logger.LogDebug("Heartbeat not sent: ServerUrl is not configured.");
                break;
            case ApiOutcome.Rejected:
                logger.LogError("Server rejected heartbeat: {Detail}", result.Detail);
                break;
            default:
                health.RecordFailure(result);
                break;
        }

        return result;
    }
}
