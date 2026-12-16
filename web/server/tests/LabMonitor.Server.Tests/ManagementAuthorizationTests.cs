using System.Net;
using System.Net.Http.Json;
using LabMonitor.Server.Management;
using LabMonitor.Server.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace LabMonitor.Server.Tests;

public sealed class ManagementAuthorizationTests
{
    [Fact]
    public async Task Recovery_cancels_queued_tasks_and_requires_review_for_uncertain_work()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await LabMonitorTestServer.StartAsync();
        Assert.True(await server.WithDbAsync(db => new ManagementRoles(db, server.Clock).BootstrapAsync("admin", ct)));
        var (device, _) = await server.EnrollDeviceAsync(Guid.NewGuid());
        var now = server.Clock.GetUtcNow();
        var queued = Guid.NewGuid();
        var running = Guid.NewGuid();
        await server.WithDbAsync(async db =>
        {
            db.DeviceTasks.AddRange(
                new DeviceTask { Id = queued, DeviceId = device, Type = "RefreshInventory", State = TaskStates.Queued, CreatedAt = now, ExpiresAt = now.AddMinutes(10) },
                new DeviceTask { Id = running, DeviceId = device, Type = "RefreshInventory", State = TaskStates.Running, CreatedAt = now, ExpiresAt = now.AddMinutes(10), LeaseId = Guid.NewGuid(), LeaseUntil = now.AddMinutes(2) });
            return await db.SaveChangesAsync(ct);
        });
        using var result = await server.Admin.PostAsync("/api/ui/management/recovery/begin", null, ct);
        Assert.Equal(HttpStatusCode.NoContent, result.StatusCode);
        await server.WithDbAsync(async db =>
        {
            Assert.Equal(TaskStates.Canceled, (await db.DeviceTasks.SingleAsync(t => t.Id == queued, ct)).State);
            Assert.Equal(TaskStates.NeedsReview, (await db.DeviceTasks.SingleAsync(t => t.Id == running, ct)).State);
            Assert.NotEqual(Guid.Empty, (await db.ManagementRecoveryStates.SingleAsync(ct)).Generation);
            Assert.True(await db.AuditEvents.AnyAsync(a => a.Action == "management.recovery.started", ct));
            return true;
        });
    }

    [Fact]
    public async Task Bootstrap_and_role_changes_are_explicit_audited_and_preserve_an_administrator()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await LabMonitorTestServer.StartAsync();
        Assert.True(await server.WithDbAsync(db => new ManagementRoles(db, server.Clock).BootstrapAsync("admin", ct)));
        Assert.False(await server.WithDbAsync(db => new ManagementRoles(db, server.Clock).BootstrapAsync("admin", ct)));
        var user = await server.WithDbAsync(db => db.AdminUsers.SingleAsync(u => u.Username == "admin", ct));
        using var last = await server.Admin.PostAsJsonAsync("/api/ui/management/roles/revoke", new { userId = user.Id, role = "ManagementAdministrator" }, ct);
        Assert.Equal(HttpStatusCode.BadRequest, last.StatusCode);

        using var create = await server.Admin.PostAsJsonAsync("/api/ui/users", new { username = "viewer", password = "A strong password 123" }, ct);
        Assert.Equal(HttpStatusCode.OK, create.StatusCode);
        var other = await server.WithDbAsync(db => db.AdminUsers.SingleAsync(u => u.Username == "viewer", ct));
        using var grant = await server.Admin.PostAsJsonAsync("/api/ui/management/roles/grant", new { userId = other.Id, role = "ManagementAuditor" }, ct);
        Assert.Equal(HttpStatusCode.NoContent, grant.StatusCode);
        using var deleteGranted = await server.Admin.DeleteAsync($"/api/ui/users/{other.Id}", ct);
        Assert.Equal(HttpStatusCode.BadRequest, deleteGranted.StatusCode);
        using var revoke = await server.Admin.PostAsJsonAsync("/api/ui/management/roles/revoke", new { userId = other.Id, role = "ManagementAuditor" }, ct);
        Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        Assert.True(await server.WithDbAsync(db => db.AuditEvents.AnyAsync(a => a.Action == "management.role.granted" && a.Target == "viewer", ct)));
        Assert.True(await server.WithDbAsync(db => db.AuditEvents.AnyAsync(a => a.Action == "management.role.revoked" && a.Target == "viewer", ct)));
    }

    [Fact]
    public async Task Management_access_requires_an_explicit_grant_and_revocation_is_immediate()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await LabMonitorTestServer.StartAsync();
        using var anonymous = server.CreateClient();
        using var unauthenticated = await anonymous.GetAsync("/api/ui/management/status", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
        using var noGrant = await server.Admin.GetAsync("/api/ui/management/status", ct);
        Assert.Equal(HttpStatusCode.Forbidden, noGrant.StatusCode);

        await server.WithDbAsync(async db =>
        {
            var user = await db.AdminUsers.SingleAsync(u => u.Username == "admin", ct);
            db.ManagementRoleGrants.Add(new ManagementRoleGrant { UserId = user.Id, Role = "ManagementAuditor" });
            return await db.SaveChangesAsync(ct);
        });
        using var granted = await server.Admin.GetAsync("/api/ui/management/status", ct);
        Assert.Equal(HttpStatusCode.OK, granted.StatusCode);
        using var deniedRecovery = await server.Admin.PostAsync("/api/ui/management/recovery/begin", null, ct);
        Assert.Equal(HttpStatusCode.Forbidden, deniedRecovery.StatusCode);

        var (device, _) = await server.EnrollDeviceAsync(Guid.NewGuid());
        var taskId = Guid.NewGuid();
        var now = server.Clock.GetUtcNow();
        await server.WithDbAsync(async db =>
        {
            db.DeviceTasks.Add(new DeviceTask { Id = taskId, DeviceId = device, Type = "RefreshInventory",
                State = TaskStates.Queued, CreatedAt = now, ExpiresAt = now.AddMinutes(5) });
            return await db.SaveChangesAsync(ct);
        });
        using var deniedCancel = await server.Admin.PostAsync($"/api/ui/management/tasks/{taskId}/cancel", null, ct);
        Assert.Equal(HttpStatusCode.Forbidden, deniedCancel.StatusCode);
        await server.WithDbAsync(async db =>
        {
            var grant = await db.ManagementRoleGrants.SingleAsync(ct);
            db.ManagementRoleGrants.Add(new ManagementRoleGrant { UserId = grant.UserId, Role = "ManagementOperator" });
            return await db.SaveChangesAsync(ct);
        });
        using var canceled = await server.Admin.PostAsync($"/api/ui/management/tasks/{taskId}/cancel", null, ct);
        Assert.Equal(HttpStatusCode.NoContent, canceled.StatusCode);
        Assert.True(await server.WithDbAsync(db => db.AuditEvents.AnyAsync(a => a.Action == "management.task.canceled" && a.Target == taskId.ToString(), ct)));
        using var repeated = await server.Admin.PostAsync($"/api/ui/management/tasks/{taskId}/cancel", null, ct);
        Assert.Equal(HttpStatusCode.Conflict, repeated.StatusCode);

        await server.WithDbAsync(async db =>
        {
            db.ManagementRoleGrants.RemoveRange(await db.ManagementRoleGrants.ToListAsync(ct));
            return await db.SaveChangesAsync(ct);
        });
        using var revoked = await server.Admin.GetAsync("/api/ui/management/status", ct);
        Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
    }

    [Fact]
    public void Unknown_roles_and_permissions_are_denied()
    {
        Assert.False(ManagementPermissions.RoleAllows("Unknown", ManagementPermissions.CreateTask));
        Assert.False(ManagementPermissions.RoleAllows("ManagementAdministrator", "unknown"));
        Assert.False(ManagementPermissions.RoleAllows("ManagementAuditor", ManagementPermissions.CreateTask));
        Assert.True(ManagementPermissions.RoleAllows("ManagementOperator", ManagementPermissions.CreateTask));
    }
}
