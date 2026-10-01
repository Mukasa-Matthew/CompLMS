using LabMonitor.Core.Collectors;
using LabMonitor.Core.Communication;
using Microsoft.Extensions.Logging;

namespace LabMonitor.Core.Services;

/// <summary>
/// Builds and sends heartbeats. Heartbeats are never queued: a stale heartbeat has no value,
/// so a failed one is simply replaced by the next.
/// </summary>
public sealed class HeartbeatService(
    IAgentApiClient apiClient,
    PayloadFactory payloads,
    AgentStatusTracker status,
    ISystemMetrics metrics,
    ILogger<HeartbeatService> logger)
{
    public const int QueueBacklogThreshold = 100;

    public async Task<ApiResult> SendAsync(CancellationToken cancellationToken)
    {
        var snapshot = status.Snapshot(pendingQueueItems: 0, QueueBacklogThreshold);
        var request = payloads.CreateHeartbeat((long)metrics.GetUptime().TotalSeconds, snapshot, 0, null);

        var result = await apiClient.SendHeartbeatAsync(request, cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            logger.LogDebug("Heartbeat sent. Status={Status}", request.Status);
        }
        else
        {
            logger.LogWarning("Heartbeat not delivered: {Outcome} {Detail}", result.Outcome, result.Detail);
        }

        return result;
    }
}
