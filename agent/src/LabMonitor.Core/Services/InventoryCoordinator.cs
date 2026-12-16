using LabMonitor.Core.Configuration;
using LabMonitor.Core.Contracts;
using LabMonitor.Core.Identity;
using LabMonitor.Core.Inventory;
using LabMonitor.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LabMonitor.Core.Services;

public enum InventoryRunOutcome
{
    Submitted,
    Unchanged,
    CollectionFailed,
}

public sealed record InventoryRunResult(InventoryRunOutcome Outcome, string? Fingerprint, IReadOnlyList<InventoryChange> Changes);

/// <summary>
/// One inventory cycle: collect, compare with the last delivered baseline, and submit a
/// report when this is the first one, something changed, or the periodic refresh is due.
/// </summary>
public sealed class InventoryCoordinator(
    HardwareInventoryService hardware,
    SoftwareInventoryService software,
    IInventoryBaselineStore baselines,
    PayloadFactory payloads,
    OutboundDispatcher dispatcher,
    AgentStatusTracker status,
    IAgentIdentityProvider identity,
    IOptions<AgentOptions> options,
    TimeProvider timeProvider,
    ILogger<InventoryCoordinator> logger)
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<InventorySection, bool> _submittedThisRun = new();

    // A requested refresh can overlap a scheduled run. Runs of one section must not interleave:
    // both would diff against the same delivered baseline and report the same change twice.
    private readonly SemaphoreSlim _hardwareRun = new(1, 1);
    private readonly SemaphoreSlim _softwareRun = new(1, 1);

    /// <param name="force">Send even when unchanged (an administrator-requested refresh).</param>
    public async Task<InventoryRunResult> RunHardwareAsync(CancellationToken cancellationToken, bool force = false)
    {
        await _hardwareRun.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await RunHardwareCoreAsync(force, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _hardwareRun.Release();
        }
    }

    /// <param name="force">Send even when unchanged (an administrator-requested refresh).</param>
    public async Task<InventoryRunResult> RunSoftwareAsync(CancellationToken cancellationToken, bool force = false)
    {
        await _softwareRun.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await RunSoftwareCoreAsync(force, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _softwareRun.Release();
        }
    }

    private async Task<InventoryRunResult> RunHardwareCoreAsync(bool force, CancellationToken cancellationToken)
    {
        var result = await hardware.CollectAsync(cancellationToken).ConfigureAwait(false);
        var baseline = Current(await baselines.LoadHardwareAsync(cancellationToken).ConfigureAwait(false));

        var profile = InventoryProjection.WithFallback(InventoryProjection.ToProfile(result.Inventory), baseline?.Profile);
        var fingerprint = InventoryFingerprint.Compute(profile);
        status.RecordHardware(fingerprint, result.Issues.Count);

        var changes = InventoryDiffer.Compare(baseline?.Profile, profile);
        if (!force && !ShouldSend(InventorySection.Hardware, baseline?.Fingerprint, baseline?.DeliveredAtUtc, fingerprint))
        {
            return new InventoryRunResult(InventoryRunOutcome.Unchanged, fingerprint, changes);
        }

        var report = payloads.CreateInventory(
            InventorySection.Hardware, result.CollectedAtUtc, fingerprint, baseline?.Fingerprint, result.Inventory, null, changes, result.Issues);
        await SubmitAsync(report, cancellationToken).ConfigureAwait(false);
        _submittedThisRun.TryAdd(InventorySection.Hardware, true);
        return new InventoryRunResult(InventoryRunOutcome.Submitted, fingerprint, changes);
    }

    private async Task<InventoryRunResult> RunSoftwareCoreAsync(bool force, CancellationToken cancellationToken)
    {
        var result = await software.CollectAsync(cancellationToken).ConfigureAwait(false);
        if (result.Inventory is null)
        {
            // Nothing trustworthy to compare; an empty list would look like "everything removed".
            status.RecordSoftware(null, result.Issues.Count);
            logger.LogWarning("Software inventory could not be collected; nothing was sent this cycle.");
            return new InventoryRunResult(InventoryRunOutcome.CollectionFailed, null, []);
        }

        var baseline = Current(await baselines.LoadSoftwareAsync(cancellationToken).ConfigureAwait(false));
        var profile = InventoryProjection.ToProfile(result.Inventory);
        var fingerprint = InventoryFingerprint.Compute(profile);
        status.RecordSoftware(fingerprint, result.Issues.Count);

        var changes = InventoryDiffer.Compare(baseline?.Profile, profile);
        if (!force && !ShouldSend(InventorySection.Software, baseline?.Fingerprint, baseline?.DeliveredAtUtc, fingerprint))
        {
            return new InventoryRunResult(InventoryRunOutcome.Unchanged, fingerprint, changes);
        }

        var report = payloads.CreateInventory(
            InventorySection.Software, result.CollectedAtUtc, fingerprint, baseline?.Fingerprint, null, result.Inventory, changes, result.Issues);
        await SubmitAsync(report, cancellationToken).ConfigureAwait(false);
        _submittedThisRun.TryAdd(InventorySection.Software, true);
        return new InventoryRunResult(InventoryRunOutcome.Submitted, fingerprint, changes);
    }

    private InventoryBaseline<T>? Current<T>(InventoryBaseline<T>? baseline)
    {
        if (baseline is not null && (baseline.InstallationId != identity.Current.InstallationId
            || baseline.ServerUrl is null
            || baseline.ServerUrl != options.Value.ServerUrl?.TrimEnd('/')
            || baseline.DeviceId != identity.Current.DeviceId))
        {
            logger.LogInformation("Ignoring inventory baseline from a previous installation, server, or enrollment; a full report will be sent.");
            return null;
        }

        return baseline;
    }

    private bool ShouldSend(InventorySection section, string? baselineFingerprint, DateTimeOffset? deliveredAt, string fingerprint)
    {
        // Reconcile on every service start, including server database replacement and
        // enrollment that happens concurrently with the initial inventory collection.
        if (!_submittedThisRun.ContainsKey(section))
        {
            return true;
        }
        if (baselineFingerprint is null)
        {
            logger.LogInformation("{Section} inventory: no delivered baseline yet; sending full report.", section);
            return true;
        }

        if (!string.Equals(baselineFingerprint, fingerprint, StringComparison.Ordinal))
        {
            return true;
        }

        var age = timeProvider.GetUtcNow() - deliveredAt!.Value;
        if (age >= options.Value.InventoryResendInterval)
        {
            logger.LogDebug("{Section} inventory unchanged; sending periodic refresh (last delivered {Age} ago).", section, age);
            return true;
        }

        logger.LogDebug("{Section} inventory unchanged since last delivery; not resent.", section);
        return false;
    }

    private async Task SubmitAsync(InventoryReport report, CancellationToken cancellationToken)
    {
        if (report.Changes.Count > 0)
        {
            logger.LogInformation(
                "{Section} inventory changed ({Count} change(s)): {Summaries}",
                report.Section,
                report.Changes.Count,
                string.Join("; ", report.Changes.Take(10).Select(c => c.Summary)) + (report.Changes.Count > 10 ? "; ..." : ""));
        }

        await dispatcher.SubmitInventoryAsync(report, cancellationToken).ConfigureAwait(false);
    }
}
