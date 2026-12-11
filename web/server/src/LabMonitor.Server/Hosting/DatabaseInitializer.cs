using LabMonitor.Server.Dashboard;
using LabMonitor.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace LabMonitor.Server.Hosting;

public static class DatabaseInitializer
{
    /// <summary>Command timeout while applying migrations.</summary>
    public static readonly TimeSpan MigrationCommandTimeout = TimeSpan.FromMinutes(15);

    /// <summary>Applies migrations (waiting for PostgreSQL to accept connections) and creates the first administrator.</summary>
    public static async Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ServerDbContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DatabaseInitializer));
        var options = scope.ServiceProvider.GetRequiredService<IOptions<ServerOptions>>().Value;
        var time = scope.ServiceProvider.GetRequiredService<TimeProvider>();

        // A migration may rewrite or index a large table; the default 30 s command timeout would
        // turn that into a restart loop. Normal requests keep the default.
        db.Database.SetCommandTimeout(MigrationCommandTimeout);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await db.Database.MigrateAsync(cancellationToken);
                break;
            }
            catch (Exception ex) when (attempt < 30 && ex is NpgsqlException or TimeoutException)
            {
                logger.LogWarning("Database not reachable yet ({Reason}); retrying in 2 s (attempt {Attempt}).", ex.Message, attempt);
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            }
        }

        db.Database.SetCommandTimeout(null);
        if (await db.AdminUsers.AnyAsync(cancellationToken))
        {
            return;
        }

        var username = DashboardAuth.NormalizeUsername(options.BootstrapAdminUsername);
        var password = options.BootstrapAdminPassword;
        if (username is null || DashboardAuth.ValidatePassword(password) is not null)
        {
            logger.LogCritical(
                "No dashboard administrator exists. Set LabMonitor__BootstrapAdminPassword (at least {Length} characters) and restart.",
                DashboardAuth.MinPasswordLength);
            return;
        }

        var now = time.GetUtcNow();
        var admin = new AdminUser { Id = Guid.NewGuid(), Username = username, PasswordHash = "", SecurityStamp = DashboardAuth.NewSecurityStamp(), CreatedAt = now };
        admin.PasswordHash = DashboardAuth.HashPassword(admin, password!);
        db.AdminUsers.Add(admin);
        db.Audit(now, "system", "admin.created", username, "First administrator created at startup");
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Created dashboard administrator '{Username}'.", username);
    }
}
