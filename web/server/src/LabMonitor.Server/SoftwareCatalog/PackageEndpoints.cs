using LabMonitor.Server.Dashboard;
using LabMonitor.Server.Data;
using LabMonitor.Server.Management;
using Microsoft.EntityFrameworkCore;

namespace LabMonitor.Server.SoftwareCatalog;

public static class PackageEndpoints
{
    public sealed record PackageRequest(string Name, string? Publisher, string? Description);
    public sealed record VersionRequest(Guid ArtifactId, string Version);
    public sealed record ReviewRequest(string? SignatureException);
    public sealed record TestRequest(bool Passed, string? Evidence, Guid? DeviceId);
    public sealed record ReasonRequest(string? Reason);
    public sealed record LicenceRequest(int? Seats);
    public sealed record DeploymentRequest(Guid VersionId, Guid DeviceId, string? Action);

    public static void MapPackageEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/catalog/packages", async (ServerDbContext db, bool? archived, CancellationToken ct) =>
        {
            var packages = await db.SoftwarePackages.AsNoTracking().Where(p => (p.ArchivedAt != null) == (archived ?? false))
                .OrderBy(p => p.Name).Take(500).ToListAsync(ct);
            var ids = packages.Select(p => p.Id).ToList();
            var versions = await db.PackageVersions.AsNoTracking().Where(v => ids.Contains(v.PackageId))
                .Select(v => new { v.PackageId, v.Id, v.Version, v.State, v.CreatedAt }).ToListAsync(ct);
            return Results.Ok(packages.Select(p => new
            {
                p.Id, p.Name, p.Publisher, p.Description, p.CreatedAt, p.CreatedBy, p.ArchivedAt,
                Versions = versions.Where(v => v.PackageId == p.Id).OrderByDescending(v => v.CreatedAt).Select(v => new { v.Id, v.Version, v.State }),
            }));
        }).RequireAuthorization(ManagementPermissions.View);

        api.MapGet("/catalog/packages/{id:guid}", async (Guid id, ServerDbContext db, CancellationToken ct) =>
        {
            var package = await db.SoftwarePackages.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct);
            if (package is null) return Results.NotFound();
            var versions = await db.PackageVersions.AsNoTracking().Where(v => v.PackageId == id).OrderByDescending(v => v.CreatedAt).ToListAsync(ct);
            var artifactIds = versions.Select(v => v.ArtifactId).ToList();
            var artifacts = await db.CatalogArtifacts.AsNoTracking().Where(a => artifactIds.Contains(a.Id))
                .Select(a => new CatalogArtifact
                {
                    Id = a.Id, FileName = a.FileName, ContainerType = a.ContainerType, Sha256 = a.Sha256, Size = a.Size, UploadedBy = a.UploadedBy, State = a.State,
                    AnalysisState = a.AnalysisState, SignatureStatus = a.SignatureStatus, MalwareStatus = a.MalwareStatus, Architecture = a.Architecture, InstallerTechnology = a.InstallerTechnology,
                })
                .ToDictionaryAsync(a => a.Id, ct);
            var targets = versions.Select(v => v.Id.ToString()).Append(id.ToString()).ToList();
            var history = await db.AuditEvents.AsNoTracking().Where(a => a.Target != null && targets.Contains(a.Target) && a.Action.StartsWith("package."))
                .OrderByDescending(a => a.At).Take(200).Select(a => new { a.At, a.Actor, a.Action, a.Target, a.Detail }).ToListAsync(ct);
            return Results.Ok(new
            {
                package.Id, package.Name, package.Publisher, package.Description, package.CreatedAt, package.CreatedBy, package.ArchivedAt, package.LicenseSeats,
                Versions = versions.Select(v =>
                {
                    var artifact = artifacts.GetValueOrDefault(v.ArtifactId);
                    // A version is only deployable while the gate still holds; show why not otherwise.
                    var gate = artifact is null ? "Installer missing." : v.State == VersionStates.Approved ? PackageLifecycle.DeploymentGate(v, artifact) : null;
                    return new
                    {
                        v.Id, v.Version, v.State, v.CreatedAt, v.CreatedBy,
                        Artifact = artifact is null ? null : new { artifact.Id, artifact.FileName, artifact.Sha256, artifact.Size, artifact.State, artifact.AnalysisState, artifact.SignatureStatus, artifact.MalwareStatus, artifact.Architecture, artifact.InstallerTechnology },
                        Profile = new
                        {
                            v.InstallArguments, v.SuccessExitCodes, v.RebootExitCodes, v.TimeoutMinutes, v.MinFreeDiskMb, v.DetectionDisplayName,
                            v.DetectionVersion, v.DetectionVersionMatch, v.UninstallArguments, v.RequiresLicense, v.LicenseNote,
                        },
                        v.ExecutionHash, v.SecurityReviewedAt, v.SecurityReviewedBy, v.ReviewedSignatureStatus, v.ReviewedMalwareStatus, v.SignatureExceptionReason,
                        v.TestedAt, v.TestedBy, v.TestEvidence, v.TestDeviceId, v.LastTestResult, v.ApprovedAt, v.ApprovedBy, v.ApprovedSha256,
                        v.RevokedAt, v.RevokedBy, v.RevokedReason, DeploymentBlocker = gate,
                    };
                }),
                History = history,
            });
        }).RequireAuthorization(ManagementPermissions.View);

        api.MapPost("/catalog/packages", async (PackageRequest request, PackageLifecycle lifecycle, HttpContext http) =>
        {
            var (package, result) = await lifecycle.CreatePackageAsync(request.Name, request.Publisher, request.Description, http.User.CurrentUsername(), http.RequestAborted);
            return package is null ? Error(result) : Results.Ok(new { package.Id, package.Name });
        }).RequireAuthorization(ManagementPermissions.ReviewPackage);
        api.MapPut("/catalog/packages/{id:guid}", async (Guid id, PackageRequest request, PackageLifecycle lifecycle, HttpContext http) =>
            Done(await lifecycle.UpdatePackageAsync(id, request.Name, request.Publisher, request.Description, http.User.CurrentUsername(), http.RequestAborted)))
            .RequireAuthorization(ManagementPermissions.ReviewPackage);
        api.MapPut("/catalog/packages/{id:guid}/licences", async (Guid id, LicenceRequest request, PackageLifecycle lifecycle, HttpContext http) =>
            Done(await lifecycle.SetLicenseSeatsAsync(id, request.Seats, http.User.CurrentUsername(), http.RequestAborted)))
            .RequireAuthorization(ManagementPermissions.ReviewPackage);
        api.MapGet("/catalog/packages/{id:guid}/licences", async (Guid id, ServerDbContext db, CancellationToken ct) =>
        {
            if (!await db.SoftwarePackages.AnyAsync(p => p.Id == id, ct)) return Results.NotFound();
            var use = await LicenseUsage.ForPackageAsync(db, id, ct);
            var ids = use.Installed.Keys.Union(use.Pending).ToList();
            var names = await db.Devices.AsNoTracking().Where(d => ids.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Hostname, ct);
            return Results.Ok(new
            {
                use.Seats, use.Used,
                Computers = ids.Select(d => new { DeviceId = d, Hostname = names.GetValueOrDefault(d), Application = use.Installed.GetValueOrDefault(d), Pending = !use.Installed.ContainsKey(d) })
                    .OrderBy(c => c.Hostname, StringComparer.OrdinalIgnoreCase),
            });
        }).RequireAuthorization(ManagementPermissions.View);
        api.MapPost("/catalog/packages/{id:guid}/archive", async (Guid id, PackageLifecycle lifecycle, HttpContext http) =>
            Done(await lifecycle.ArchivePackageAsync(id, http.User.CurrentUsername(), http.RequestAborted)))
            .RequireAuthorization(ManagementPermissions.ApprovePackage);

        api.MapPost("/catalog/packages/{id:guid}/versions", async (Guid id, VersionRequest request, PackageLifecycle lifecycle, HttpContext http) =>
        {
            var (version, result) = await lifecycle.AddVersionAsync(id, request.ArtifactId, request.Version, http.User.CurrentUsername(), http.RequestAborted);
            return version is null ? Error(result) : Results.Ok(new { version.Id, version.Version, version.State });
        }).RequireAuthorization(ManagementPermissions.ReviewPackage);
        api.MapPut("/catalog/versions/{id:guid}/profile", async (Guid id, InstallProfile profile, PackageLifecycle lifecycle, HttpContext http) =>
            Done(await lifecycle.UpdateProfileAsync(id, profile, http.User.CurrentUsername(), http.RequestAborted)))
            .RequireAuthorization(ManagementPermissions.ReviewPackage);
        api.MapPost("/catalog/versions/{id:guid}/security-review", async (Guid id, ReviewRequest request, PackageLifecycle lifecycle, HttpContext http) =>
            Done(await lifecycle.SecurityReviewAsync(id, request.SignatureException, http.User.CurrentUsername(), http.RequestAborted)))
            .RequireAuthorization(ManagementPermissions.ReviewPackage);
        api.MapPost("/catalog/versions/{id:guid}/ready-for-testing", async (Guid id, PackageLifecycle lifecycle, HttpContext http) =>
            Done(await lifecycle.ReadyForTestingAsync(id, http.User.CurrentUsername(), http.RequestAborted)))
            .RequireAuthorization(ManagementPermissions.ReviewPackage);
        api.MapPost("/catalog/versions/{id:guid}/test-result", async (Guid id, TestRequest request, PackageLifecycle lifecycle, HttpContext http) =>
            Done(await lifecycle.RecordTestAsync(id, request.Passed, request.Evidence, request.DeviceId, http.User.CurrentUsername(), http.RequestAborted)))
            .RequireAuthorization(ManagementPermissions.ReviewPackage);
        api.MapPost("/catalog/versions/{id:guid}/approve", async (Guid id, PackageLifecycle lifecycle, HttpContext http) =>
            Done(await lifecycle.ApproveAsync(id, http.User.CurrentUsername(), http.RequestAborted)))
            .RequireAuthorization(ManagementPermissions.ApprovePackage);
        api.MapPost("/catalog/versions/{id:guid}/revoke", async (Guid id, ReasonRequest request, PackageLifecycle lifecycle, HttpContext http) =>
            Done(await lifecycle.RevokeAsync(id, request.Reason, http.User.CurrentUsername(), http.RequestAborted)))
            .RequireAuthorization(ManagementPermissions.ApprovePackage);
        api.MapPost("/catalog/versions/{id:guid}/archive", async (Guid id, PackageLifecycle lifecycle, HttpContext http) =>
            Done(await lifecycle.ArchiveVersionAsync(id, http.User.CurrentUsername(), http.RequestAborted)))
            .RequireAuthorization(ManagementPermissions.ApprovePackage);
    }

    public static void MapDeploymentEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/catalog/versions/{id:guid}/readiness", async (Guid id, Guid deviceId, string? action, Deployments deployments, CancellationToken ct) =>
            !DeploymentActions.IsValid(action ?? DeploymentActions.Install) ? Results.BadRequest(new { error = "Unknown action." })
            : await deployments.CheckAsync(id, deviceId, ct, action ?? DeploymentActions.Install) is { } readiness ? Results.Ok(readiness) : Results.NotFound())
            .RequireAuthorization(ManagementPermissions.View);
        api.MapPost("/deployments", async (DeploymentRequest request, Deployments deployments, HttpContext http) =>
        {
            var result = await deployments.CreateAsync(request.VersionId, request.DeviceId, http.User.CurrentUsername(), http.RequestAborted, request.Action ?? DeploymentActions.Install);
            return result.Value is { } d ? Results.Ok(new { d.Id, d.TaskId, d.State, d.Action }) : Results.Json(new { error = result.Error }, statusCode: result.StatusCode);
        }).RequireAuthorization(ManagementPermissions.CreateTask);
        api.MapGet("/deployments", async (ServerDbContext db, Guid? deviceId, Guid? versionId, CancellationToken ct) =>
            Results.Ok(await db.SoftwareDeployments.AsNoTracking()
                .Where(d => (deviceId == null || d.DeviceId == deviceId) && (versionId == null || d.PackageVersionId == versionId))
                .OrderByDescending(d => d.CreatedAt).Take(100)
                .Select(d => new
                {
                    d.Id, d.DeviceId, d.PackageVersionId, d.TaskId, d.Action, d.RolloutId, d.CreatedAt, d.CreatedBy, d.ResultCode, d.ResultDetail, d.CompletedAt,
                    Hostname = db.Devices.Where(x => x.Id == d.DeviceId).Select(x => x.Hostname).FirstOrDefault(),
                    Version = db.PackageVersions.Where(v => v.Id == d.PackageVersionId).Select(v => v.Version).FirstOrDefault(),
                    Package = db.SoftwarePackages.Where(p => db.PackageVersions.Any(v => v.Id == d.PackageVersionId && v.PackageId == p.Id)).Select(p => p.Name).FirstOrDefault(),
                    // Until the computer reports, the task state is the live state (queued, delivered, expired, needs review).
                    State = d.CompletedAt != null ? d.State : db.DeviceTasks.Where(t => t.Id == d.TaskId).Select(t => t.State).FirstOrDefault(),
                    Progress = db.DeviceTasks.Where(t => t.Id == d.TaskId).Select(t => t.ProgressMessage).FirstOrDefault(),
                }).ToListAsync(ct)))
            .RequireAuthorization(ManagementPermissions.View);

        api.MapPost("/rollouts", async (RolloutRequest request, Rollouts rollouts, HttpContext http) =>
            Reply(await rollouts.CreateAsync(request, http.User.CurrentUsername(), http.RequestAborted))).RequireAuthorization(ManagementPermissions.CreateTask);
        api.MapPost("/rollouts/{id:guid}/continue", async (Guid id, Rollouts rollouts, HttpContext http) =>
            Reply(await rollouts.ContinueAsync(id, http.User.CurrentUsername(), http.RequestAborted))).RequireAuthorization(ManagementPermissions.CreateTask);
        api.MapPost("/rollouts/{id:guid}/pause", async (Guid id, Rollouts rollouts, HttpContext http) =>
            Reply(await rollouts.PauseAsync(id, http.User.CurrentUsername(), http.RequestAborted))).RequireAuthorization(ManagementPermissions.CreateTask);
        api.MapPost("/rollouts/{id:guid}/cancel", async (Guid id, Rollouts rollouts, HttpContext http) =>
            Reply(await rollouts.CancelAsync(id, http.User.CurrentUsername(), http.RequestAborted))).RequireAuthorization(ManagementPermissions.CreateTask);
        api.MapGet("/rollouts", async (ServerDbContext db, Guid? versionId, CancellationToken ct) =>
            Results.Ok(await db.SoftwareRollouts.AsNoTracking().Where(r => versionId == null || r.PackageVersionId == versionId)
                .OrderByDescending(r => r.CreatedAt).Take(50).Select(r => new
                {
                    r.Id, r.PackageVersionId, r.Action, r.CreatedAt, r.CreatedBy, r.Lab, r.TargetCount, r.CanarySize, r.MaxConcurrent, r.MaxFailures, r.State, r.StateReason, r.CompletedAt,
                    Version = db.PackageVersions.Where(v => v.Id == r.PackageVersionId).Select(v => v.Version).FirstOrDefault(),
                    Counts = db.SoftwareRolloutTargets.Where(t => t.RolloutId == r.Id).GroupBy(t => t.State).Select(g => new { State = g.Key, Count = g.Count() }).ToList(),
                }).ToListAsync(ct)))
            .RequireAuthorization(ManagementPermissions.View);
        api.MapGet("/rollouts/{id:guid}", async (Guid id, ServerDbContext db, CancellationToken ct) =>
        {
            var rollout = await db.SoftwareRollouts.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct);
            if (rollout is null) return Results.NotFound();
            var targets = await db.SoftwareRolloutTargets.AsNoTracking().Where(t => t.RolloutId == id).OrderBy(t => t.Order).Select(t => new
            {
                t.DeviceId, Hostname = db.Devices.Where(d => d.Id == t.DeviceId).Select(d => d.Hostname).FirstOrDefault(), t.Order, t.IsCanary, t.State, t.Detail, t.UpdatedAt,
                Progress = db.SoftwareDeployments.Where(d => d.Id == t.DeploymentId)
                    .Select(d => db.DeviceTasks.Where(k => k.Id == d.TaskId).Select(k => k.ProgressMessage).FirstOrDefault()).FirstOrDefault(),
            }).ToListAsync(ct);
            return Results.Ok(new { rollout, targets });
        }).RequireAuthorization(ManagementPermissions.View);
    }

    private static IResult Reply(DispatchResult<SoftwareRollout> result) =>
        result.Value is { } r ? Results.Ok(new { r.Id, r.State, r.StateReason }) : Results.Json(new { error = result.Error }, statusCode: result.StatusCode);

    private static IResult Done(LifecycleResult result) => result.Error is null ? Results.NoContent() : Error(result);
    private static IResult Error(LifecycleResult result) => Results.Json(new { error = result.Error }, statusCode: result.StatusCode);
}
