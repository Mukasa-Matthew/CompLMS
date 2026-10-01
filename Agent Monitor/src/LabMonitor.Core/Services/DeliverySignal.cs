namespace LabMonitor.Core.Services;

/// <summary>Auto-reset signal that wakes the delivery worker early (new queued data, connectivity restored).</summary>
public sealed class DeliverySignal : IDisposable
{
    private readonly SemaphoreSlim _semaphore = new(0, 1);

    public void Set()
    {
        try
        {
            if (_semaphore.CurrentCount == 0)
            {
                _semaphore.Release();
            }
        }
        catch (SemaphoreFullException)
        {
            // Already signalled.
        }
    }

    /// <returns>True when signalled, false on timeout.</returns>
    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken cancellationToken) =>
        _semaphore.WaitAsync(timeout, cancellationToken);

    public void Dispose() => _semaphore.Dispose();
}

/// <summary>Notified after the server acknowledged an inventory report (used to advance change-detection baselines).</summary>
public interface IInventoryDeliveryListener
{
    Task OnInventoryDeliveredAsync(Contracts.InventoryReport report, CancellationToken cancellationToken);
}
