using LabMonitor.Server.Data;
using LabMonitor.Server.Security;
using LabMonitor.Server.Management;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LabMonitor.Server.Dashboard;

public static class AdminEndpoints
{
    public static void MapAdminEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/enrollment-codes", ListCodesAsync);
        api.MapPost("/enrollment-codes", CreateCodeAsync);
        api.MapPost("/enrollment-codes/{id:guid}/revoke", RevokeCodeAsync);
        api.MapGet("/users", ListUsersAsync);
        api.MapPost("/users", CreateUserAsync);
        api.MapDelete("/users/{id:guid}", DeleteUserAsync);
        api.MapGet("/audit", AuditAsync);
        api.MapGet("/scan-settings", async (ServerDbContext db, CancellationToken ct) =>
            Results.Ok(await db.Devices.OrderBy(d => d.Location).ThenBy(d => d.Hostname).Select(d => new {
                d.Id, d.Hostname, d.Location, d.ReportedScanSeconds, d.LastHeartbeatAt,
                minutes = db.ScanPolicies.Where(p => p.Location == d.Location).Select(p => (int?)p.Minutes).FirstOrDefault()
            }).ToListAsync(ct)));
        api.MapPost("/scan-settings", async (ScanRequest request, ServerDbContext db, HttpContext http, TimeProvider time) =>
        {
            if (string.IsNullOrWhiteSpace(request.Location) || request.Location.Length > 100 ||
                request.Minutes is not (0 or 15 or 30 or 60 or 360)) return Results.BadRequest();
            var policy = await db.ScanPolicies.FindAsync([request.Location], http.RequestAborted);
            if (policy is null && request.Minutes > 0)
                db.ScanPolicies.Add(new GroupScanPolicy { Location = request.Location, Minutes = request.Minutes });
            else if (policy is not null && request.Minutes == 0) db.ScanPolicies.Remove(policy);
            else if (policy is not null) policy.Minutes = request.Minutes;
            db.Audit(time.GetUtcNow(), http.User.CurrentUsername(), "group.scan-setting", request.Location, request.Minutes.ToString());
            await db.SaveChangesAsync(http.RequestAborted);
            return Results.NoContent();
        });
    }

    public sealed record CreateCodeRequest(string? Label, int? ExpiresInDays, int? MaxUses = null);
    public sealed record ScanRequest(string Location, int Minutes);

    private static async Task<IResult> ListCodesAsync(ServerDbContext db, TimeProvider time, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var codes = await db.EnrollmentCodes.AsNoTracking().OrderByDescending(c => c.CreatedAt).ToListAsync(ct);
        return Results.Ok(codes.Select(c => new
        {
            c.Id,
            c.Label,
            c.Hint,
            c.CreatedAt,
            c.CreatedBy,
            c.ExpiresAt,
            c.RevokedAt,
            c.UseCount,
            c.MaxUses,
            c.LastUsedAt,
            active = c.RevokedAt is null && (c.ExpiresAt is null || c.ExpiresAt > now) && !c.IsUsedUp,
        }));
    }

    private static async Task<IResult> CreateCodeAsync([FromBody] CreateCodeRequest request, HttpContext http, ServerDbContext db, TimeProvider time)
    {
        var label = Text.Clean(request.Label, 100);
        if (label is null)
        {
            return Results.BadRequest(new { error = "Give the code a name, e.g. \"Lab 1 install 2026\"." });
        }

        if (request.ExpiresInDays is < 1 or > 3650)
        {
            return Results.BadRequest(new { error = "Expiry must be between 1 and 3650 days." });
        }

        if (request.MaxUses is < 1 or > 10000)
        {
            return Results.BadRequest(new { error = "Number of computers must be between 1 and 10000." });
        }

        var now = time.GetUtcNow();
        var code = Secrets.NewEnrollmentCode();
        var record = new EnrollmentCodeRecord
        {
            Id = Guid.NewGuid(),
            Label = label,
            CodeHash = Secrets.Hash(Secrets.CanonicalEnrollmentCode(code)!),
            Hint = code[^4..],
            CreatedAt = now,
            CreatedBy = http.User.CurrentUsername(),
            ExpiresAt = request.ExpiresInDays is { } days ? now.AddDays(days) : null,
            MaxUses = request.MaxUses,
        };
        db.EnrollmentCodes.Add(record);
        db.Audit(now, record.CreatedBy, "enrollment-code.created", label, $"Ends in …{record.Hint}");
        await db.SaveChangesAsync(http.RequestAborted);

        http.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new { record.Id, record.Label, code, record.ExpiresAt });
    }

    private static async Task<IResult> RevokeCodeAsync(Guid id, HttpContext http, ServerDbContext db, TimeProvider time)
    {
        var record = await db.EnrollmentCodes.FirstOrDefaultAsync(c => c.Id == id, http.RequestAborted);
        if (record is null)
        {
            return Results.NotFound();
        }

        var now = time.GetUtcNow();
        record.RevokedAt ??= now;
        db.Audit(now, http.User.CurrentUsername(), "enrollment-code.revoked", record.Label);
        await db.SaveChangesAsync(http.RequestAborted);
        return Results.NoContent();
    }

    public sealed record CreateUserRequest(string? Username, string? Password);

    private static async Task<IResult> ListUsersAsync(ServerDbContext db, CancellationToken ct) =>
        Results.Ok(await db.AdminUsers.AsNoTracking().OrderBy(u => u.Username)
            .Select(u => new { u.Id, u.Username, u.CreatedAt, u.LastLoginAt })
            .ToListAsync(ct));

    private static async Task<IResult> CreateUserAsync([FromBody] CreateUserRequest request, HttpContext http, ServerDbContext db, TimeProvider time)
    {
        var username = DashboardAuth.NormalizeUsername(request.Username);
        if (username is null)
        {
            return Results.BadRequest(new { error = "Username may contain letters, digits, '.', '-' and '_' only." });
        }

        if (DashboardAuth.ValidatePassword(request.Password) is { } problem)
        {
            return Results.BadRequest(new { error = problem });
        }

        if (await db.AdminUsers.AnyAsync(u => u.Username == username, http.RequestAborted))
        {
            return Results.Conflict(new { error = "That username already exists." });
        }

        var now = time.GetUtcNow();
        var user = new AdminUser { Id = Guid.NewGuid(), Username = username, PasswordHash = "", SecurityStamp = DashboardAuth.NewSecurityStamp(), CreatedAt = now };
        user.PasswordHash = DashboardAuth.HashPassword(user, request.Password!);
        db.AdminUsers.Add(user);
        db.Audit(now, http.User.CurrentUsername(), "admin.created", username);
        await db.SaveChangesAsync(http.RequestAborted);
        return Results.Ok(new { user.Id, user.Username });
    }

    private static async Task<IResult> DeleteUserAsync(Guid id, HttpContext http, ServerDbContext db, TimeProvider time)
    {
        await using var tx = await db.Database.BeginTransactionAsync(http.RequestAborted);
        await ManagementRoles.LockAsync(db, http.RequestAborted);
        var user = await db.AdminUsers.FirstOrDefaultAsync(u => u.Id == id, http.RequestAborted);
        if (user is null)
        {
            return Results.NotFound();
        }

        if (user.Username == http.User.CurrentUsername())
        {
            return Results.BadRequest(new { error = "You cannot delete your own account." });
        }

        if (await db.ManagementRoleGrants.AnyAsync(g => g.UserId == id, http.RequestAborted))
            return Results.BadRequest(new { error = "Revoke the user's management roles before deleting the account." });

        db.AdminUsers.Remove(user);
        db.Audit(time.GetUtcNow(), http.User.CurrentUsername(), "admin.deleted", user.Username);
        await db.SaveChangesAsync(http.RequestAborted);
        await tx.CommitAsync(http.RequestAborted);
        return Results.NoContent();
    }

    private static async Task<IResult> AuditAsync(ServerDbContext db, CancellationToken ct, int limit = 200) =>
        Results.Ok(await db.AuditEvents.AsNoTracking()
            .OrderByDescending(a => a.Id)
            .Take(Math.Clamp(limit, 1, 1000))
            .ToListAsync(ct));
}
