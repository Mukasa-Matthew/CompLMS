using System.Net;
using System.Net.Http.Json;
using LabMonitor.Server.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace LabMonitor.Server.Tests;

/// <summary>
/// The agent retries a merged telemetry batch under a new report id, so the server must
/// recognise samples it already stored.
/// </summary>
public class TelemetryDeduplicationTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private static readonly DateTimeOffset T1 = Now.AddMinutes(-3);
    private static readonly DateTimeOffset T2 = Now.AddMinutes(-2);
    private static readonly DateTimeOffset T3 = Now.AddMinutes(-1);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Retried_samples_with_a_new_report_id_are_stored_once()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        var installationId = Guid.NewGuid();
        var (deviceId, device) = await server.EnrollDeviceAsync(installationId);

        await PostAsync(device, installationId, Guid.NewGuid(), HttpStatusCode.OK, T1, T2);
        await PostAsync(device, installationId, Guid.NewGuid(), HttpStatusCode.OK, T1, T2, T3);

        Assert.Equal(3, await CountAsync(server, deviceId));
    }

    [Fact]
    public async Task Repeated_report_id_is_still_a_conflict()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        var installationId = Guid.NewGuid();
        var (deviceId, device) = await server.EnrollDeviceAsync(installationId);
        var reportId = Guid.NewGuid();

        await PostAsync(device, installationId, reportId, HttpStatusCode.OK, T1, T2);
        await PostAsync(device, installationId, reportId, HttpStatusCode.Conflict, T1, T2);

        Assert.Equal(2, await CountAsync(server, deviceId));
    }

    [Fact]
    public async Task Samples_repeated_inside_one_report_are_stored_once()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        var installationId = Guid.NewGuid();
        var (deviceId, device) = await server.EnrollDeviceAsync(installationId);

        await PostAsync(device, installationId, Guid.NewGuid(), HttpStatusCode.OK, T1, T1, T2);

        Assert.Equal(2, await CountAsync(server, deviceId));
    }

    [Fact]
    public async Task Report_with_only_known_samples_is_accepted()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        var installationId = Guid.NewGuid();
        var (deviceId, device) = await server.EnrollDeviceAsync(installationId);
        var retry = Guid.NewGuid();

        await PostAsync(device, installationId, Guid.NewGuid(), HttpStatusCode.OK, T1);
        await PostAsync(device, installationId, retry, HttpStatusCode.OK, T1);

        Assert.Equal(1, await CountAsync(server, deviceId));
        Assert.True(await server.WithDbAsync(db => db.ProcessedReports.AnyAsync(r => r.ReportId == retry, Ct)));
    }

    [Fact]
    public async Task Retries_are_deduplicated_when_clock_skew_changes()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        var installationId = Guid.NewGuid();
        var (deviceId, device) = await server.EnrollDeviceAsync(installationId);

        await HeartbeatAsync(device, installationId, DateTimeOffset.UtcNow.AddMinutes(10));
        await PostAsync(device, installationId, Guid.NewGuid(), HttpStatusCode.OK, T1);
        await HeartbeatAsync(device, installationId, DateTimeOffset.UtcNow.AddMinutes(11));
        await PostAsync(device, installationId, Guid.NewGuid(), HttpStatusCode.OK, T1);

        Assert.Equal(1, await CountAsync(server, deviceId));
    }

    [Fact]
    public async Task Concurrent_overlapping_reports_store_the_union()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        var installationId = Guid.NewGuid();
        var (deviceId, device) = await server.EnrollDeviceAsync(installationId);

        await Task.WhenAll(
            PostAsync(device, installationId, Guid.NewGuid(), HttpStatusCode.OK, T1, T2),
            PostAsync(device, installationId, Guid.NewGuid(), HttpStatusCode.OK, T2, T3));

        Assert.Equal(3, await CountAsync(server, deviceId));
    }

    [Fact]
    public async Task Migration_removes_duplicates_and_keeps_old_inserts_working()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        var (deviceId, _) = await server.EnrollDeviceAsync(Guid.NewGuid());

        await server.MigrateToAsync("20261210130442_GroupScanSettings");
        for (var i = 0; i < 3; i++)
        {
            await InsertWithoutDeviceTimestampAsync(server, deviceId, T1);
        }

        await server.MigrateToAsync();

        var rows = await server.WithDbAsync(db => db.Telemetry.Where(t => t.DeviceId == deviceId).ToListAsync(Ct));
        // Old rows keep a null device time: rewriting every row of a large table could
        // outlast the startup migration. Only new samples are de-duplicated by device time.
        Assert.Null(Assert.Single(rows).DeviceTimestamp);

        // The previous server build does not know the new column; its inserts must still work.
        await InsertWithoutDeviceTimestampAsync(server, deviceId, T2);
        Assert.Equal(2, await CountAsync(server, deviceId));
    }

    private static Task InsertWithoutDeviceTimestampAsync(LabMonitorTestServer server, Guid deviceId, DateTimeOffset timestamp) =>
        server.WithDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO telemetry_samples (device_id, timestamp, uptime_seconds, disks) VALUES ({deviceId}, {timestamp}, 1, '[]'::jsonb)",
            Ct));

    private static Task<int> CountAsync(LabMonitorTestServer server, Guid deviceId) =>
        server.WithDbAsync(db => db.Telemetry.CountAsync(t => t.DeviceId == deviceId, Ct));

    private static async Task HeartbeatAsync(HttpClient device, Guid installationId, DateTimeOffset deviceClock)
    {
        using var response = await device.PostAsJsonAsync(
            "/api/v1/agents/heartbeat",
            new { schemaVersion = 1, installationId, hostname = "test-pc", uptimeSeconds = 1, timestampUtc = deviceClock },
            Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task PostAsync(
        HttpClient device, Guid installationId, Guid reportId, HttpStatusCode expected, params DateTimeOffset[] samples)
    {
        var report = new
        {
            schemaVersion = 1,
            reportId,
            installationId,
            hostname = "test-pc",
            agentVersion = "1",
            samples = samples.Select(t => new { timestampUtc = t, cpuPercent = 10.0, uptimeSeconds = 1 }).ToArray(),
        };
        using var response = await device.PostAsJsonAsync("/api/v1/agents/telemetry", report, Ct);
        Assert.Equal(expected, response.StatusCode);
    }
}
