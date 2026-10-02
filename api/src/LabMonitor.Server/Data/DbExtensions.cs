using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LabMonitor.Server.Data;

public static class DbExtensions
{
    public static void Audit(this ServerDbContext db, DateTimeOffset at, string actor, string action, string? target = null, string? detail = null) =>
        db.AuditEvents.Add(new AuditEvent { At = at, Actor = actor, Action = action, Target = target, Detail = detail });

    public static bool IsUniqueViolation(this DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
}
