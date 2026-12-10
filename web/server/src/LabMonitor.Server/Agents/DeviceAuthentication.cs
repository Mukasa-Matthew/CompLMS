using LabMonitor.Server.Data;
using LabMonitor.Server.Security;
using Microsoft.EntityFrameworkCore;

namespace LabMonitor.Server.Agents;

/// <summary>
/// Authenticates agent requests by their per-device credential: unknown or missing credential
/// is 401 (the agent discards it and enrolls again), a blocked device is 403 (it backs off).
/// </summary>
public sealed class DeviceAuthenticationFilter(ServerDbContext db, TimeProvider time) : IEndpointFilter
{
    public const string DeviceItemKey = "LabMonitor.Device";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var token = Secrets.ParseBearer(http.Request.Headers.Authorization);
        if (token is null)
        {
            return Results.Unauthorized();
        }

        var hash = Secrets.Hash(token);
        var device = await db.Devices.FirstOrDefaultAsync(d => d.CredentialHash == hash, http.RequestAborted);
        if (device is null)
        {
            return Results.Unauthorized();
        }

        if (device.IsBlocked)
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        device.LastSeenAt = time.GetUtcNow();
        device.LastIpAddress = http.Connection.RemoteIpAddress?.ToString();
        http.Items[DeviceItemKey] = device;
        return await next(context);
    }
}

public static class DeviceHttpContextExtensions
{
    public static Device GetDevice(this HttpContext context) =>
        context.Items[DeviceAuthenticationFilter.DeviceItemKey] as Device
        ?? throw new InvalidOperationException("Device authentication filter did not run.");
}
