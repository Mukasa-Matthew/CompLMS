using LabMonitor.Core.Configuration;
using LabMonitor.Core.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using LabMonitor.Core.Identity;

namespace LabMonitor.Core.Inventory;

/// <summary>
/// The last inventory the server acknowledged. Changes are always computed against this,
/// so a queued report that is replaced by a newer one before delivery loses nothing.
/// </summary>
public sealed record InventoryBaseline<TProfile>(
    Guid InstallationId,
    string Fingerprint,
    DateTimeOffset DeliveredAtUtc,
    TProfile Profile,
    string? ServerUrl = null,
    string? DeviceId = null);

public interface IInventoryBaselineStore
{
    Task<InventoryBaseline<HardwareProfile>?> LoadHardwareAsync(CancellationToken cancellationToken);

    Task<InventoryBaseline<SoftwareProfile>?> LoadSoftwareAsync(CancellationToken cancellationToken);

    Task SaveHardwareAsync(InventoryBaseline<HardwareProfile> baseline, CancellationToken cancellationToken);

    Task SaveSoftwareAsync(InventoryBaseline<SoftwareProfile> baseline, CancellationToken cancellationToken);
}

/// <summary>Advances the baseline when the server acknowledges an inventory report.</summary>
public sealed class InventoryBaselineUpdater(
    IInventoryBaselineStore store,
    AgentRuntimeInfo runtime,
    IOptions<AgentOptions> options,
    IAgentIdentityProvider identity,
    TimeProvider timeProvider,
    ILogger<InventoryBaselineUpdater> logger) : Services.IInventoryDeliveryListener
{
    public async Task OnInventoryDeliveredAsync(InventoryReport report, CancellationToken cancellationToken)
    {
        if (runtime.NoSend)
        {
            // Nothing reached a server; keep the baseline so real delivery later is complete.
            return;
        }

        var now = timeProvider.GetUtcNow();
        if (report.Section == InventorySection.Hardware && report.Hardware is not null)
        {
            var existing = await store.LoadHardwareAsync(cancellationToken).ConfigureAwait(false);
            var fallback = existing?.InstallationId == report.InstallationId
                && existing.ServerUrl == options.Value.ServerUrl?.TrimEnd('/')
                && existing.DeviceId == identity.Current.DeviceId ? existing.Profile : null;
            var profile = InventoryProjection.WithFallback(InventoryProjection.ToProfile(report.Hardware), fallback);
            await store.SaveHardwareAsync(
                new InventoryBaseline<HardwareProfile>(report.InstallationId, InventoryFingerprint.Compute(profile), now, profile,
                    options.Value.ServerUrl?.TrimEnd('/'), identity.Current.DeviceId),
                cancellationToken).ConfigureAwait(false);
        }
        else if (report.Section == InventorySection.Software && report.Software is not null)
        {
            var profile = InventoryProjection.ToProfile(report.Software);
            await store.SaveSoftwareAsync(
                new InventoryBaseline<SoftwareProfile>(report.InstallationId, InventoryFingerprint.Compute(profile), now, profile,
                    options.Value.ServerUrl?.TrimEnd('/'), identity.Current.DeviceId),
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            return;
        }

        logger.LogDebug("{Section} inventory baseline advanced to the delivered report {ReportId}.", report.Section, report.ReportId);
    }
}
