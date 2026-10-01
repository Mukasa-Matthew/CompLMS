using LabMonitor.Core.Communication;
using LabMonitor.Core.Configuration;
using LabMonitor.Core.Persistence;
using LabMonitor.Core.Services;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LabMonitor.Agent.Workers;

/// <summary>
/// Maintains <c>state\agent-status.json</c>: written at start, refreshed every minute when
/// something changed, and marked as a clean stop on shutdown.
/// </summary>
internal sealed class StatusFileWorker(
    ILocalAgentStatusStore store,
    AgentRuntimeInfo runtime,
    ConnectionHealth health,
    IOutbox outbox,
    AgentStatusTracker status,
    TimeProvider timeProvider,
    ILogger<StatusFileWorker> logger) : BackgroundService
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(1);
    private LocalAgentStatus? _lastWritten;

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await WriteAsync(AgentRunState.Running, cancellationToken).ConfigureAwait(false);
        await base.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        await WriteAsync(AgentRunState.Stopped, CancellationToken.None).ConfigureAwait(false);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(RefreshInterval, timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await WriteAsync(AgentRunState.Running, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task WriteAsync(AgentRunState state, CancellationToken cancellationToken)
    {
        var queue = outbox.GetStatistics();
        var snapshot = status.Snapshot(queue.Count, HeartbeatService.QueueBacklogThreshold);
        var now = timeProvider.GetUtcNow();
        var current = new LocalAgentStatus
        {
            State = state,
            AgentVersion = runtime.AgentVersion,
            ProcessId = Environment.ProcessId,
            Environment = runtime.Environment,
            StartedAtUtc = runtime.StartedAtUtc,
            UpdatedAtUtc = now,
            StoppedAtUtc = state == AgentRunState.Stopped ? now : null,
            CleanShutdown = state == AgentRunState.Stopped,
            LastSuccessfulContactUtc = health.LastSuccessUtc,
            ConsecutiveFailures = health.ConsecutiveFailures,
            PendingQueueItems = queue.Count,
            Status = snapshot.Status.ToString(),
            StatusReasons = snapshot.Reasons,
        };

        if (state == AgentRunState.Running && _lastWritten is { } last && Equivalent(last, current))
        {
            return;
        }

        try
        {
            await store.WriteAsync(current, cancellationToken).ConfigureAwait(false);
            _lastWritten = current;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Could not write local agent status file: {Reason}", ex.Message);
        }
    }

    private static bool Equivalent(LocalAgentStatus a, LocalAgentStatus b) =>
        a.State == b.State
        && a.LastSuccessfulContactUtc == b.LastSuccessfulContactUtc
        && a.ConsecutiveFailures == b.ConsecutiveFailures
        && a.PendingQueueItems == b.PendingQueueItems
        && a.Status == b.Status
        && a.StatusReasons.SequenceEqual(b.StatusReasons);
}
