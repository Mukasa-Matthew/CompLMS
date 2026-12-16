using LabMonitor.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LabMonitor.Server.Hosting;

/// <summary>Records observed fleet status without reconstructing missing history.</summary>
public sealed class FleetAvailabilityService(IServiceScopeFactory scopes, IOptions<ServerOptions> options, TimeProvider time, ILogger<FleetAvailabilityService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5), time);
        do
        {
            try { await CaptureAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Could not record fleet availability."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task CaptureAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ServerDbContext>();
        var now = time.GetUtcNow();
        var bucket = DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds() / 300 * 300);
        var cutoff = now - options.Value.OnlineWindow;
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO fleet_availability_snapshots (timestamp, total, online) SELECT {bucket}, COUNT(*)::integer, COUNT(*) FILTER (WHERE NOT is_blocked AND last_heartbeat_at >= {cutoff} AND health_status IS DISTINCT FROM 'degraded')::integer FROM devices ON CONFLICT (timestamp) DO NOTHING", ct);
    }
}
