using LabMonitor.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LabMonitor.Server.Hosting;

/// <summary>Deletes performance samples, change history and audit entries older than their retention period.</summary>
public sealed class RetentionService(
    IServiceScopeFactory scopes,
    IOptions<ServerOptions> options,
    TimeProvider time,
    ILogger<RetentionService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromMinutes(1), time, stoppingToken);
        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Data retention cleanup failed; it will run again in {Interval}.", Interval);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ServerDbContext>();
        var now = time.GetUtcNow();
        var settings = options.Value;

        var telemetryCutoff = now.AddDays(-settings.TelemetryRetentionDays);
        var telemetry = await db.Telemetry.Where(t => t.Timestamp < telemetryCutoff).ExecuteDeleteAsync(cancellationToken);
        var reports = await db.ProcessedReports.Where(r => r.ReceivedAt < telemetryCutoff).ExecuteDeleteAsync(cancellationToken);
        var changeCutoff = now.AddDays(-settings.ChangeRetentionDays);
        var changes = await db.Changes.Where(c => c.DetectedAt < changeCutoff).ExecuteDeleteAsync(cancellationToken);
        var auditCutoff = now.AddDays(-settings.AuditRetentionDays);
        var audit = await db.AuditEvents.Where(a => a.At < auditCutoff).ExecuteDeleteAsync(cancellationToken);
        await db.FleetAvailability.Where(s => s.Timestamp < now.AddDays(-90)).ExecuteDeleteAsync(cancellationToken);

        if (telemetry + reports + changes + audit > 0)
        {
            logger.LogInformation(
                "Retention cleanup removed {Telemetry} samples, {Reports} report IDs, {Changes} changes and {Audit} audit entries.",
                telemetry, reports, changes, audit);
        }
    }
}
