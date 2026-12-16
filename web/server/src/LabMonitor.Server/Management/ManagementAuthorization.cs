using System.Security.Claims;
using LabMonitor.Server.Data;
using LabMonitor.Server.Dashboard;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LabMonitor.Server.Management;

/// <summary>A separate management role grant; existing dashboard access grants no management permission.</summary>
public sealed class ManagementRoleGrant
{
    public Guid UserId { get; set; }
    public required string Role { get; set; }
}

public static class ManagementPermissions
{
    public const string View = "management.view";
    public const string CreateTask = "management.task.create";
    public const string ManageRoles = "management.roles.manage";
    public const string UploadPackage = "management.package.upload";
    /// <summary>Create packages, edit installation profiles, security review and record test results.</summary>
    public const string ReviewPackage = "management.package.review";
    /// <summary>Approve for production, revoke and archive.</summary>
    public const string ApprovePackage = "management.package.approve";

    public static readonly string[] All = [View, CreateTask, ManageRoles, UploadPackage, ReviewPackage, ApprovePackage];

    public static bool RoleAllows(string role, string permission) => (role, permission) switch
    {
        ("ManagementAdministrator", View or CreateTask or ManageRoles or UploadPackage or ReviewPackage or ApprovePackage) => true,
        ("ManagementOperator", View or CreateTask) => true,
        ("ManagementAuditor", View) => true,
        ("SoftwareManager", View or UploadPackage or ReviewPackage) => true,
        _ => false
    };
}

public sealed record ManagementPermissionRequirement(string Permission) : IAuthorizationRequirement;

/// <summary>Reads grants from the database on every request so revocations take effect immediately.</summary>
public sealed class ManagementPermissionHandler(ServerDbContext db) : AuthorizationHandler<ManagementPermissionRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, ManagementPermissionRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated != true ||
            !Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)) return;

        var roles = await db.ManagementRoleGrants.AsNoTracking().Where(g => g.UserId == userId)
            .Select(g => g.Role).ToListAsync();
        if (roles.Any(role => ManagementPermissions.RoleAllows(role, requirement.Permission))) context.Succeed(requirement);
    }
}

public static class ManagementEndpoints
{
    public sealed record RoleRequest(Guid UserId, string Role);
    public sealed record CreateTaskRequest(Guid DeviceId, string? Type);

    public static void MapManagementEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/management/status", async (ServerDbContext db, TimeProvider time, IOptions<ServerOptions> options, ManagementKeyStore keys, CancellationToken ct) =>
        {
            var status = await new ManagementRecovery(db, time, options, keys).GetStatusAsync(ct);
            return Results.Ok(new
            {
                status.ExecutionEnabled, status.DispatchConfigured, status.Status, status.Generation, RecoveryRequired = status.Status != ManagementStatuses.Active,
                status.RecoveryStartedAt, status.ActivatedAt, status.ActiveKeyId, status.ActiveKeyUsable, status.Blockers,
                status.Epoch, status.TrustSequence, status.RollbackDetectedAt, status.AnchorStatus,
                EnabledTaskTypes = RemoteOperations.EnabledTaskTypes(options.Value).Order(),
                // Power and session actions stay off until verified on Windows and listed in WindowsVerifiedTaskTypes.
                AwaitingWindowsVerification = RemoteOperations.PrivilegedTaskTypes.Except(RemoteOperations.EnabledTaskTypes(options.Value)).Order(),
                PrivilegedExecutionEnabled = status.ExecutionEnabled && RemoteOperations.EnabledTaskTypes(options.Value).Overlaps(RemoteOperations.PrivilegedTaskTypes),
            });
        }).RequireAuthorization(ManagementPermissions.View);
        api.MapPost("/management/recovery/begin", async (ServerDbContext db, HttpContext http, TimeProvider time, IOptions<ServerOptions> options) =>
            await new ManagementRecovery(db, time, options).BeginAsync(http.User.CurrentUsername(), http.RequestAborted)
                ? Results.NoContent() : Results.Forbid()).RequireAuthorization(ManagementPermissions.ManageRoles);
        api.MapPost("/management/activate", async (ServerDbContext db, HttpContext http, TimeProvider time, IOptions<ServerOptions> options, ManagementKeyStore keys) =>
            await new ManagementRecovery(db, time, options, keys).ActivateAsync(http.User.CurrentUsername(), http.RequestAborted) is { } error
                ? Results.Conflict(new { error }) : Results.NoContent()).RequireAuthorization(ManagementPermissions.ManageRoles);

        api.MapGet("/management/keys", async (ServerDbContext db, CancellationToken ct) =>
            Results.Ok((await db.ManagementSigningKeys.AsNoTracking().OrderByDescending(k => k.CreatedAt).ToListAsync(ct)).Select(k => new
            {
                k.KeyId, k.State, k.CreatedAt, k.CreatedBy, k.ActivatedAt, k.RetiredAt, k.RevokedAt,
                // Public key only, to install in agent configuration. Private keys never leave key storage.
                PublicKey = Convert.ToBase64String(k.PublicKey),
            }))).RequireAuthorization(ManagementPermissions.View);
        api.MapPost("/management/keys/{keyId}/activate", async (string keyId, ManagementKeyStore keys, HttpContext http) =>
            await keys.ActivateAsync(keyId, http.User.CurrentUsername(), http.RequestAborted) is { } error
                ? Results.Conflict(new { error }) : Results.NoContent()).RequireAuthorization(ManagementPermissions.ManageRoles);
        api.MapPost("/management/keys/{keyId}/revoke", async (string keyId, ManagementKeyStore keys, HttpContext http) =>
            await keys.RevokeAsync(keyId, http.User.CurrentUsername(), http.RequestAborted) is { } error
                ? Results.Conflict(new { error }) : Results.NoContent()).RequireAuthorization(ManagementPermissions.ManageRoles);

        api.MapGet("/management/roles", async (ServerDbContext db, CancellationToken ct) =>
            Results.Ok(await db.ManagementRoleGrants.AsNoTracking().OrderBy(g => g.UserId).ThenBy(g => g.Role)
                .Select(g => new { g.UserId, g.Role }).ToListAsync(ct))).RequireAuthorization(ManagementPermissions.ManageRoles);
        api.MapPost("/management/roles/grant", async (RoleRequest request, ServerDbContext db, HttpContext http, TimeProvider time) =>
            await new ManagementRoles(db, time).ChangeAsync(request.UserId, request.Role, true, http.User.CurrentUsername(), http.RequestAborted)
                ? Results.NoContent() : Results.BadRequest()).RequireAuthorization(ManagementPermissions.ManageRoles);
        api.MapPost("/management/roles/revoke", async (RoleRequest request, ServerDbContext db, HttpContext http, TimeProvider time) =>
            await new ManagementRoles(db, time).ChangeAsync(request.UserId, request.Role, false, http.User.CurrentUsername(), http.RequestAborted)
                ? Results.NoContent() : Results.BadRequest()).RequireAuthorization(ManagementPermissions.ManageRoles);

        api.MapGet("/management/devices", async (ServerDbContext db, CancellationToken ct) =>
            Results.Ok(await db.Devices.AsNoTracking().Where(d => d.ManagementPolledAt != null).OrderBy(d => d.Hostname)
                .Select(d => new { d.Id, d.Hostname, d.Location, d.ManagementPolledAt, d.ManagementProtocol, d.ManagementCapabilities, d.IsBlocked })
                .Take(500).ToListAsync(ct))).RequireAuthorization(ManagementPermissions.View);
        api.MapGet("/management/tasks", async (ServerDbContext db, CancellationToken ct, Guid? deviceId, int limit = 50) =>
            Results.Ok(await db.DeviceTasks.AsNoTracking().Where(t => deviceId == null || t.DeviceId == deviceId)
                .OrderByDescending(t => t.CreatedAt).ThenBy(t => t.Id)
                .Take(Math.Clamp(limit, 1, 100)).Select(t => new
                {
                    t.Id, t.DeviceId, Hostname = db.Devices.Where(d => d.Id == t.DeviceId).Select(d => d.Hostname).FirstOrDefault(),
                    t.Type, t.State, t.CreatedAt, t.CreatedBy, t.ExpiresAt, t.UpdatedAt, t.LeasedAt, t.StartedAt, t.CompletedAt,
                    t.ProgressPercent, t.ProgressMessage, t.Outcome, t.ResultCode, t.ResultDetail, t.SigningKeyId,
                }).ToListAsync(ct))).RequireAuthorization(ManagementPermissions.View);
        api.MapPost("/management/tasks", async (CreateTaskRequest request, ManagementDispatch dispatch, HttpContext http) =>
        {
            var result = await dispatch.CreateAsync(request.DeviceId, request.Type, http.User.CurrentUsername(), http.RequestAborted);
            return result.Value is { } task
                ? Results.Ok(new { task.Id, task.DeviceId, task.Type, task.State, task.CreatedAt, task.ExpiresAt })
                : Results.Json(new { error = result.Error }, statusCode: result.StatusCode);
        }).RequireAuthorization(ManagementPermissions.CreateTask);
        api.MapPost("/management/operations", async (OperationRequest request, RemoteOperations operations, HttpContext http) =>
        {
            var result = await operations.CreateAsync(request, http.User.CurrentUsername(), http.RequestAborted);
            return result.Value is { } created ? Results.Ok(created) : Results.Json(new { error = result.Error }, statusCode: result.StatusCode);
        }).RequireAuthorization(ManagementPermissions.CreateTask);
        api.MapGet("/management/batches", async (ServerDbContext db, CancellationToken ct) =>
            Results.Ok(await db.ManagementBatches.AsNoTracking().OrderByDescending(b => b.CreatedAt).Take(50).ToListAsync(ct)))
            .RequireAuthorization(ManagementPermissions.View);
        api.MapGet("/management/batches/{id:guid}", async (Guid id, ServerDbContext db, CancellationToken ct) =>
        {
            var batch = await db.ManagementBatches.AsNoTracking().SingleOrDefaultAsync(b => b.Id == id, ct);
            if (batch is null) return Results.NotFound();
            var tasks = await db.DeviceTasks.AsNoTracking().Where(t => t.BatchId == id).OrderBy(t => t.CreatedAt).Select(t => new
            {
                t.Id, DeviceId = t.TargetDeviceId ?? t.DeviceId,
                Hostname = db.Devices.Where(d => d.Id == (t.TargetDeviceId ?? t.DeviceId)).Select(d => d.Hostname).FirstOrDefault(),
                RelayHostname = t.TargetDeviceId == null ? null : db.Devices.Where(d => d.Id == t.DeviceId).Select(d => d.Hostname).FirstOrDefault(),
                t.State, t.Outcome, t.ResultCode, t.ResultDetail, t.NotBefore, t.LeasedAt, t.CompletedAt, t.ExpiresAt,
            }).ToListAsync(ct);
            return Results.Ok(new { batch, tasks });
        }).RequireAuthorization(ManagementPermissions.View);
        api.MapGet("/management/labs", async (ServerDbContext db, CancellationToken ct) =>
            Results.Ok(await db.Devices.AsNoTracking().Where(d => d.Location != null).GroupBy(d => d.Location!)
                .Select(g => new { Lab = g.Key, Computers = g.Count() }).OrderBy(g => g.Lab).ToListAsync(ct)))
            .RequireAuthorization(ManagementPermissions.View);
        api.MapPost("/management/tasks/{id:guid}/cancel", async (Guid id, ServerDbContext db, HttpContext http, TimeProvider time) =>
        {
            var now = time.GetUtcNow();
            await using var transaction = await db.Database.BeginTransactionAsync(http.RequestAborted);
            if (!await new TaskQueue(db).CancelQueuedAsync(id, now, http.RequestAborted)) return Results.Conflict();
            db.Audit(now, http.User.CurrentUsername(), "management.task.canceled", id.ToString());
            await db.SaveChangesAsync(http.RequestAborted);
            await transaction.CommitAsync(http.RequestAborted);
            return Results.NoContent();
        }).RequireAuthorization(ManagementPermissions.CreateTask);
        api.MapPost("/management/tasks/{id:guid}/close-review", async (Guid id, ManagementDispatch dispatch, HttpContext http) =>
            await dispatch.CloseReviewAsync(id, http.User.CurrentUsername(), http.RequestAborted) ? Results.NoContent() : Results.Conflict())
            .RequireAuthorization(ManagementPermissions.ManageRoles);
    }
}
