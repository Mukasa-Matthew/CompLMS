using LabMonitor.Core.Configuration;
using LabMonitor.Core.Services;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LabMonitor.Agent.Workers;

/// <summary>Samples performance counters every TelemetryInterval and hands the sample to the dispatcher.</summary>
internal sealed class TelemetryWorker(
    PerformanceSampler sampler,
    PayloadFactory payloads,
    AgentStatusTracker status,
    OutboundDispatcher dispatcher,
    IOptions<AgentOptions> options,
    TimeProvider timeProvider,
    IHostApplicationLifetime lifetime,
    ILogger<TelemetryWorker> logger) : PeriodicWorker(timeProvider, lifetime, logger)
{
    protected override string Name => "Telemetry";

    protected override TimeSpan Interval => options.Value.TelemetryInterval;

    // A full interval first, so the first CPU value is an average over a whole interval.
    protected override TimeSpan InitialDelay { get; } = options.Value.TelemetryInterval + Jitter(options.Value.StartupJitter);

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        sampler.Prime();
        return base.StartAsync(cancellationToken);
    }

    protected override async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        var sample = sampler.Sample();
        status.RecordSample(sample);
        logger.LogDebug(
            "Telemetry sample: CPU={Cpu}% Memory={Memory}% Uptime={Uptime}s",
            sample.CpuPercent,
            sample.MemoryUsagePercent,
            sample.UptimeSeconds);

        await dispatcher.SubmitTelemetryAsync(payloads.CreateTelemetry([sample]), cancellationToken).ConfigureAwait(false);
    }
}
