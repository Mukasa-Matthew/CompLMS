using LabMonitor.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace LabMonitor.Server.Management;

/// <summary>
/// Atomic database transitions; deliberately not exposed to endpoints or an executor yet.
/// Ambiguous abandoned leases go to review, never back to the queue automatically.
/// </summary>
public sealed class TaskQueue(ServerDbContext db)
{
    public async Task<Guid?> TryLeaseAsync(Guid taskId, Guid deviceId, DateTimeOffset now,
        TimeSpan duration, CancellationToken ct)
    {
        if (taskId == Guid.Empty || deviceId == Guid.Empty || duration <= TimeSpan.Zero || duration > TimeSpan.FromMinutes(5))
            return null;
        var leaseId = Guid.NewGuid();
        var changed = await db.DeviceTasks.Where(t => t.Id == taskId && t.DeviceId == deviceId &&
                t.State == TaskStates.Queued && t.ExpiresAt > now)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.State, TaskStates.Leased)
                .SetProperty(t => t.LeaseId, leaseId).SetProperty(t => t.LeaseUntil, now.Add(duration))
                .SetProperty(t => t.UpdatedAt, now), ct);
        return changed == 1 ? leaseId : null;
    }

    public async Task<bool> AcknowledgeAsync(Guid taskId, Guid deviceId, Guid leaseId, DateTimeOffset now, CancellationToken ct)
    {
        if (leaseId == Guid.Empty) return false;
        return await db.DeviceTasks.Where(t => t.Id == taskId && t.DeviceId == deviceId &&
                t.LeaseId == leaseId && t.State == TaskStates.Leased && t.LeaseUntil > now && t.ExpiresAt > now)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.State, TaskStates.Running).SetProperty(t => t.UpdatedAt, now), ct) == 1;
    }

    public async Task<bool> FinishAsync(Guid taskId, Guid deviceId, Guid leaseId, bool succeeded, DateTimeOffset now, CancellationToken ct)
    {
        if (leaseId == Guid.Empty) return false;
        var terminalState = succeeded ? TaskStates.Succeeded : TaskStates.Failed;
        return await db.DeviceTasks.Where(t => t.Id == taskId && t.DeviceId == deviceId &&
                t.LeaseId == leaseId && t.State == TaskStates.Running && t.LeaseUntil > now)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.State, terminalState).SetProperty(t => t.UpdatedAt, now), ct) == 1;
    }

    public async Task<bool> CancelQueuedAsync(Guid taskId, DateTimeOffset now, CancellationToken ct) =>
        await db.DeviceTasks.Where(t => t.Id == taskId && t.State == TaskStates.Queued)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.State, TaskStates.Canceled).SetProperty(t => t.UpdatedAt, now), ct) == 1;

    public async Task<int> ExpireQueuedAsync(DateTimeOffset now, CancellationToken ct) =>
        await db.DeviceTasks.Where(t => t.State == TaskStates.Queued && t.ExpiresAt <= now)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.State, TaskStates.Expired).SetProperty(t => t.UpdatedAt, now), ct);

    public async Task<int> FlagAbandonedAsync(DateTimeOffset now, CancellationToken ct) =>
        await db.DeviceTasks.Where(t => (t.State == TaskStates.Leased || t.State == TaskStates.Running) && t.LeaseUntil <= now)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.State, TaskStates.NeedsReview).SetProperty(t => t.UpdatedAt, now), ct);
}
