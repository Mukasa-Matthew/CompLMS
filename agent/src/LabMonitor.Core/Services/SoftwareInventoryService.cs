using System.Diagnostics;
using LabMonitor.Core.Collectors;
using LabMonitor.Core.Models;
using Microsoft.Extensions.Logging;

namespace LabMonitor.Core.Services;

public sealed record SoftwareCollectionResult(SoftwareInventory? Inventory, IReadOnlyList<CollectionIssue> Issues, DateTimeOffset CollectedAtUtc);

public sealed class SoftwareInventoryService(
    ICollector<SoftwareInventory> collector,
    TimeProvider timeProvider,
    ILogger<SoftwareInventoryService> logger)
{
    public async Task<SoftwareCollectionResult> CollectAsync(CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var context = new CollectionContext();
        var collectedAt = timeProvider.GetUtcNow();

        SoftwareInventory? inventory = null;
        try
        {
            inventory = await collector.CollectAsync(context, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (PlatformNotSupportedException ex)
        {
            logger.LogWarning("Software inventory unavailable: {Reason}", ex.Message);
            context.ReportIssue(collector.Component, ex.Message);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Software inventory collection failed.");
            context.ReportIssue(collector.Component, $"{ex.GetType().Name}: {ex.Message}");
        }

        logger.LogInformation(
            "Software inventory collected in {ElapsedMs} ms: {ApplicationCount} application(s), {IssueCount} issue(s).",
            stopwatch.ElapsedMilliseconds,
            inventory?.Applications.Count ?? 0,
            context.Issues.Count);

        return new SoftwareCollectionResult(inventory, context.Issues, collectedAt);
    }
}
