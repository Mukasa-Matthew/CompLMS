using System.Text.Json;
using LabMonitor.Server.Agents;
using LabMonitor.Server.Data;
using LabMonitor.Server.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LabMonitor.Server.Dashboard;

public static class DashboardEndpoints
{
    public const int MaxChartPoints = 360;

    public static void MapDashboardEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/overview", OverviewAsync);
        api.MapGet("/search", SearchAsync);
        api.MapGet("/overview/availability", AvailabilityAsync);
        api.MapGet("/devices", DevicesAsync);
        api.MapGet("/devices/map", DeviceMapAsync);
        api.MapGet("/devices/operating-systems", async (ServerDbContext db, CancellationToken ct) => Results.Ok(await db.Devices.AsNoTracking().Where(d => d.OsName != null && d.OsName != "").Select(d => d.OsName!).Distinct().OrderBy(x => x).ToListAsync(ct)));
        api.MapGet("/devices/{id:guid}", DeviceAsync);
        api.MapGet("/devices/{id:guid}/software", DeviceSoftwareAsync);
        api.MapGet("/devices/{id:guid}/telemetry", DeviceTelemetryAsync);
        api.MapGet("/devices/{id:guid}/changes", DeviceChangesAsync);
        api.MapPatch("/devices/{id:guid}", UpdateDeviceAsync);
        api.MapPost("/devices/{id:guid}/block", (Guid id, HttpContext http, ServerDbContext db, TimeProvider time) => SetBlockedAsync(id, true, http, db, time));
        api.MapPost("/devices/{id:guid}/unblock", (Guid id, HttpContext http, ServerDbContext db, TimeProvider time) => SetBlockedAsync(id, false, http, db, time));
        api.MapPost("/devices/{id:guid}/approve-reenrollment", ApproveReEnrollmentAsync);
        api.MapDelete("/devices/{id:guid}", DeleteDeviceAsync);
        api.MapGet("/changes", ChangesAsync);
        api.MapGet("/changes/page", ChangesPageAsync);
        api.MapGet("/software/history", SoftwareHistoryAsync);
        api.MapGet("/software", SoftwareAsync);
        api.MapGet("/software/devices", SoftwareDevicesAsync);
    }

    public static string StatusOf(Device device, DateTimeOffset now, TimeSpan onlineWindow) =>
        StatusOf(device.IsBlocked, device.LastHeartbeatAt, device.HealthStatus, now, onlineWindow);

    private static async Task<IResult> SearchAsync(string? q, ServerDbContext db, CancellationToken ct)
    {
        var term = Text.Clean(q, 100);
        if (term is null || term.Length < 2) return Results.BadRequest(new { error = "Enter at least two characters." });
        var pattern = $"%{EscapeLike(term)}%";
        var computers = await db.Devices.AsNoTracking().Where(d => EF.Functions.ILike(d.Hostname, pattern, "\\") || EF.Functions.ILike(d.PrimaryIpAddress ?? "", pattern, "\\") || EF.Functions.ILike(d.Location ?? "", pattern, "\\") || EF.Functions.ILike(d.OsName ?? "", pattern, "\\") || EF.Functions.ILike(d.OsVersion ?? "", pattern, "\\") || EF.Functions.ILike(d.Model ?? "", pattern, "\\") || EF.Functions.ILike(d.Manufacturer ?? "", pattern, "\\") || EF.Functions.ILike(d.SerialNumber ?? "", pattern, "\\") || EF.Functions.ILike(d.CpuName ?? "", pattern, "\\"))
            .OrderBy(d => d.Hostname).Select(d => new { d.Id, d.Hostname, d.Location, d.PrimaryIpAddress, d.OsName }).Take(8).ToListAsync(ct);
        var labs = await db.Devices.AsNoTracking().Where(d => d.Location != null && EF.Functions.ILike(d.Location, pattern, "\\")).Select(d => d.Location!).Distinct().OrderBy(x => x).Take(5).ToListAsync(ct);
        var changes = await db.Changes.AsNoTracking().Where(c => EF.Functions.ILike(c.Summary, pattern, "\\") || EF.Functions.ILike(c.Subject, pattern, "\\"))
            .Join(db.Devices, c => c.DeviceId, d => d.Id, (c, d) => new { c.Id, c.DeviceId, c.Summary, c.DetectedAt, d.Hostname })
            .OrderByDescending(c => c.DetectedAt).Take(8).ToListAsync(ct);
        var software = await db.Database.SqlQuery<SoftwareSummaryRow>($"""
            SELECT app->>'name' AS "Name", app->>'publisher' AS "Publisher", app->>'version' AS "Version", count(DISTINCT i.device_id)::int AS "DeviceCount"
            FROM device_inventory i CROSS JOIN LATERAL jsonb_array_elements(CASE WHEN jsonb_typeof(i.data->'applications') = 'array' THEN i.data->'applications' ELSE '[]'::jsonb END) app
            WHERE i.section = 'software' AND app->>'name' IS NOT NULL AND (app->>'name' ILIKE {pattern} ESCAPE '\' OR COALESCE(app->>'publisher', '') ILIKE {pattern} ESCAPE '\' OR COALESCE(app->>'version', '') ILIKE {pattern} ESCAPE '\')
            GROUP BY 1, 2, 3 ORDER BY 1, 3 LIMIT 8
            """).ToListAsync(ct);
        return Results.Ok(new { computers, labs, software, changes });
    }

    private static async Task<IResult> AvailabilityAsync(string? range, ServerDbContext db, TimeProvider time, CancellationToken ct)
    {
        var duration = range switch { "1h" => TimeSpan.FromHours(1), "24h" => TimeSpan.FromHours(24), "7d" => TimeSpan.FromDays(7), "30d" => TimeSpan.FromDays(30), _ => TimeSpan.Zero };
        if (duration == TimeSpan.Zero) return Results.BadRequest(new { error = "Range must be 1h, 24h, 7d or 30d." });
        var now = time.GetUtcNow();
        var from = now - duration;
        var snapshots = await db.FleetAvailability.AsNoTracking().Where(s => s.Timestamp >= from && s.Timestamp <= now).OrderBy(s => s.Timestamp).ToListAsync(ct);
        return Results.Ok(snapshots.Select(s => new { timestamp = s.Timestamp, total = s.Total, online = s.Online, percentage = s.Total == 0 ? (double?)null : 100.0 * s.Online / s.Total }));
    }

    private static string StatusOf(bool isBlocked, DateTimeOffset? lastHeartbeatAt, string? healthStatus, DateTimeOffset now, TimeSpan onlineWindow) =>
        isBlocked ? "blocked"
        : lastHeartbeatAt is not { } last || now - last > onlineWindow ? "offline"
        : healthStatus == "degraded" ? "degraded"
        : "online";

    private static DeviceRow ToRow(Device d, DateTimeOffset now, TimeSpan window) => new(
        d.Id, d.Hostname, StatusOf(d, now, window), d.Location, d.Manufacturer, d.Model, d.SerialNumber, d.OsName, d.OsVersion,
        d.CpuName, d.MemoryTotalBytes, d.PrimaryIpAddress, d.DiskHealth, d.CpuPercent, d.MemoryPercent, d.MaxDiskUsagePercent,
        d.LastSeenAt, d.LastHeartbeatAt, d.AgentVersion, d.StatusReasons, d.PendingQueueItems, d.ClockSkewSeconds,
        d.ReEnrollmentRequestedAt, d.ReEnrollmentRequestedFromIp, d.ReEnrollmentApprovedUntil);

    private static async Task<IResult> OverviewAsync(ServerDbContext db, TimeProvider time, IOptions<ServerOptions> options, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var window = options.Value.OnlineWindow;
        var rows = (await db.Devices.AsNoTracking().ToListAsync(ct)).Select(d => ToRow(d, now, window)).ToList();
        var recent = await RecentChangesQuery(db, null, null).Take(15).ToListAsync(ct);

        var attention = rows
            .Where(r => r.Status is "offline" or "degraded" || r.DiskHealth is "Warning" or "Unhealthy" || r.MaxDiskUsagePercent >= 90)
            .OrderBy(r => r.Status == "offline" ? 1 : 0)
            .ThenBy(r => r.Hostname)
            .Take(20)
            .ToList();

        return Results.Ok(new
        {
            total = rows.Count,
            online = rows.Count(r => r.Status == "online"),
            degraded = rows.Count(r => r.Status == "degraded"),
            offline = rows.Count(r => r.Status == "offline"),
            blocked = rows.Count(r => r.Status == "blocked"),
            diskWarnings = rows.Count(r => r.DiskHealth is "Warning" or "Unhealthy"),
            lowDiskSpace = rows.Count(r => r.MaxDiskUsagePercent >= 90),
            locations = rows.GroupBy(r => r.Location ?? "")
                .Select(g => new { location = g.Key, total = g.Count(), online = g.Count(r => r.Status is "online" or "degraded") })
                .OrderBy(l => l.location == "" ? 1 : 0).ThenBy(l => l.location)
                .ToList(),
            attention,
            reEnrollmentRequests = rows
                .Where(r => r.ReEnrollmentRequestedAt is not null && r.ReEnrollmentApprovedUntil is null)
                .OrderBy(r => r.ReEnrollmentRequestedAt)
                .ToList(),
            recentChanges = recent,
            serverTimeUtc = now,
        });
    }

    private static async Task<IResult> DevicesAsync(
        ServerDbContext db, TimeProvider time, IOptions<ServerOptions> options, CancellationToken ct,
        string? search = null, string? status = null, string? location = null, string? os = null,
        int? limit = null, int offset = 0, string? sort = null, string? dir = null)
    {
        if (limit is not null && (limit < 1 || limit > MaxPageSize))
        {
            return Results.BadRequest(new { error = $"limit must be between 1 and {MaxPageSize}." });
        }

        if (offset < 0)
        {
            return Results.BadRequest(new { error = "offset cannot be negative." });
        }

        var sortKey = sort ?? "hostname";
        if (!DeviceSorts.ContainsKey(sortKey))
        {
            return Results.BadRequest(new { error = $"sort must be one of: {string.Join(", ", DeviceSorts.Keys)}." });
        }

        if (dir is not (null or "asc" or "desc"))
        {
            return Results.BadRequest(new { error = "dir must be asc or desc." });
        }

        var now = time.GetUtcNow();
        var window = options.Value.OnlineWindow;
        var query = db.Devices.AsNoTracking();
        if (Text.Clean(os, 255) is { } operatingSystem) query = query.Where(d => d.OsName == operatingSystem);
        if (Text.Clean(location, 100) is { } loc)
        {
            query = loc == "-" ? query.Where(d => d.Location == null) : query.Where(d => d.Location == loc);
        }

        if (Text.Clean(search, 100) is { } term)
        {
            var pattern = $"%{EscapeLike(term)}%";
            query = query.Where(d =>
                EF.Functions.ILike(d.Hostname, pattern, "\\")
                || EF.Functions.ILike(d.SerialNumber ?? "", pattern, "\\")
                || EF.Functions.ILike(d.Model ?? "", pattern, "\\")
                || EF.Functions.ILike(d.PrimaryIpAddress ?? "", pattern, "\\")
                || EF.Functions.ILike(d.OsName ?? "", pattern, "\\")
                || EF.Functions.ILike(d.OsVersion ?? "", pattern, "\\")
                || EF.Functions.ILike(d.Location ?? "", pattern, "\\"));
        }

        var rows = (await query.OrderBy(d => d.Hostname).ToListAsync(ct)).Select(d => ToRow(d, now, window));
        if (!string.IsNullOrEmpty(status))
        {
            rows = rows.Where(r => r.Status == status);
        }

        if (limit is null)
        {
            return Results.Ok(rows.ToList());
        }

        var filtered = rows.ToList();
        var sorted = SortDevices(filtered, DeviceSorts[sortKey], descending: dir == "desc");
        return Results.Ok(new { rows = sorted.Skip(offset).Take(limit.Value).ToList(), total = filtered.Count });
    }

    private const int MaxPageSize = 500;

    /// <summary>Problems first when sorting by status.</summary>
    private static readonly Dictionary<string, int> StatusRank = new() { ["offline"] = 0, ["degraded"] = 1, ["blocked"] = 2, ["online"] = 3 };

    /// <summary>Sortable columns of the computer list. A null key always sorts last, whatever the direction.</summary>
    private static readonly Dictionary<string, Func<DeviceRow, IComparable?>> DeviceSorts = new()
    {
        ["hostname"] = r => r.Hostname.ToLowerInvariant(),
        ["status"] = r => StatusRank.GetValueOrDefault(r.Status, 9),
        ["location"] = r => r.Location?.ToLowerInvariant(),
        ["lastSeen"] = r => r.LastSeenAt,
        ["cpu"] = r => r.CpuPercent,
        ["memory"] = r => r.MemoryPercent,
        ["disk"] = r => r.MaxDiskUsagePercent,
    };

    private static IEnumerable<DeviceRow> SortDevices(IEnumerable<DeviceRow> rows, Func<DeviceRow, IComparable?> key, bool descending)
    {
        var known = rows.Where(r => key(r) is not null);
        var ordered = descending ? known.OrderByDescending(key) : known.OrderBy(key);
        return ordered.ThenBy(r => r.Hostname, StringComparer.OrdinalIgnoreCase)
            .Concat(rows.Where(r => key(r) is null).OrderBy(r => r.Hostname, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>One small entry per computer for the overview's lab map; light enough for thousands of PCs.</summary>
    private static async Task<IResult> DeviceMapAsync(ServerDbContext db, TimeProvider time, IOptions<ServerOptions> options, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var window = options.Value.OnlineWindow;
        var devices = await db.Devices.AsNoTracking()
            .OrderBy(d => d.Location == null).ThenBy(d => d.Location).ThenBy(d => d.Hostname)
            .Select(d => new { d.Id, d.Hostname, d.Location, d.IsBlocked, d.LastHeartbeatAt, d.HealthStatus })
            .ToListAsync(ct);
        return Results.Ok(devices.Select(d => new
        {
            id = d.Id,
            hostname = d.Hostname,
            location = d.Location,
            status = StatusOf(d.IsBlocked, d.LastHeartbeatAt, d.HealthStatus, now, window),
        }));
    }

    private static async Task<IResult> DeviceAsync(Guid id, ServerDbContext db, TimeProvider time, IOptions<ServerOptions> options, CancellationToken ct)
    {
        var device = await db.Devices.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
        if (device is null)
        {
            return Results.NotFound();
        }

        var inventories = await db.Inventories.AsNoTracking().Where(i => i.DeviceId == id).ToListAsync(ct);
        var hardware = inventories.FirstOrDefault(i => i.Section == "hardware");
        var software = inventories.FirstOrDefault(i => i.Section == "software");

        return Results.Ok(new
        {
            device = ToRow(device, time.GetUtcNow(), options.Value.OnlineWindow),
            notes = device.Notes,
            installationId = device.InstallationId,
            previousInstallationId = device.PreviousInstallationId,
            enrolledAt = device.EnrolledAt,
            credentialIssuedAt = device.CredentialIssuedAt,
            lastIpAddress = device.LastIpAddress,
            uptimeSeconds = device.UptimeSeconds,
            logicalProcessors = device.LogicalProcessors,
            primaryMacAddress = device.PrimaryMacAddress,
            softwareCount = device.SoftwareCount,
            lastTelemetryAt = device.LastTelemetryAt,
            hardware = hardware is null ? (object?)null : new
            {
                collectedAt = hardware.CollectedAt,
                receivedAt = hardware.ReceivedAt,
                data = Parse(hardware.Data),
                issues = Parse(hardware.Issues),
            },
            softwareCollectedAt = software?.CollectedAt,
            softwareIssues = software is null ? (JsonElement?)null : Parse(software.Issues),
        });
    }

    private static async Task<IResult> DeviceSoftwareAsync(Guid id, ServerDbContext db, CancellationToken ct)
    {
        var software = await db.Inventories.AsNoTracking().FirstOrDefaultAsync(i => i.DeviceId == id && i.Section == "software", ct);
        if (software is null)
        {
            return Results.Ok(new { collectedAt = (DateTimeOffset?)null, applications = Array.Empty<object>() });
        }

        var data = Parse(software.Data);
        var apps = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("applications", out var a) && a.ValueKind == JsonValueKind.Array
            ? a
            : JsonDocument.Parse("[]").RootElement;
        return Results.Ok(new { collectedAt = software.CollectedAt, applications = apps });
    }

    private static async Task<IResult> DeviceTelemetryAsync(Guid id, ServerDbContext db, TimeProvider time, CancellationToken ct, int hours = 24)
    {
        hours = Math.Clamp(hours, 1, 24 * 30);
        var from = time.GetUtcNow().AddHours(-hours);
        var samples = await db.Telemetry.AsNoTracking()
            .Where(t => t.DeviceId == id && t.Timestamp >= from)
            .OrderBy(t => t.Timestamp)
            .Select(t => new { t.Timestamp, t.CpuPercent, t.MemoryPercent, t.MaxDiskUsagePercent })
            .ToListAsync(ct);

        // Average into at most MaxChartPoints buckets so long ranges stay light.
        var bucket = Math.Max(1, (int)Math.Ceiling(samples.Count / (double)MaxChartPoints));
        var points = samples
            .Select((s, i) => (s, i))
            .GroupBy(x => x.i / bucket, x => x.s)
            .Select(g => new
            {
                timestamp = g.Last().Timestamp,
                cpu = Average(g.Select(s => s.CpuPercent)),
                memory = Average(g.Select(s => s.MemoryPercent)),
                disk = Average(g.Select(s => s.MaxDiskUsagePercent)),
            })
            .ToList();
        return Results.Ok(new { hours, points });
    }

    private static async Task<IResult> DeviceChangesAsync(Guid id, ServerDbContext db, CancellationToken ct, int limit = 200) =>
        Results.Ok(await RecentChangesQuery(db, id, null).Take(Math.Clamp(limit, 1, 1000)).ToListAsync(ct));

    private static async Task<IResult> ChangesAsync(ServerDbContext db, CancellationToken ct, string? category = null, int limit = 200) =>
        Results.Ok(await RecentChangesQuery(db, null, Text.Clean(category, 30)).Take(Math.Clamp(limit, 1, 1000)).ToListAsync(ct));

    private static async Task<IResult> SoftwareHistoryAsync(ServerDbContext db, CancellationToken ct,
        string? computer = null, string? application = null, int offset = 0)
    {
        var rows = RecentChangesQuery(db, null, "software", Text.Clean(computer, 255), Text.Clean(application, 200));
        var page = await rows
            .Skip(Math.Max(0, offset)).Take(51).ToListAsync(ct);
        return Results.Ok(new { rows = page.Take(50), hasMore = page.Count > 50 });
    }

    private static IQueryable<ChangeRow> RecentChangesQuery(ServerDbContext db, Guid? deviceId, string? category,
        string? computer = null, string? application = null)
    {
        var changes = db.Changes.AsNoTracking();
        if (deviceId is { } id)
        {
            changes = changes.Where(c => c.DeviceId == id);
        }

        if (category is not null)
        {
            changes = changes.Where(c => c.Category == category);
        }

        var joined = changes.Join(db.Devices, c => c.DeviceId, d => d.Id, (c, d) => new { Change = c, d.Hostname, d.Location });
        if (computer is not null)
            joined = joined.Where(x => x.Hostname.ToLower().Contains(computer.ToLower()));
        if (application is not null)
            joined = joined.Where(x => x.Change.Subject.ToLower().Contains(application.ToLower()));
        return joined
            .OrderByDescending(x => x.Change.DetectedAt)
            .ThenByDescending(x => x.Change.Id)
            .Select(x => new ChangeRow(
                x.Change.Id, x.Change.DeviceId, x.Hostname, x.Location, x.Change.DetectedAt, x.Change.Category, x.Change.ChangeType,
                x.Change.Subject, x.Change.PreviousValue, x.Change.CurrentValue, x.Change.Summary));
    }

    private static async Task<IResult> ChangesPageAsync(ServerDbContext db, TimeProvider time, CancellationToken ct, string? search = null, string? category = null, string? location = null, int? days = null, int limit = 50, int offset = 0)
    {
        if (limit is < 1 or > 100 || offset < 0 || days is not (null or 1 or 7 or 30)) return Results.BadRequest(new { error = "Invalid paging or date range." });
        var query = db.Changes.AsNoTracking().Join(db.Devices.AsNoTracking(), c => c.DeviceId, d => d.Id, (c, d) => new { Change = c, Device = d });
        if (Text.Clean(category, 30) is { } cat) query = query.Where(x => x.Change.Category == cat);
        if (Text.Clean(location, 100) is { } lab) query = query.Where(x => x.Device.Location == lab);
        if (days is { } n) { var from = time.GetUtcNow().AddDays(-n); query = query.Where(x => x.Change.DetectedAt >= from); }
        if (Text.Clean(search, 100) is { } term)
        {
            var pattern = $"%{EscapeLike(term)}%";
            query = query.Where(x => EF.Functions.ILike(x.Change.Summary, pattern, "\\") || EF.Functions.ILike(x.Change.Subject, pattern, "\\") || EF.Functions.ILike(x.Device.Hostname, pattern, "\\") || EF.Functions.ILike(x.Device.Location ?? "", pattern, "\\"));
        }
        var total = await query.CountAsync(ct);
        var byCategory = await query.GroupBy(x => x.Change.Category).Select(g => new { category = g.Key, count = g.Count() }).ToListAsync(ct);
        var rows = await query.OrderByDescending(x => x.Change.DetectedAt).ThenByDescending(x => x.Change.Id).Skip(offset).Take(limit).Select(x => new ChangeRow(x.Change.Id, x.Change.DeviceId, x.Device.Hostname, x.Device.Location, x.Change.DetectedAt, x.Change.Category, x.Change.ChangeType, x.Change.Subject, x.Change.PreviousValue, x.Change.CurrentValue, x.Change.Summary)).ToListAsync(ct);
        return Results.Ok(new { rows, total, byCategory });
    }

    public sealed record UpdateDeviceRequest(string? Location, string? Notes);

    private static async Task<IResult> UpdateDeviceAsync(Guid id, [FromBody] UpdateDeviceRequest request, HttpContext http, ServerDbContext db, TimeProvider time)
    {
        var device = await db.Devices.FirstOrDefaultAsync(d => d.Id == id, http.RequestAborted);
        if (device is null)
        {
            return Results.NotFound();
        }

        device.Location = Text.Clean(request.Location, 100);
        device.Notes = request.Notes is null ? null : Text.Clean(request.Notes.Replace("\r\n", " ").Replace('\n', ' '), 2000);
        db.Audit(time.GetUtcNow(), http.User.CurrentUsername(), "device.updated", device.Hostname, $"Location: {device.Location ?? "(none)"}");
        await db.SaveChangesAsync(http.RequestAborted);
        return Results.NoContent();
    }

    private static async Task<IResult> SetBlockedAsync(Guid id, bool blocked, HttpContext http, ServerDbContext db, TimeProvider time)
    {
        var device = await db.Devices.FirstOrDefaultAsync(d => d.Id == id, http.RequestAborted);
        if (device is null)
        {
            return Results.NotFound();
        }

        device.IsBlocked = blocked;
        db.Audit(time.GetUtcNow(), http.User.CurrentUsername(), blocked ? "device.blocked" : "device.unblocked", device.Hostname);
        await db.SaveChangesAsync(http.RequestAborted);
        return Results.NoContent();
    }

    private static async Task<IResult> ApproveReEnrollmentAsync(Guid id, HttpContext http, ServerDbContext db, TimeProvider time)
    {
        var device = await db.Devices.FirstOrDefaultAsync(d => d.Id == id, http.RequestAborted);
        if (device is null)
        {
            return Results.NotFound();
        }

        if (device.ReEnrollmentRequestedAt is null)
        {
            return Results.Conflict(new { error = "This computer has not asked for a new key." });
        }

        var now = time.GetUtcNow();
        device.ReEnrollmentApprovedUntil = now + AgentEndpoints.ReEnrollmentApprovalWindow;
        db.Audit(now, http.User.CurrentUsername(), "device.re-enrollment-approved", device.Hostname,
            $"Requested from {device.ReEnrollmentRequestedFromIp ?? "unknown address"}");
        await db.SaveChangesAsync(http.RequestAborted);
        return Results.NoContent();
    }

    private static async Task<IResult> DeleteDeviceAsync(Guid id, HttpContext http, ServerDbContext db, TimeProvider time)
    {
        var ct = http.RequestAborted;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Serialize with management task creation and leasing.
        await LabMonitor.Server.Management.ManagementRoles.LockAsync(db, ct);
        var device = await db.Devices.FirstOrDefaultAsync(d => d.Id == id, ct);
        if (device is null)
        {
            return Results.NotFound();
        }

        // Unfinished management work must be completed, canceled or reviewed first; its outcome would be lost.
        string[] finished = ["Succeeded", "Failed", "Canceled", "Expired"];
        if (await db.DeviceTasks.AnyAsync(t => t.DeviceId == id && !finished.Contains(t.State), ct))
        {
            return Results.Conflict(new { error = "This computer has unfinished management tasks. Cancel them or close their review first." });
        }

        // Finished task records go with the computer; the audit log keeps their creation, lease and outcome.
        var tasks = await db.DeviceTasks.Where(t => t.DeviceId == id).ExecuteDeleteAsync(ct);
        db.Devices.Remove(device);
        db.Audit(time.GetUtcNow(), http.User.CurrentUsername(), "device.deleted", device.Hostname,
            "Device and its data removed. It enrolls again if it still runs with a valid enrollment code." + (tasks > 0 ? $" {tasks} finished management task record(s) removed." : ""));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }

    public sealed record SoftwareSummaryRow(string Name, string? Publisher, string? Version, int DeviceCount);

    private static async Task<IResult> SoftwareAsync(ServerDbContext db, CancellationToken ct, string? search = null)
    {
        var term = Text.Clean(search, 100);
        var pattern = term is null ? "%" : $"%{EscapeLike(term)}%";
        var rows = await db.Database.SqlQuery<SoftwareSummaryRow>($"""
            SELECT app->>'name' AS "Name", app->>'publisher' AS "Publisher", app->>'version' AS "Version",
                   count(DISTINCT i.device_id)::int AS "DeviceCount"
            FROM device_inventory i
            CROSS JOIN LATERAL jsonb_array_elements(
                CASE WHEN jsonb_typeof(i.data->'applications') = 'array' THEN i.data->'applications' ELSE '[]'::jsonb END) app
            WHERE i.section = 'software' AND app->>'name' IS NOT NULL AND (app->>'name' ILIKE {pattern} ESCAPE '\' OR COALESCE(app->>'publisher', '') ILIKE {pattern} ESCAPE '\' OR COALESCE(app->>'version', '') ILIKE {pattern} ESCAPE '\')
            GROUP BY 1, 2, 3
            ORDER BY 1, 3
            LIMIT 1000
            """).ToListAsync(ct);
        return Results.Ok(rows);
    }

    public sealed record SoftwareDeviceRow(Guid Id, string Hostname, string? Location, string? Version);

    private static async Task<IResult> SoftwareDevicesAsync(ServerDbContext db, CancellationToken ct, string? name = null)
    {
        var exact = Text.Clean(name, 300);
        if (exact is null)
        {
            return Results.BadRequest(new { error = "name is required" });
        }

        var rows = await db.Database.SqlQuery<SoftwareDeviceRow>($"""
            SELECT DISTINCT d.id AS "Id", d.hostname AS "Hostname", d.location AS "Location", app->>'version' AS "Version"
            FROM device_inventory i
            JOIN devices d ON d.id = i.device_id
            CROSS JOIN LATERAL jsonb_array_elements(
                CASE WHEN jsonb_typeof(i.data->'applications') = 'array' THEN i.data->'applications' ELSE '[]'::jsonb END) app
            WHERE i.section = 'software' AND app->>'name' = {exact}
            ORDER BY 2
            """).ToListAsync(ct);
        return Results.Ok(rows);
    }

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static double? Average(IEnumerable<double?> values)
    {
        var known = values.OfType<double>().ToArray();
        return known.Length == 0 ? null : Math.Round(known.Average(), 1);
    }

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);
}

public sealed record DeviceRow(
    Guid Id,
    string Hostname,
    string Status,
    string? Location,
    string? Manufacturer,
    string? Model,
    string? SerialNumber,
    string? OsName,
    string? OsVersion,
    string? CpuName,
    long? MemoryTotalBytes,
    string? IpAddress,
    string? DiskHealth,
    double? CpuPercent,
    double? MemoryPercent,
    double? MaxDiskUsagePercent,
    DateTimeOffset? LastSeenAt,
    DateTimeOffset? LastHeartbeatAt,
    string AgentVersion,
    string[] StatusReasons,
    int PendingQueueItems,
    int? ClockSkewSeconds,
    DateTimeOffset? ReEnrollmentRequestedAt,
    string? ReEnrollmentRequestedFromIp,
    DateTimeOffset? ReEnrollmentApprovedUntil);

public sealed record ChangeRow(
    long Id,
    Guid DeviceId,
    string Hostname,
    string? Location,
    DateTimeOffset DetectedAt,
    string Category,
    string ChangeType,
    string Subject,
    string? PreviousValue,
    string? CurrentValue,
    string Summary);
