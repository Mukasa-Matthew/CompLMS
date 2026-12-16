using LabMonitor.Core.Services;

namespace LabMonitor.Core.Management;

/// <summary>
/// Harmless, read-only task: collect hardware and software inventory now and queue both reports.
/// It uses the same collectors as the scheduled inventory and changes nothing on the computer.
/// </summary>
public sealed class RefreshInventoryHandler(InventoryCoordinator coordinator) : IManagementTaskHandler
{
    public ManagementTaskType Type => ManagementTaskType.RefreshInventory;

    public async Task<TaskOutcome> ExecuteAsync(TaskEnvelope task, Func<int, string, CancellationToken, Task> progress, CancellationToken cancellationToken)
    {
        await progress(10, "Collecting hardware inventory", cancellationToken).ConfigureAwait(false);
        var hardware = await coordinator.RunHardwareAsync(cancellationToken, force: true).ConfigureAwait(false);
        await progress(55, "Collecting software inventory", cancellationToken).ConfigureAwait(false);
        var software = await coordinator.RunSoftwareAsync(cancellationToken, force: true).ConfigureAwait(false);
        var detail = $"Hardware: {hardware.Outcome}; software: {software.Outcome}";
        return hardware.Outcome == InventoryRunOutcome.Submitted && software.Outcome == InventoryRunOutcome.Submitted
            ? new TaskOutcome(TaskOutcome.Succeeded, "InventoryQueued", detail)
            : new TaskOutcome(TaskOutcome.Failed, "InventoryIncomplete", detail);
    }
}
