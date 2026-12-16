using LabMonitor.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace LabMonitor.Server.Management;

/// <summary>Management role changes are serialized across server processes.</summary>
public sealed class ManagementRoles(ServerDbContext db, TimeProvider time)
{
    private const string LockSql = "SELECT pg_advisory_xact_lock(58219241530871631)";
    public static bool IsKnownRole(string role) => role is "ManagementAdministrator" or "ManagementOperator" or "ManagementAuditor" or "SoftwareManager";
    public static Task LockAsync(ServerDbContext db, CancellationToken ct) => db.Database.ExecuteSqlRawAsync(LockSql, ct);

    public async Task<bool> BootstrapAsync(string username, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, ct);
        if (await db.ManagementRoleGrants.AnyAsync(g => g.Role == "ManagementAdministrator", ct)) return false;
        var user = await db.AdminUsers.SingleOrDefaultAsync(u => u.Username == username, ct);
        if (user is null) return false;
        db.ManagementRoleGrants.Add(new ManagementRoleGrant { UserId = user.Id, Role = "ManagementAdministrator" });
        db.Audit(time.GetUtcNow(), "local-bootstrap", "management.role.bootstrap", user.Username, "ManagementAdministrator");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<bool> ChangeAsync(Guid userId, string role, bool grant, string actor, CancellationToken ct)
    {
        if (!IsKnownRole(role)) return false;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, ct);
        if (!await db.ManagementRoleGrants.AnyAsync(g => g.Role == "ManagementAdministrator" &&
            db.AdminUsers.Any(u => u.Id == g.UserId && u.Username == actor), ct)) return false;
        var user = await db.AdminUsers.SingleOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) return false;
        var existing = await db.ManagementRoleGrants.SingleOrDefaultAsync(g => g.UserId == userId && g.Role == role, ct);
        if (grant && existing is null) db.ManagementRoleGrants.Add(new ManagementRoleGrant { UserId = userId, Role = role });
        else if (!grant && existing is not null)
        {
            if (role == "ManagementAdministrator" && await db.ManagementRoleGrants.CountAsync(g => g.Role == role, ct) <= 1) return false;
            db.ManagementRoleGrants.Remove(existing);
        }
        else return false;
        db.Audit(time.GetUtcNow(), actor, grant ? "management.role.granted" : "management.role.revoked", user.Username, role);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }
}
