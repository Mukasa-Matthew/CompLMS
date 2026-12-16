using LabMonitor.Server.Management;
using LabMonitor.Server.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace LabMonitor.Server.Tests;

public sealed class TaskQueueTests
{
    [Fact]
    public async Task Leases_are_device_bound_atomic_expiring_and_never_automatically_retried()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await LabMonitorTestServer.StartAsync();
        var (device, _) = await server.EnrollDeviceAsync(Guid.NewGuid());
        var now = server.Clock.GetUtcNow();
        var id = Guid.NewGuid();
        await server.WithDbAsync(async db =>
        {
            db.DeviceTasks.Add(new DeviceTask { Id = id, DeviceId = device, Type = "RefreshInventory",
                State = TaskStates.Queued, CreatedAt = now, ExpiresAt = now.AddMinutes(10) });
            return await db.SaveChangesAsync(ct);
        });

        Assert.Null(await server.WithDbAsync(db => new TaskQueue(db).TryLeaseAsync(id, Guid.NewGuid(), now, TimeSpan.FromMinutes(1), ct)));
        var attempts = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => server.WithDbAsync(db =>
            new TaskQueue(db).TryLeaseAsync(id, device, now, TimeSpan.FromMinutes(1), ct))));
        var lease = Assert.Single(attempts, a => a.HasValue)!.Value;
        Assert.False(await server.WithDbAsync(db => new TaskQueue(db).AcknowledgeAsync(id, Guid.NewGuid(), lease, now, ct)));
        Assert.False(await server.WithDbAsync(db => new TaskQueue(db).AcknowledgeAsync(id, device, Guid.NewGuid(), now, ct)));
        Assert.True(await server.WithDbAsync(db => new TaskQueue(db).AcknowledgeAsync(id, device, lease, now, ct)));
        Assert.False(await server.WithDbAsync(db => new TaskQueue(db).AcknowledgeAsync(id, device, lease, now, ct)));
        Assert.Equal(1, await server.WithDbAsync(db => new TaskQueue(db).FlagAbandonedAsync(now.AddMinutes(2), ct)));
        Assert.Null(await server.WithDbAsync(db => new TaskQueue(db).TryLeaseAsync(id, device, now.AddMinutes(2), TimeSpan.FromMinutes(1), ct)));
        Assert.Equal(TaskStates.NeedsReview, await server.WithDbAsync(async db => (await db.DeviceTasks.SingleAsync(t => t.Id == id, ct)).State));
    }

    [Fact]
    public async Task Expired_and_canceled_tasks_cannot_be_leased()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await LabMonitorTestServer.StartAsync();
        var (device, _) = await server.EnrollDeviceAsync(Guid.NewGuid());
        var now = server.Clock.GetUtcNow();
        var expired = Guid.NewGuid();
        var canceled = Guid.NewGuid();
        await server.WithDbAsync(async db =>
        {
            db.DeviceTasks.AddRange(
                new DeviceTask { Id = expired, DeviceId = device, Type = "RefreshInventory", State = TaskStates.Queued, CreatedAt = now.AddMinutes(-2), ExpiresAt = now },
                new DeviceTask { Id = canceled, DeviceId = device, Type = "RefreshInventory", State = TaskStates.Queued, CreatedAt = now, ExpiresAt = now.AddMinutes(5) });
            return await db.SaveChangesAsync(ct);
        });
        Assert.Equal(1, await server.WithDbAsync(db => new TaskQueue(db).ExpireQueuedAsync(now, ct)));
        Assert.True(await server.WithDbAsync(db => new TaskQueue(db).CancelQueuedAsync(canceled, now, ct)));
        Assert.Null(await server.WithDbAsync(db => new TaskQueue(db).TryLeaseAsync(expired, device, now, TimeSpan.FromMinutes(1), ct)));
        Assert.Null(await server.WithDbAsync(db => new TaskQueue(db).TryLeaseAsync(canceled, device, now, TimeSpan.FromMinutes(1), ct)));

        var race = Guid.NewGuid();
        await server.WithDbAsync(async db =>
        {
            db.DeviceTasks.Add(new DeviceTask { Id = race, DeviceId = device, Type = "RefreshInventory", State = TaskStates.Queued,
                CreatedAt = now, ExpiresAt = now.AddMinutes(5) });
            return await db.SaveChangesAsync(ct);
        });
        var cancelAttempt = server.WithDbAsync(db => new TaskQueue(db).CancelQueuedAsync(race, now, ct));
        var leaseAttempt = server.WithDbAsync(db => new TaskQueue(db).TryLeaseAsync(race, device, now, TimeSpan.FromMinutes(1), ct));
        await Task.WhenAll(cancelAttempt, leaseAttempt);
        Assert.NotEqual(await cancelAttempt, (await leaseAttempt).HasValue);
    }

    [Fact]
    public async Task Completion_requires_current_device_lease_and_running_state()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await LabMonitorTestServer.StartAsync();
        var (device, _) = await server.EnrollDeviceAsync(Guid.NewGuid());
        var now = server.Clock.GetUtcNow();
        var id = Guid.NewGuid();
        await server.WithDbAsync(async db =>
        {
            db.DeviceTasks.Add(new DeviceTask { Id = id, DeviceId = device, Type = "RefreshInventory", State = TaskStates.Queued,
                CreatedAt = now, ExpiresAt = now.AddMinutes(10) });
            return await db.SaveChangesAsync(ct);
        });
        var lease = (await server.WithDbAsync(db => new TaskQueue(db).TryLeaseAsync(id, device, now, TimeSpan.FromMinutes(1), ct)))!.Value;
        Assert.False(await server.WithDbAsync(db => new TaskQueue(db).FinishAsync(id, device, lease, true, now, ct)));
        Assert.True(await server.WithDbAsync(db => new TaskQueue(db).AcknowledgeAsync(id, device, lease, now, ct)));
        Assert.False(await server.WithDbAsync(db => new TaskQueue(db).FinishAsync(id, Guid.NewGuid(), lease, true, now, ct)));
        Assert.False(await server.WithDbAsync(db => new TaskQueue(db).FinishAsync(id, device, Guid.NewGuid(), true, now, ct)));
        Assert.False(await server.WithDbAsync(db => new TaskQueue(db).FinishAsync(id, device, lease, true, now.AddMinutes(1), ct)));
        Assert.True(await server.WithDbAsync(db => new TaskQueue(db).FinishAsync(id, device, lease, true, now, ct)));
        Assert.False(await server.WithDbAsync(db => new TaskQueue(db).FinishAsync(id, device, lease, true, now, ct)));
    }
}
