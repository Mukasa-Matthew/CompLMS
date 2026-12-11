using System.Text.Json;
using LabMonitor.Server.Data;
using LabMonitor.Server.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LabMonitor.Server.Agents;

/// <summary>
/// The agent API (api/v1/agents/*). Status codes follow the agent's contract: 2xx stored,
/// 409 already stored, 401 unknown credential, 403 blocked, 400 malformed (the agent discards it).
/// </summary>
public static class AgentEndpoints
{
    public const string EnrollRateLimitPolicy = "agent-enroll";

    /// <summary>How long an administrator's approval lets an existing computer receive a new credential.</summary>
    public static readonly TimeSpan ReEnrollmentApprovalWindow = TimeSpan.FromHours(24);
    public const int MaxChangesPerReport = 1000;
    public const int MaxSamplesPerReport = 2000;
    public const long MaxEnrollBodyBytes = 16 * 1024;

    private static readonly JsonSerializerOptions StorageJson = new(JsonSerializerDefaults.Web);

    public static void MapAgentEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/agents").DisableAntiforgery();

        group.MapPost("/enroll", EnrollAsync)
            .RequireRateLimiting(EnrollRateLimitPolicy)
            .WithMetadata(new RequestSizeLimitAttribute(MaxEnrollBodyBytes));

        var authenticated = group.MapGroup("").AddEndpointFilter<DeviceAuthenticationFilter>();
        authenticated.MapPost("/heartbeat", HeartbeatAsync);
        authenticated.MapPost("/inventory", InventoryAsync);
        authenticated.MapPost("/telemetry", TelemetryAsync);
    }

    private static async Task<IResult> EnrollAsync(
        [FromBody] EnrollRequest request,
        HttpContext http,
        ServerDbContext db,
        TimeProvider time,
        ILoggerFactory loggers)
    {
        var logger = loggers.CreateLogger("LabMonitor.Server.Enrollment");
        var hostname = Text.Clean(request.Hostname, 255);
        if (request.InstallationId == Guid.Empty || hostname is null)
        {
            return Results.BadRequest();
        }

        var now = time.GetUtcNow();
        var ip = http.Connection.RemoteIpAddress?.ToString();
        var canonical = Secrets.CanonicalEnrollmentCode(request.EnrollmentCode);
        var code = canonical is null ? null : await FindCodeAsync(db, Secrets.Hash(canonical), http.RequestAborted);
        var device = await db.Devices.FirstOrDefaultAsync(d => d.InstallationId == request.InstallationId, http.RequestAborted);

        // Expiry and the use limit apply to new computers only. An enrolled computer still holds the
        // code it was installed with, often long expired; it must reach the approval step anyway.
        // The code must still exist and not be revoked.
        var approved = device is { IsBlocked: false, ReEnrollmentApprovedUntil: { } approvedUntil } && approvedUntil > now;
        var refusal = code is null ? "unknown"
            : code.RevokedAt is not null ? "revoked"
            : device is null && code.ExpiresAt <= now ? "expired"
            : device is null && code.IsUsedUp ? "used up"
            : null;
        if (refusal is not null || code is null)
        {
            logger.LogWarning("Enrollment refused for {Hostname} from {RemoteIp}: {Reason} enrollment code.", hostname, ip, refusal);
            return Results.Unauthorized();
        }

        if (device is { IsBlocked: true })
        {
            logger.LogWarning("Enrollment refused for blocked device {DeviceId} ({Hostname}).", device.Id, hostname);
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        if (device is not null && !approved)
        {
            // Holding a code and an installation id is not enough to take over an enrolled computer:
            // record the request for an administrator and keep the current credential working.
            // 403 makes the agent keep its data and retry with backoff.
            if (device.ReEnrollmentRequestedAt is null)
            {
                db.Audit(now, "agent", "device.re-enrollment-requested", device.Hostname, $"From {hostname} at {ip ?? "unknown address"}");
            }

            device.ReEnrollmentRequestedAt = now;
            device.ReEnrollmentRequestedFromIp = Text.Clean(ip, 64);
            await db.SaveChangesAsync(http.RequestAborted);
            logger.LogWarning(
                "Re-enrollment of device {DeviceId} ({Hostname}) from {RemoteIp} is waiting for administrator approval.", device.Id, hostname, ip);
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        var credential = Secrets.NewDeviceCredential();
        if (device is null)
        {
            device = new Device
            {
                Id = Guid.NewGuid(),
                InstallationId = request.InstallationId,
                PreviousInstallationId = request.PreviousInstallationId,
                Hostname = hostname,
                AgentVersion = Text.Clean(request.AgentVersion, 50) ?? "unknown",
                CredentialHash = Secrets.Hash(credential),
                CredentialIssuedAt = now,
                EnrolledAt = now,
                EnrollmentCodeId = code.Id,
                LastSeenAt = now,
                LastIpAddress = ip,
            };

            var predecessor = request.PreviousInstallationId is { } previous
                ? await db.Devices.AsNoTracking().FirstOrDefaultAsync(d => d.InstallationId == previous, http.RequestAborted)
                : null;
            // An enrollment code represents the lab/group selected by the administrator.
            // Preserve an existing group for a cloned/replaced installation; otherwise use
            // the code label so newly enrolled PCs are grouped immediately.
            device.Location = predecessor?.Location ?? code.Label;
            code.UseCount++;
            db.Devices.Add(device);
            db.Audit(now, "agent", "device.enrolled", hostname, predecessor is null
                ? $"Enrolled with code \"{code.Label}\""
                : $"Enrolled with code \"{code.Label}\"; identity copied from {predecessor.Hostname} (disk image clone or hardware change)");
        }
        else
        {
            device.CredentialHash = Secrets.Hash(credential);
            device.CredentialIssuedAt = now;
            device.ReEnrollmentRequestedAt = null;
            device.ReEnrollmentRequestedFromIp = null;
            device.ReEnrollmentApprovedUntil = null;
            device.Hostname = hostname;
            device.AgentVersion = Text.Clean(request.AgentVersion, 50) ?? device.AgentVersion;
            device.LastSeenAt = now;
            device.LastIpAddress = ip;
            db.Audit(now, "agent", "device.re-enrolled", hostname, $"New credential issued after approval (code \"{code.Label}\")");
        }

        code.LastUsedAt = now;
        await db.SaveChangesAsync(http.RequestAborted);
        logger.LogInformation("Device {DeviceId} ({Hostname}) enrolled from {RemoteIp}.", device.Id, hostname, ip);

        http.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new EnrollResponse(device.Id.ToString(), "Bearer", credential));
    }

    private static Task<EnrollmentCodeRecord?> FindCodeAsync(ServerDbContext db, byte[] hash, CancellationToken cancellationToken) =>
        db.EnrollmentCodes.FirstOrDefaultAsync(c => c.CodeHash == hash, cancellationToken);

    private static async Task<IResult> HeartbeatAsync(
        [FromBody] HeartbeatRequest request,
        HttpContext http,
        ServerDbContext db,
        TimeProvider time)
    {
        var device = http.GetDevice();
        var now = time.GetUtcNow();
        UpdateHeader(device, request.Hostname, request.AgentVersion);
        device.LastHeartbeatAt = now;
        device.ReportedScanSeconds = int.TryParse(http.Request.Headers["X-LabMonitor-Scan-Seconds"], out var seconds)
            && seconds is >= 60 and <= 604800 ? seconds : null;
        if (device.ReportedScanSeconds.HasValue)
        {
            var policy = await db.ScanPolicies.FindAsync([device.Location ?? ""], http.RequestAborted);
            http.Response.Headers["X-LabMonitor-Scan-Minutes"] = (policy?.Minutes ?? 0).ToString();
        }
        device.ClockSkewSeconds = request.TimestampUtc is { } sent
            ? (int)Math.Clamp((sent - now).TotalSeconds, int.MinValue, int.MaxValue)
            : null;
        device.UptimeSeconds = Math.Max(0, request.UptimeSeconds);
        device.HealthStatus = request.Status is "healthy" or "degraded" ? request.Status : null;
        device.StatusReasons = (request.StatusReasons ?? [])
            .Select(r => Text.Clean(r, 64))
            .OfType<string>()
            .Take(10)
            .ToArray();
        device.PendingQueueItems = Math.Max(0, request.PendingQueueItems);

        await db.SaveChangesAsync(http.RequestAborted);
        return Results.Ok(new AgentAcknowledgement(true, now));
    }

    private static async Task<IResult> InventoryAsync(
        [FromBody] InventoryReport report,
        HttpContext http,
        ServerDbContext db,
        TimeProvider time,
        ILoggerFactory loggers)
    {
        var device = http.GetDevice();
        var now = time.GetUtcNow();
        var section = report.Section?.ToLowerInvariant();
        var data = section switch
        {
            "hardware" => report.Hardware,
            "software" => report.Software,
            _ => null,
        };
        if (report.ReportId == Guid.Empty || data is not { ValueKind: JsonValueKind.Object } snapshot)
        {
            return Results.BadRequest();
        }

        if (await db.ProcessedReports.AnyAsync(r => r.ReportId == report.ReportId, http.RequestAborted))
        {
            return Results.Conflict();
        }

        db.ProcessedReports.Add(new ProcessedReport { ReportId = report.ReportId, DeviceId = device.Id, Kind = $"inventory-{section}", ReceivedAt = now });
        UpdateHeader(device, report.Hostname, report.AgentVersion);

        // Queued reports can arrive out of order; an older snapshot never replaces a newer one.
        var collectedAt = ToServerClock(device, report.CollectedAtUtc);
        var current = await db.Inventories.FindAsync([device.Id, section!], http.RequestAborted);
        if (current is null || collectedAt >= current.CollectedAt)
        {
            if (current is null)
            {
                current = new DeviceInventory { DeviceId = device.Id, Section = section!, Fingerprint = "", Data = "{}", Issues = "[]" };
                db.Inventories.Add(current);
            }

            current.CollectedAt = collectedAt;
            current.ReceivedAt = now;
            current.Fingerprint = Text.Clean(report.Fingerprint, 100) ?? "";
            current.Data = snapshot.GetRawText();
            current.Issues = report.Issues is { ValueKind: JsonValueKind.Array } issues ? issues.GetRawText() : "[]";

            var summarized = section == "hardware"
                ? InventorySummary.ApplyHardware(device, snapshot, collectedAt)
                : InventorySummary.ApplySoftware(device, snapshot, collectedAt);
            if (!summarized)
            {
                loggers.CreateLogger("LabMonitor.Server.Inventory")
                    .LogWarning("Inventory {Section} of device {DeviceId} has an unexpected shape; stored without summary.", section, device.Id);
            }
        }

        foreach (var change in (report.Changes ?? []).Take(MaxChangesPerReport))
        {
            var summary = Text.Clean(change.Summary, 500);
            var subject = Text.Clean(change.Subject, 200);
            if (summary is null || subject is null)
            {
                continue;
            }

            db.Changes.Add(new InventoryChangeRecord
            {
                DeviceId = device.Id,
                DetectedAt = collectedAt,
                Category = Text.Clean(change.Category, 30) ?? "unknown",
                ChangeType = Text.Clean(change.ChangeType, 20) ?? "changed",
                Subject = subject,
                PreviousValue = Text.Clean(change.PreviousValue, 300),
                CurrentValue = Text.Clean(change.CurrentValue, 300),
                Summary = summary,
            });
        }

        return await SaveReportAsync(db, now, http.RequestAborted);
    }

    private static async Task<IResult> TelemetryAsync(
        [FromBody] TelemetryReport report,
        HttpContext http,
        ServerDbContext db,
        TimeProvider time,
        IOptions<ServerOptions> options)
    {
        var device = http.GetDevice();
        var now = time.GetUtcNow();
        var ct = http.RequestAborted;
        if (report.ReportId == Guid.Empty)
        {
            return Results.BadRequest();
        }

        for (var attempt = 1; ; attempt++)
        {
            // 409 only for a report id already stored. Samples already stored are skipped instead:
            // the agent re-sends a merged batch under a new id when an acknowledgement was lost.
            if (await db.ProcessedReports.AnyAsync(r => r.ReportId == report.ReportId, ct))
            {
                return Results.Conflict();
            }

            await AddTelemetryAsync(report, device, db, now, options.Value, ct);
            try
            {
                await db.SaveChangesAsync(ct);
                return Results.Ok(new AgentAcknowledgement(true, now));
            }
            catch (DbUpdateException ex) when (ex.IsUniqueViolation())
            {
                if (attempt > 1)
                {
                    // Still racing another upload: ask the agent to retry later rather than discard new samples.
                    return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
                }

                // A concurrent upload stored some of these samples (or this report) first: start over.
                db.ChangeTracker.Clear();
                device = await db.Devices.FirstAsync(d => d.Id == device.Id, ct);
                device.LastSeenAt = now;
                device.LastIpAddress = http.Connection.RemoteIpAddress?.ToString();
            }
        }
    }

    private static async Task AddTelemetryAsync(
        TelemetryReport report, Device device, ServerDbContext db, DateTimeOffset now, ServerOptions options, CancellationToken ct)
    {
        db.ProcessedReports.Add(new ProcessedReport { ReportId = report.ReportId, DeviceId = device.Id, Kind = "telemetry", ReceivedAt = now });
        UpdateHeader(device, report.Hostname, report.AgentVersion);

        var samples = (report.Samples ?? []).Take(MaxSamplesPerReport).ToList();
        var stored = new HashSet<DateTimeOffset>();
        if (samples.Count > 0)
        {
            var first = ToStoredPrecision(samples.Min(s => s.TimestampUtc));
            var last = ToStoredPrecision(samples.Max(s => s.TimestampUtc));
            var existing = await db.Telemetry
                .Where(t => t.DeviceId == device.Id && t.DeviceTimestamp >= first && t.DeviceTimestamp <= last)
                .Select(t => t.DeviceTimestamp!.Value)
                .ToListAsync(ct);
            stored.UnionWith(existing);
        }

        var oldest = now.AddDays(-options.TelemetryRetentionDays);
        var newest = now.AddMinutes(10);
        TelemetrySample? latest = null;
        foreach (var sample in samples)
        {
            var timestamp = ToServerClock(device, sample.TimestampUtc);
            var deviceTimestamp = ToStoredPrecision(sample.TimestampUtc);
            if (timestamp < oldest || timestamp > newest || !stored.Add(deviceTimestamp))
            {
                continue;
            }

            var disks = (sample.Disks ?? []).Take(26)
                .Select(d => new { name = Text.Clean(d.Name, 20), totalBytes = Text.ToInt64(d.TotalBytes), freeBytes = Text.ToInt64(d.FreeBytes), usagePercent = Text.Percent(d.UsagePercent) })
                .ToArray();
            var row = new TelemetrySample
            {
                DeviceId = device.Id,
                Timestamp = timestamp,
                DeviceTimestamp = deviceTimestamp,
                CpuPercent = Text.Percent(sample.CpuPercent),
                MemoryPercent = Text.Percent(sample.MemoryUsagePercent),
                MemoryTotalBytes = Text.ToInt64(sample.MemoryTotalBytes),
                MemoryAvailableBytes = Text.ToInt64(sample.MemoryAvailableBytes),
                UptimeSeconds = Math.Max(0, sample.UptimeSeconds),
                MaxDiskUsagePercent = disks.Max(d => d.usagePercent),
                Disks = JsonSerializer.Serialize(disks, StorageJson),
            };
            db.Telemetry.Add(row);
            if (latest is null || row.Timestamp > latest.Timestamp)
            {
                latest = row;
            }
        }

        if (latest is not null && (device.LastTelemetryAt is null || latest.Timestamp > device.LastTelemetryAt))
        {
            device.LastTelemetryAt = latest.Timestamp;
            device.CpuPercent = latest.CpuPercent;
            device.MemoryPercent = latest.MemoryPercent;
            device.MaxDiskUsagePercent = latest.MaxDiskUsagePercent;
        }
    }

    /// <summary>
    /// PostgreSQL keeps microseconds; .NET times carry 100 ns ticks. Comparing at the stored
    /// precision makes a re-sent sample match the row already in the database.
    /// </summary>
    public static DateTimeOffset ToStoredPrecision(DateTimeOffset value) =>
        new(value.UtcTicks - (value.UtcTicks % 10), TimeSpan.Zero);

    /// <summary>Shifts a device timestamp by the clock offset measured at the last heartbeat, when it is significant.</summary>
    public static DateTimeOffset ToServerClock(Device device, DateTimeOffset deviceTime) =>
        device.ClockSkewSeconds is { } skew && Math.Abs(skew) > 120 ? deviceTime.AddSeconds(-skew) : deviceTime;

    private static void UpdateHeader(Device device, string? hostname, string? agentVersion)
    {
        device.Hostname = Text.Clean(hostname, 255) ?? device.Hostname;
        device.AgentVersion = Text.Clean(agentVersion, 50) ?? device.AgentVersion;
    }

    private static async Task<IResult> SaveReportAsync(ServerDbContext db, DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return Results.Ok(new AgentAcknowledgement(true, now));
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
            // The same report arrived twice concurrently; the other request stored it.
            return Results.Conflict();
        }
    }
}
