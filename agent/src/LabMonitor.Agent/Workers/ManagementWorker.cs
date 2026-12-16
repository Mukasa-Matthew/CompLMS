using LabMonitor.Core.Configuration;
using LabMonitor.Core.Management;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LabMonitor.Agent.Workers;

/// <summary>
/// Polls for remote management tasks. When management is disabled (the default) each cycle
/// returns immediately without contacting the server.
/// </summary>
internal sealed class ManagementWorker(
    ManagementTaskProcessor processor,
    IOptions<ManagementOptions> management,
    IOptions<AgentOptions> options,
    TimeProvider timeProvider,
    IHostApplicationLifetime lifetime,
    ILogger<ManagementWorker> logger) : PeriodicWorker(timeProvider, lifetime, logger)
{
    protected override string Name => "Management";

    protected override TimeSpan Interval =>
        TimeSpan.FromSeconds(Math.Clamp(management.Value.PollInterval.TotalSeconds, 15, 3600));

    protected override TimeSpan InitialDelay { get; } = TimeSpan.FromSeconds(30) + Jitter(options.Value.StartupJitter);

    protected override async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        var outcome = await processor.RunOnceAsync(cancellationToken).ConfigureAwait(false);
        if (outcome is ManagementCycleOutcome.Misconfigured)
        {
            logger.LogWarning("Management is enabled but misconfigured (trusted keys or allowed task types); polling is skipped.");
        }
    }
}
