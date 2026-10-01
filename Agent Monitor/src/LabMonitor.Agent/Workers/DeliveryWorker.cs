using LabMonitor.Core.Communication;
using LabMonitor.Core.Configuration;
using LabMonitor.Core.Persistence;
using LabMonitor.Core.Services;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LabMonitor.Agent.Workers;

/// <summary>
/// Drains the outbox. Sleeps until the backoff window ends, new data is queued, or
/// connectivity is restored (signalled) — no polling loop.
/// </summary>
internal sealed class DeliveryWorker(
    OutboundDispatcher dispatcher,
    IOutbox outbox,
    ConnectionHealth health,
    DeliverySignal signal,
    IOptions<AgentOptions> options,
    TimeProvider timeProvider,
    IHostApplicationLifetime lifetime,
    ILogger<DeliveryWorker> logger) : BackgroundService
{
    internal static readonly TimeSpan IdleWait = TimeSpan.FromMinutes(5);
    internal static readonly TimeSpan MinimumWait = TimeSpan.FromSeconds(1);

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        health.Restored += signal.Set;
        return base.StartAsync(cancellationToken);
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        health.Restored -= signal.Set;
        return base.StopAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var jitter = options.Value.StartupJitter;
            await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.NextDouble() * jitter.TotalMilliseconds), timeProvider, stoppingToken)
                .ConfigureAwait(false);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await dispatcher.FlushAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Queue delivery failed unexpectedly; will retry.");
                }

                await signal.WaitAsync(NextWait(), stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown. Undelivered items stay on disk for the next start.
        }
        catch (Exception ex)
        {
            logger.LogCritical(ex, "Delivery worker stopped unexpectedly; stopping the agent so the service can be recovered.");
            Environment.ExitCode = ExitCodes.Fatal;
            lifetime.StopApplication();
        }
    }

    private TimeSpan NextWait()
    {
        if (outbox.GetStatistics().Count == 0)
        {
            return IdleWait;
        }

        var untilAttempt = health.TimeUntilNextAttempt();
        if (untilAttempt == TimeSpan.Zero)
        {
            // Items remain but sending stopped for a non-backoff reason (e.g. no ServerUrl).
            return IdleWait;
        }

        return untilAttempt < MinimumWait ? MinimumWait : untilAttempt > IdleWait ? IdleWait : untilAttempt;
    }
}
