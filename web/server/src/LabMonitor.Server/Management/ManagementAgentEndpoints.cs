using LabMonitor.Server.Agents;
using Microsoft.AspNetCore.Mvc;

namespace LabMonitor.Server.Management;

/// <summary>
/// Outbound-only agent management API, authenticated by the existing per-device credential.
/// Every operation is bound to the authenticated device; a mismatch is a 409, never a hint.
/// </summary>
public static class ManagementAgentEndpoints
{
    private const long MaxBodyBytes = 16 * 1024;

    public static void MapManagementAgentEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/agents/management").DisableAntiforgery()
            .AddEndpointFilter<DeviceAuthenticationFilter>()
            .WithMetadata(new RequestSizeLimitAttribute(MaxBodyBytes));

        group.MapPost("/poll", async ([FromBody] ManagementPollRequest request, HttpContext http, ManagementDispatch dispatch) =>
            await dispatch.PollAsync(http.GetDevice(), request, http.RequestAborted) is { } lease ? Results.Ok(lease) : Results.NoContent());
        group.MapPost("/tasks/{id:guid}/ack", async (Guid id, [FromBody] TaskLeaseRequest request, HttpContext http, ManagementDispatch dispatch) =>
            await dispatch.AcknowledgeAsync(http.GetDevice(), id, request.LeaseId, http.RequestAborted) ? Results.Ok() : Results.Conflict());
        group.MapPost("/tasks/{id:guid}/progress", async (Guid id, [FromBody] TaskProgressRequest request, HttpContext http, ManagementDispatch dispatch) =>
            await dispatch.ProgressAsync(http.GetDevice(), id, request, http.RequestAborted) ? Results.Ok() : Results.Conflict());
        // The installer for a leased InstallSoftware task. Agents accept it only if it matches the signed hash.
        group.MapPost("/tasks/{id:guid}/artifact", async (Guid id, [FromBody] TaskLeaseRequest request, HttpContext http, SoftwareCatalog.Deployments deployments) =>
        {
            var (path, artifact, error) = await deployments.ArtifactForAsync(http.GetDevice(), id, request.LeaseId, http.RequestAborted);
            if (path is null || artifact is null) return Results.Json(new { error }, statusCode: StatusCodes.Status409Conflict);
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers["X-Content-SHA256"] = artifact.Sha256;
            return Results.File(path, "application/octet-stream", enableRangeProcessing: false);
        });
        group.MapPost("/tasks/{id:guid}/result", async (Guid id, [FromBody] TaskResultRequest request, HttpContext http, ManagementDispatch dispatch) =>
        {
            var result = await dispatch.ResultAsync(http.GetDevice(), id, request, http.RequestAborted);
            return result.Value is not null ? Results.Ok() : Results.StatusCode(result.StatusCode);
        });
    }
}
