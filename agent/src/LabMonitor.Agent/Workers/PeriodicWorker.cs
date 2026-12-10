using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LabMonitor.Agent.Workers;

/// <summary>
/// Runs <see cref="RunOnceAsync"/> immediately after <see cref="InitialDelay"/> and then on a
/// <see cref="PeriodicTimer"/>. A failing iteration is logged and retried next interval;
/// only a bug outside the loop stops the host, with a non-zero exit code so SCM recovery applies.
/// </summary>
internal abstract class PeriodicWorker(TimeProvider timeProvider, IHostApplicationLifetime lifetime, ILogger logger)
    : BackgroundService
{
    protected abstract string Name { get; }

    protected abstract TimeSpan Interval { get; }

    protected virtual TimeSpan InitialDelay => TimeSpan.Zero;

    protected TimeProvider TimeProvider => timeProvider;

    protected abstract Task RunOnceAsync(CancellationToken cancellationToken);
    protected virtual Task<bool> WaitForNextAsync(PeriodicTimer timer, CancellationToken token) =>
        timer.WaitForNextTickAsync(token).AsTask();

    protected sealed override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var initialDelay = InitialDelay;
            logger.LogDebug("{Worker} starting: first run in {InitialDelay}, then every {Interval}.", Name, initialDelay, Interval);
            await Task.Delay(initialDelay, timeProvider, stoppingToken).ConfigureAwait(false);

            using var timer = new PeriodicTimer(Interval, timeProvider);
            do
            {
                try
                {
                    await RunOnceAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "{Worker} iteration failed; retrying at the next interval.", Name);
                }
            }
            while (await WaitForNextAsync(timer, stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        catch (Exception ex)
        {
            logger.LogCritical(ex, "{Worker} stopped unexpectedly; stopping the agent so the service can be recovered.", Name);
            Environment.ExitCode = ExitCodes.Fatal;
            lifetime.StopApplication();
        }
    }

    /// <summary>Random delay in [0, max) so hundreds of PCs powered on together do not synchronize.</summary>
    protected static TimeSpan Jitter(TimeSpan max) =>
        max <= TimeSpan.Zero ? TimeSpan.Zero : TimeSpan.FromMilliseconds(Random.Shared.NextDouble() * max.TotalMilliseconds);
}
