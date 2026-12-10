using LabMonitor.Core.Configuration;
using LabMonitor.Core.Services;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LabMonitor.Agent.Workers;

/// <summary>Hardware inventory every HardwareInventoryInterval (default 6 h), first run shortly after start.</summary>
internal sealed class HardwareInventoryWorker(
    InventoryCoordinator coordinator,
    IOptions<AgentOptions> options,
    TimeProvider timeProvider,
    IHostApplicationLifetime lifetime,
    ILogger<HardwareInventoryWorker> logger) : PeriodicWorker(timeProvider, lifetime, logger)
{
    protected override string Name => "Hardware inventory";

    protected override TimeSpan Interval => options.Value.HardwareInventoryInterval;

    protected override TimeSpan InitialDelay { get; } = TimeSpan.FromSeconds(5) + Jitter(options.Value.StartupJitter);

    protected override async Task RunOnceAsync(CancellationToken cancellationToken) =>
        await coordinator.RunHardwareAsync(cancellationToken).ConfigureAwait(false);
}

/// <summary>Software inventory every SoftwareInventoryInterval; offset from hardware so collectors never overlap at startup.</summary>
internal sealed class SoftwareInventoryWorker(
    InventoryCoordinator coordinator,
    SoftwareScanPolicy policy,
    IOptions<AgentOptions> options,
    TimeProvider timeProvider,
    IHostApplicationLifetime lifetime,
    ILogger<SoftwareInventoryWorker> logger) : PeriodicWorker(timeProvider, lifetime, logger)
{
    protected override string Name => "Software inventory";

    protected override TimeSpan Interval => policy.Interval;

    protected override async Task<bool> WaitForNextAsync(PeriodicTimer timer, CancellationToken token)
    {
        var start = TimeProvider.GetTimestamp();
        while (Interval - TimeProvider.GetElapsedTime(start) is var remaining && remaining > TimeSpan.Zero)
            await Task.Delay(remaining < TimeSpan.FromMinutes(1) ? remaining : TimeSpan.FromMinutes(1), TimeProvider, token);
        return true;
    }

    protected override TimeSpan InitialDelay { get; } = TimeSpan.FromSeconds(20) + Jitter(options.Value.StartupJitter);

    protected override async Task RunOnceAsync(CancellationToken cancellationToken) =>
        await coordinator.RunSoftwareAsync(cancellationToken).ConfigureAwait(false);
}
