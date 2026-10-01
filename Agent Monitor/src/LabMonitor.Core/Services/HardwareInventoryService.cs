using System.Diagnostics;
using LabMonitor.Core.Collectors;
using LabMonitor.Core.Models;
using Microsoft.Extensions.Logging;

namespace LabMonitor.Core.Services;

public sealed record HardwareCollectionResult(HardwareInventory Inventory, IReadOnlyList<CollectionIssue> Issues, DateTimeOffset CollectedAtUtc);

/// <summary>
/// Runs every hardware collector. A failing collector yields a null section plus an
/// issue; it never aborts the whole inventory or the agent.
/// </summary>
public sealed class HardwareInventoryService(
    ICollector<ComputerInfo> computer,
    ICollector<OperatingSystemInfo> operatingSystem,
    ICollector<ProcessorInfo> processor,
    ICollector<MemoryInfo> memory,
    ICollector<StorageInfo> storage,
    ICollector<NetworkInfo> network,
    TimeProvider timeProvider,
    ILogger<HardwareInventoryService> logger)
{
    public async Task<HardwareCollectionResult> CollectAsync(CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var context = new CollectionContext();
        var collectedAt = timeProvider.GetUtcNow();

        // Sequential on purpose: keeps peak CPU/WMI load low on older lab machines.
        var inventory = new HardwareInventory
        {
            Computer = await RunAsync(computer, context, cancellationToken).ConfigureAwait(false),
            OperatingSystem = await RunAsync(operatingSystem, context, cancellationToken).ConfigureAwait(false),
            Processor = await RunAsync(processor, context, cancellationToken).ConfigureAwait(false),
            Memory = await RunAsync(memory, context, cancellationToken).ConfigureAwait(false),
            Storage = await RunAsync(storage, context, cancellationToken).ConfigureAwait(false),
            Network = await RunAsync(network, context, cancellationToken).ConfigureAwait(false),
        };

        var issues = context.Issues;
        logger.LogInformation(
            "Hardware inventory collected in {ElapsedMs} ms with {IssueCount} issue(s).",
            stopwatch.ElapsedMilliseconds,
            issues.Count);
        foreach (var issue in issues)
        {
            logger.LogDebug("Collection issue in {Component}: {Message}", issue.Component, issue.Message);
        }

        return new HardwareCollectionResult(inventory, issues, collectedAt);
    }

    private async Task<T?> RunAsync<T>(ICollector<T> collector, CollectionContext context, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            return await collector.CollectAsync(context, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Collector {Component} failed; section reported as unavailable.", collector.Component);
            context.ReportIssue(collector.Component, $"{ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }
}
