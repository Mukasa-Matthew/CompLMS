using LabMonitor.Core.Configuration;
using LabMonitor.Core.Services;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LabMonitor.Agent.Workers;

internal sealed class HeartbeatWorker(
    HeartbeatService heartbeat,
    IOptions<AgentOptions> options,
    TimeProvider timeProvider,
    IHostApplicationLifetime lifetime,
    ILogger<HeartbeatWorker> logger) : PeriodicWorker(timeProvider, lifetime, logger)
{
    protected override string Name => "Heartbeat";

    protected override TimeSpan Interval => options.Value.HeartbeatInterval;

    protected override TimeSpan InitialDelay { get; } = Jitter(options.Value.StartupJitter);

    protected override async Task RunOnceAsync(CancellationToken cancellationToken) =>
        await heartbeat.SendAsync(cancellationToken).ConfigureAwait(false);
}
