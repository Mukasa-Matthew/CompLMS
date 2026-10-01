// LabMonitor development receiver: a local stand-in for the future central server so the
// agent can be tested end to end. Not for production use (no authentication, no database).
using System.Net;
using System.Text.Json;
using LabMonitor.Core.Contracts;
using LabMonitor.Core.Serialization;
using LabMonitor.DevReceiver;

const long MaxRequestBodyBytes = 16 * 1024 * 1024;

var builder = WebApplication.CreateBuilder(args);
if (string.IsNullOrEmpty(builder.Configuration["urls"]) && string.IsNullOrEmpty(builder.Configuration["ASPNETCORE_URLS"]))
{
    builder.WebHost.UseUrls("http://localhost:5080");
}

builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = MaxRequestBodyBytes);
builder.Logging.AddSimpleConsole(o =>
{
    o.SingleLine = true;
    o.TimestampFormat = "HH:mm:ss ";
});
builder.Services.AddRequestDecompression();
builder.Services.AddSingleton<ReceiverStore>();
builder.Services.AddSingleton<FailureSimulation>();

var app = builder.Build();
var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Receiver");
var store = app.Services.GetRequiredService<ReceiverStore>();
var simulation = app.Services.GetRequiredService<FailureSimulation>();

app.UseRequestDecompression();

// Simulated outage applies to agent API calls only, never to the status/control endpoints.
app.Use(async (context, next) =>
{
    var (status, retryAfter) = simulation.Current;
    if (status != 0 && context.Request.Path.StartsWithSegments("/api"))
    {
        log.LogWarning("Simulating HTTP {Status} for {Path}", status, context.Request.Path);
        context.Response.StatusCode = status;
        if (retryAfter is { } seconds)
        {
            context.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return;
    }

    await next();
});

app.MapGet("/", () => Results.Json(
    new
    {
        service = "LabMonitor development receiver",
        serverTimeUtc = DateTimeOffset.UtcNow,
        outputDirectory = store.Root,
        simulation = new { statusCode = simulation.Current.StatusCode, retryAfterSeconds = simulation.Current.RetryAfterSeconds },
        agents = store.Agents,
    },
    AgentJson.Indented));

app.MapPost("/" + ApiRoutes.Heartbeat, async (HttpRequest request, CancellationToken ct) =>
{
    var (heartbeat, error) = await ReadAsync<HeartbeatRequest>(request, ct);
    if (heartbeat is null || (error ??= PayloadValidator.Validate(heartbeat)) is not null)
    {
        return Reject("heartbeat", error);
    }

    await store.SaveHeartbeatAsync(heartbeat, ct);
    log.LogInformation(
        "Heartbeat  {Host} [{InstallationId}] v{Version} status={Status}{Reasons} queue={Queue} uptime={Uptime}s auth={Auth}",
        heartbeat.Hostname,
        heartbeat.InstallationId,
        heartbeat.AgentVersion,
        heartbeat.Status,
        heartbeat.StatusReasons.Count > 0 ? $" ({string.Join(", ", heartbeat.StatusReasons)})" : "",
        heartbeat.PendingQueueItems,
        heartbeat.UptimeSeconds,
        request.Headers.Authorization.Count > 0 ? "present" : "none");
    return Accept("Heartbeat received.");
});

app.MapPost("/" + ApiRoutes.Inventory, async (HttpRequest request, CancellationToken ct) =>
{
    var (report, error) = await ReadAsync<InventoryReport>(request, ct);
    if (report is null || (error ??= PayloadValidator.Validate(report)) is not null)
    {
        return Reject("inventory", error);
    }

    if (!store.TryRegisterReport(report.ReportId))
    {
        log.LogInformation("Inventory  duplicate report {ReportId} ignored (agent retry).", report.ReportId);
        return Results.Conflict(Ack("Duplicate report; already stored."));
    }

    await store.SaveInventoryAsync(report, ct);
    var detail = report.Section == InventorySection.Hardware ? DescribeHardware(report.Hardware!) : $"{report.Software!.Applications.Count} application(s)";
    log.LogInformation(
        "Inventory  {Host} [{InstallationId}] {Section}: {Detail}; {ChangeCount} change(s), {IssueCount} issue(s), baseline={Baseline}",
        report.Hostname,
        report.InstallationId,
        report.Section,
        detail,
        report.Changes.Count,
        report.Issues.Count,
        report.BaselineFingerprint is null ? "none (first report)" : "yes");
    foreach (var change in report.Changes.Take(50))
    {
        log.LogInformation("    change: {Summary}", change.Summary);
    }

    if (report.Changes.Count > 50)
    {
        log.LogInformation("    ... and {More} more change(s)", report.Changes.Count - 50);
    }

    foreach (var issue in report.Issues)
    {
        log.LogInformation("    issue: {Component}: {Message}", issue.Component, issue.Message);
    }

    return Accept($"{report.Section} inventory stored.");
});

app.MapPost("/" + ApiRoutes.Telemetry, async (HttpRequest request, CancellationToken ct) =>
{
    var (report, error) = await ReadAsync<TelemetryReport>(request, ct);
    if (report is null || (error ??= PayloadValidator.Validate(report)) is not null)
    {
        return Reject("telemetry", error);
    }

    if (!store.TryRegisterReport(report.ReportId))
    {
        return Results.Conflict(Ack("Duplicate report; already stored."));
    }

    await store.SaveTelemetryAsync(report, ct);
    var last = report.Samples[^1];
    log.LogInformation(
        "Telemetry  {Host} [{InstallationId}] {Count} sample(s){Batch}; latest CPU={Cpu}% memory={Memory}% at {Timestamp:HH:mm:ss}",
        report.Hostname,
        report.InstallationId,
        report.Samples.Count,
        report.Samples.Count > 1 ? $" (batch {report.Samples[0].TimestampUtc:HH:mm:ss}-{last.TimestampUtc:HH:mm:ss})" : "",
        last.CpuPercent,
        last.MemoryUsagePercent,
        last.TimestampUtc);
    return Accept("Telemetry stored.");
});

// Runtime failure toggles, e.g. curl -X POST "http://localhost:5080/dev/simulate?status=503&retryAfter=30".
// Restricted to loopback callers even when the receiver listens on the LAN.
app.MapPost("/dev/simulate", (HttpContext context, int status, int? retryAfter) =>
{
    if (!IsLoopback(context))
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    try
    {
        simulation.Set(status, retryAfter);
    }
    catch (ArgumentOutOfRangeException ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }

    log.LogWarning(status == 0 ? "Failure simulation disabled." : "Failure simulation enabled: HTTP {Status}, Retry-After={RetryAfter}", status, retryAfter);
    return Results.Ok(new { statusCode = status, retryAfterSeconds = retryAfter });
});

app.MapDelete("/dev/simulate", (HttpContext context) =>
{
    if (!IsLoopback(context))
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    simulation.Set(0, null);
    log.LogWarning("Failure simulation disabled.");
    return Results.Ok(new { statusCode = 0 });
});

app.Lifetime.ApplicationStarted.Register(() =>
{
    log.LogInformation("Saving payloads to {Directory}", store.Root);
    if (simulation.IsActive)
    {
        log.LogWarning("Failure simulation active: every agent request gets HTTP {Status}.", simulation.Current.StatusCode);
    }
});

app.Run();

static async Task<(T? Payload, string? Error)> ReadAsync<T>(HttpRequest request, CancellationToken ct)
    where T : class
{
    if (!request.HasJsonContentType())
    {
        return (null, "Content-Type must be application/json");
    }

    try
    {
        var payload = await JsonSerializer.DeserializeAsync<T>(request.Body, AgentJson.Options, ct);
        return payload is null ? (null, "empty body") : (payload, null);
    }
    catch (JsonException ex)
    {
        return (null, "invalid JSON: " + ex.Message);
    }
    catch (BadHttpRequestException ex)
    {
        return (null, ex.Message);
    }
}

IResult Reject(string kind, string? error)
{
    log.LogWarning("Rejected {Kind}: {Error}", kind, error);
    return Results.BadRequest(new { error });
}

static IResult Accept(string message) => Results.Json(Ack(message), AgentJson.Options, statusCode: StatusCodes.Status202Accepted);

static ServerAcknowledgement Ack(string message) => new() { Accepted = true, ServerTimeUtc = DateTimeOffset.UtcNow, Message = message };

static string DescribeHardware(LabMonitor.Core.Models.HardwareInventory hw)
{
    var model = string.Join(' ', new[] { hw.Computer?.Manufacturer, hw.Computer?.Model }.Where(s => !string.IsNullOrEmpty(s)));
    var parts = new List<string>
    {
        model.Length > 0 ? model : "unknown model",
        hw.OperatingSystem?.Name ?? "unknown OS",
        "RAM " + LabMonitor.Core.Inventory.ByteSize.Format(hw.Memory?.InstalledBytes ?? hw.Memory?.TotalBytes),
        $"{hw.Storage?.PhysicalDisks.Count ?? 0} disk(s)",
        $"{hw.Storage?.Volumes.Count ?? 0} volume(s)",
        $"{hw.Network?.Adapters.Count ?? 0} adapter(s)",
    };
    return string.Join(", ", parts);
}

static bool IsLoopback(HttpContext context) =>
    context.Connection.RemoteIpAddress is { } address && IPAddress.IsLoopback(address);
