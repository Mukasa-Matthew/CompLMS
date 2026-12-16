using LabMonitor.Server.Data;
using LabMonitor.Server.Management;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LabMonitor.Server.SoftwareCatalog;

/// <summary>
/// One approved version installed on (or removed from) several computers in stages: a small canary
/// group first, an operator's go-ahead, then waves limited by <see cref="MaxConcurrent"/>. Too many
/// failures pause it. Every computer is checked again, as a single deployment, when its turn comes.
/// </summary>
public sealed class SoftwareRollout
{
    public Guid Id { get; set; }
    public Guid PackageVersionId { get; set; }
    public string Action { get; set; } = DeploymentActions.Install;
    public DateTimeOffset CreatedAt { get; set; }
    public required string CreatedBy { get; set; }
    public string? Lab { get; set; }
    public int TargetCount { get; set; }
    public int CanarySize { get; set; }
    public int MaxConcurrent { get; set; }
    /// <summary>The rollout pauses once this many computers have failed.</summary>
    public int MaxFailures { get; set; }
    /// <summary>Failures an operator has already reviewed by continuing; the limit counts failures after these.</summary>
    public int AcknowledgedFailures { get; set; }
    public string State { get; set; } = RolloutStates.Canary;
    public string? StateReason { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}

public sealed class SoftwareRolloutTarget
{
    public Guid Id { get; set; }
    public Guid RolloutId { get; set; }
    public Guid DeviceId { get; set; }
    public int Order { get; set; }
    public bool IsCanary { get; set; }
    public string State { get; set; } = RolloutTargetStates.Pending;
    public Guid? DeploymentId { get; set; }
    public string? Detail { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public static class RolloutStates
{
    public const string Canary = "Canary";
    /// <summary>The canary group succeeded; an operator must continue.</summary>
    public const string AwaitingApproval = "AwaitingApproval";
    public const string Running = "Running";
    public const string Paused = "Paused";
    public const string Completed = "Completed";
    public const string Canceled = "Canceled";
    public static readonly string[] Active = [Canary, Running];
}

public static class RolloutTargetStates
{
    public const string Pending = "Pending";
    public const string Queued = "Queued";
    public const string Succeeded = "Succeeded";
    public const string Failed = "Failed";
    /// <summary>Its turn came but a readiness check blocked it; nothing was sent.</summary>
    public const string Skipped = "Skipped";
    public const string Canceled = "Canceled";
}

public sealed record RolloutRequest(
    Guid VersionId, string? Action, List<Guid>? DeviceIds, string? Lab, int CanarySize, int MaxConcurrent, int MaxFailures, int ConfirmCount);

public sealed class Rollouts(ServerDbContext db, Deployments deployments, TimeProvider time, IOptions<ServerOptions> options, ManagementKeyStore keys)
{
    public const int MaxTargets = 500;
    public const int MaxCanary = 20;
    public const int MaxConcurrentLimit = 50;

    public async Task<DispatchResult<SoftwareRollout>> CreateAsync(RolloutRequest request, string actor, CancellationToken ct)
    {
        var action = request.Action ?? DeploymentActions.Install;
        if (!DeploymentActions.IsValid(action)) return DispatchResult<SoftwareRollout>.Fail(400, "Unknown action.");
        if ((request.DeviceIds is { Count: > 0 }) == !string.IsNullOrWhiteSpace(request.Lab))
            return DispatchResult<SoftwareRollout>.Fail(400, "Choose either computers or a lab.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await Deployments.LockAsync(db, ct);
        var version = await db.PackageVersions.AsNoTracking().SingleOrDefaultAsync(v => v.Id == request.VersionId, ct);
        if (version is null) return DispatchResult<SoftwareRollout>.Fail(404, "Package version not found.");

        var lab = request.Lab?.Trim();
        var ids = request.DeviceIds?.Distinct().ToList() ?? [];
        if (ids.Count > MaxTargets) return DispatchResult<SoftwareRollout>.Fail(400, $"At most {MaxTargets} computers per rollout.");
        var targets = lab is null
            ? await db.Devices.AsNoTracking().Where(d => ids.Contains(d.Id)).ToListAsync(ct)
            : await db.Devices.AsNoTracking().Where(d => d.Location == lab).Take(MaxTargets + 1).ToListAsync(ct);
        if (lab is null && targets.Count != ids.Count) return DispatchResult<SoftwareRollout>.Fail(404, "One or more computers were not found.");
        if (targets.Count == 0) return DispatchResult<SoftwareRollout>.Fail(404, "No computers in this lab.");
        if (targets.Count > MaxTargets) return DispatchResult<SoftwareRollout>.Fail(400, $"At most {MaxTargets} computers per rollout.");
        if (request.ConfirmCount != targets.Count)
            return DispatchResult<SoftwareRollout>.Fail(400, $"Confirmation does not match: this rollout affects {targets.Count} computer(s).");
        if (request.CanarySize < 1 || request.CanarySize > Math.Min(MaxCanary, targets.Count))
            return DispatchResult<SoftwareRollout>.Fail(400, $"The first group must be between 1 and {Math.Min(MaxCanary, targets.Count)} computer(s).");
        if (request.MaxConcurrent < 1 || request.MaxConcurrent > MaxConcurrentLimit)
            return DispatchResult<SoftwareRollout>.Fail(400, $"At most 1–{MaxConcurrentLimit} computers may run at the same time.");
        if (request.MaxFailures < 1 || request.MaxFailures > targets.Count)
            return DispatchResult<SoftwareRollout>.Fail(400, $"The failure limit must be between 1 and {targets.Count}.");
        if (action == DeploymentActions.Install && await LicenseUsage.ForPackageAsync(db, version.PackageId, ct) is { Seats: { } seats } licences)
        {
            var needed = targets.Count(d => !licences.Uses(d.Id));
            if (licences.Used + needed > seats)
                return DispatchResult<SoftwareRollout>.Fail(409, $"This rollout needs {needed} more licence(s), but only {Math.Max(0, seats - licences.Used)} of {seats} are free.");
        }
        if (await Blocker(version, action, ct) is { } blocked) return DispatchResult<SoftwareRollout>.Fail(409, blocked);

        var now = time.GetUtcNow();
        var rollout = new SoftwareRollout
        {
            Id = Guid.NewGuid(), PackageVersionId = version.Id, Action = action, CreatedAt = now, CreatedBy = actor, Lab = lab, TargetCount = targets.Count,
            CanarySize = request.CanarySize, MaxConcurrent = request.MaxConcurrent, MaxFailures = request.MaxFailures, UpdatedAt = now,
        };
        // Computers seen recently go first, so the canary group reports back quickly.
        var ordered = targets.OrderByDescending(d => d.LastSeenAt >= now - Deployments.OnlineWindow).ThenBy(d => d.Hostname, StringComparer.OrdinalIgnoreCase).ToList();
        db.SoftwareRollouts.Add(rollout);
        for (var i = 0; i < ordered.Count; i++)
            db.SoftwareRolloutTargets.Add(new SoftwareRolloutTarget
            {
                Id = Guid.NewGuid(), RolloutId = rollout.Id, DeviceId = ordered[i].Id, Order = i, IsCanary = i < request.CanarySize, UpdatedAt = now,
            });
        var package = await db.SoftwarePackages.AsNoTracking().Where(p => p.Id == version.PackageId).Select(p => p.Name).SingleAsync(ct);
        db.Audit(now, actor, "rollout.created", lab ?? $"{targets.Count} computer(s)",
            $"{action} {package} {version.Version} ({rollout.Id}): first group {request.CanarySize}, {request.MaxConcurrent} at a time, pause after {request.MaxFailures} failure(s)");
        await db.SaveChangesAsync(ct);
        await AdvanceLockedAsync(rollout, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return DispatchResult<SoftwareRollout>.Ok(rollout);
    }

    /// <summary>Moves every active rollout forward: records results, applies the failure limit and releases the next computers.</summary>
    public async Task AdvanceAllAsync(CancellationToken ct)
    {
        var active = await db.SoftwareRollouts.AsNoTracking().Where(r => RolloutStates.Active.Contains(r.State)).Select(r => r.Id).ToListAsync(ct);
        foreach (var id in active) await ChangeAsync(id, "system", null, ct);
    }

    public Task<DispatchResult<SoftwareRollout>> ContinueAsync(Guid id, string actor, CancellationToken ct) => ChangeAsync(id, actor, r =>
        r.State is RolloutStates.AwaitingApproval or RolloutStates.Paused ? (RolloutStates.Running, "rollout.continued") : null, ct);

    public Task<DispatchResult<SoftwareRollout>> PauseAsync(Guid id, string actor, CancellationToken ct) => ChangeAsync(id, actor, r =>
        r.State is RolloutStates.Canary or RolloutStates.Running or RolloutStates.AwaitingApproval ? (RolloutStates.Paused, "rollout.paused") : null, ct);

    public Task<DispatchResult<SoftwareRollout>> CancelAsync(Guid id, string actor, CancellationToken ct) => ChangeAsync(id, actor, r =>
        r.State is not (RolloutStates.Completed or RolloutStates.Canceled) ? (RolloutStates.Canceled, "rollout.canceled") : null, ct);

    private async Task<DispatchResult<SoftwareRollout>> ChangeAsync(Guid id, string actor, Func<SoftwareRollout, (string State, string Audit)?>? change, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await Deployments.LockAsync(db, ct);
        var rollout = await db.SoftwareRollouts.SingleOrDefaultAsync(r => r.Id == id, ct);
        if (rollout is null) return DispatchResult<SoftwareRollout>.Fail(404, "Rollout not found.");
        var now = time.GetUtcNow();
        if (change is not null)
        {
            if (change(rollout) is not { } next) return DispatchResult<SoftwareRollout>.Fail(409, $"A {rollout.State} rollout cannot do that.");
            rollout.State = next.State;
            rollout.StateReason = next.State == RolloutStates.Paused ? $"Paused by {actor}." : null;
            rollout.UpdatedAt = now;
            db.Audit(now, actor, next.Audit, rollout.Id.ToString());
            if (next.State == RolloutStates.Canceled) await CancelRemainingAsync(rollout, now, ct);
            if (next.State == RolloutStates.Running)
                rollout.AcknowledgedFailures = await db.SoftwareRolloutTargets.CountAsync(t => t.RolloutId == id && t.State == RolloutTargetStates.Failed, ct);
        }
        await AdvanceLockedAsync(rollout, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return DispatchResult<SoftwareRollout>.Ok(rollout);
    }

    private async Task CancelRemainingAsync(SoftwareRollout rollout, DateTimeOffset now, CancellationToken ct)
    {
        rollout.CompletedAt = now;
        var queue = new TaskQueue(db);
        foreach (var target in await db.SoftwareRolloutTargets.Where(t => t.RolloutId == rollout.Id && (t.State == RolloutTargetStates.Pending || t.State == RolloutTargetStates.Queued)).ToListAsync(ct))
        {
            if (target.State == RolloutTargetStates.Pending)
            {
                Finish(target, RolloutTargetStates.Canceled, "Canceled before its turn.", now);
                continue;
            }
            // Only tasks not yet picked up can be withdrawn; one already running finishes and is recorded.
            var taskId = await db.SoftwareDeployments.Where(d => d.Id == target.DeploymentId).Select(d => d.TaskId).SingleAsync(ct);
            if (await queue.CancelQueuedAsync(taskId, now, ct)) Finish(target, RolloutTargetStates.Canceled, "Withdrawn before the computer collected it.", now);
        }
    }

    /// <summary>Caller holds the deployment locks inside a transaction.</summary>
    private async Task AdvanceLockedAsync(SoftwareRollout rollout, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var targets = await db.SoftwareRolloutTargets.Where(t => t.RolloutId == rollout.Id).OrderBy(t => t.Order).ToListAsync(ct);
        await SyncAsync(targets, now, ct);
        if (rollout.State is RolloutStates.Completed or RolloutStates.Canceled) return;

        if (Decide(rollout, targets) is { } transition)
        {
            Transition(rollout, transition.State, transition.Reason, now);
            return;
        }
        if (rollout.State is not (RolloutStates.Canary or RolloutStates.Running)) return;

        var version = await db.PackageVersions.AsNoTracking().SingleAsync(v => v.Id == rollout.PackageVersionId, ct);
        if (await Blocker(version, rollout.Action, ct) is { } blocked)
        {
            // A revoked version or a management stop pauses everything; computers are not skipped one by one.
            Transition(rollout, RolloutStates.Paused, "Paused: " + blocked, now);
            return;
        }
        var status = await new ManagementRecovery(db, time, options, keys).GetStatusAsync(ct);
        var capacity = Capacity(rollout, targets);
        foreach (var target in Eligible(rollout, targets))
        {
            if (capacity <= 0) break;
            var (deployment, readiness) = await deployments.QueueForRolloutAsync(rollout.PackageVersionId, target.DeviceId, status, rollout.CreatedBy, rollout.Action, rollout.Id, ct);
            if (deployment is null)
            {
                // A computer that is not ready is skipped without using a slot.
                Finish(target, RolloutTargetStates.Skipped, string.Join(" ", readiness.Checks.Where(c => c.Status == ReadinessCheck.Fail).Select(c => c.Detail)), now);
                continue;
            }
            target.State = RolloutTargetStates.Queued;
            target.DeploymentId = deployment.Id;
            target.UpdatedAt = now;
            capacity--;
        }
        if (Decide(rollout, targets) is { } after) Transition(rollout, after.State, after.Reason, now);
    }

    /// <summary>The state change the current target results call for, if any. Pure, so the rules are testable on their own.</summary>
    internal static (string State, string? Reason)? Decide(SoftwareRollout rollout, IReadOnlyList<SoftwareRolloutTarget> targets)
    {
        if (rollout.State is not (RolloutStates.Canary or RolloutStates.Running)) return null;
        var failed = targets.Count(t => t.State == RolloutTargetStates.Failed) - rollout.AcknowledgedFailures;
        if (failed >= rollout.MaxFailures)
            return (RolloutStates.Paused, $"Paused automatically: {failed} computer(s) failed (limit {rollout.MaxFailures}).");
        static bool Open(SoftwareRolloutTarget t) => t.State is RolloutTargetStates.Pending or RolloutTargetStates.Queued;
        if (rollout.State == RolloutStates.Canary)
        {
            var canary = targets.Where(t => t.IsCanary).ToList();
            if (canary.Any(Open)) return null;
            var canaryFailed = canary.Count(t => t.State == RolloutTargetStates.Failed);
            if (canaryFailed > 0) return (RolloutStates.Paused, $"Paused: {canaryFailed} computer(s) in the first group failed. Review them before continuing.");
            if (canary.All(t => t.State != RolloutTargetStates.Succeeded))
                return (RolloutStates.Paused, "Paused: no computer in the first group installed successfully, so there is no evidence yet. Review them before continuing.");
            return targets.Any(Open) ? (RolloutStates.AwaitingApproval, "The first group finished. Check the results, then continue.") : (RolloutStates.Completed, null);
        }
        return targets.Any(Open) ? null : (RolloutStates.Completed, null);
    }

    /// <summary>Computers whose turn it is, in order: only the canary group until an operator continues.</summary>
    internal static IEnumerable<SoftwareRolloutTarget> Eligible(SoftwareRollout rollout, IReadOnlyList<SoftwareRolloutTarget> targets) =>
        targets.Where(t => t.State == RolloutTargetStates.Pending && (rollout.State == RolloutStates.Running || t.IsCanary)).OrderBy(t => t.Order);

    internal static int Capacity(SoftwareRollout rollout, IReadOnlyList<SoftwareRolloutTarget> targets) =>
        Math.Max(0, rollout.MaxConcurrent - targets.Count(t => t.State == RolloutTargetStates.Queued));

    /// <summary>Copies finished deployments onto their targets. A task that expired or needs review counts as a failure.</summary>
    private async Task SyncAsync(List<SoftwareRolloutTarget> targets, DateTimeOffset now, CancellationToken ct)
    {
        var queued = targets.Where(t => t.State == RolloutTargetStates.Queued && t.DeploymentId is not null).ToList();
        if (queued.Count == 0) return;
        var ids = queued.Select(t => t.DeploymentId!.Value).ToList();
        var rows = await db.SoftwareDeployments.AsNoTracking().Where(d => ids.Contains(d.Id))
            .Select(d => new { d.Id, d.State, d.ResultCode, d.ResultDetail, d.CompletedAt, TaskState = db.DeviceTasks.Where(t => t.Id == d.TaskId).Select(t => t.State).FirstOrDefault() })
            .ToDictionaryAsync(d => d.Id, ct);
        foreach (var target in queued)
        {
            if (!rows.TryGetValue(target.DeploymentId!.Value, out var d)) continue;
            if (d.CompletedAt is not null)
                Finish(target, d.State == TaskStates.Succeeded ? RolloutTargetStates.Succeeded : RolloutTargetStates.Failed, $"{d.ResultCode}: {d.ResultDetail}", now);
            else if (d.TaskState is TaskStates.Expired or TaskStates.NeedsReview or TaskStates.Failed)
                Finish(target, RolloutTargetStates.Failed, d.TaskState == TaskStates.Expired ? "The computer did not collect the task in time." : $"Task {d.TaskState}.", now);
            else if (d.TaskState == TaskStates.Canceled)
                Finish(target, RolloutTargetStates.Canceled, "The task was canceled.", now);
        }
    }

    /// <summary>Reasons the whole rollout cannot proceed, as opposed to one computer being unready.</summary>
    private async Task<string?> Blocker(PackageVersion version, string action, CancellationToken ct)
    {
        var artifact = await db.CatalogArtifacts.AsNoTracking().SingleAsync(a => a.Id == version.ArtifactId, ct);
        var gate = action == DeploymentActions.Uninstall ? Deployments.UninstallGate(version, artifact) : PackageLifecycle.DeploymentGate(version, artifact);
        if (gate is not null) return gate;
        if (!RemoteOperations.EnabledTaskTypes(options.Value).Contains(DeploymentActions.TaskTypeFor(action)))
            return $"Software {(action == DeploymentActions.Uninstall ? "removal" : "installation")} is awaiting Windows verification and is not enabled on this server.";
        var status = await new ManagementRecovery(db, time, options, keys).GetStatusAsync(ct);
        return status.ExecutionEnabled ? null : "Remote management is not active. " + string.Join(" ", status.Blockers);
    }

    private void Transition(SoftwareRollout rollout, string state, string? reason, DateTimeOffset now)
    {
        rollout.State = state;
        rollout.StateReason = reason;
        rollout.UpdatedAt = now;
        if (state is RolloutStates.Completed or RolloutStates.Canceled) rollout.CompletedAt = now;
        db.Audit(now, "system", "rollout." + state.ToLowerInvariant(), rollout.Id.ToString(), reason);
    }

    private static void Finish(SoftwareRolloutTarget target, string state, string? detail, DateTimeOffset now)
    {
        target.State = state;
        target.Detail = detail is { Length: > 500 } ? detail[..500] : detail;
        target.UpdatedAt = now;
    }
}

/// <summary>Moves rollouts forward every 30 seconds; results also arrive through the agent result path.</summary>
public sealed class RolloutWorker(IServiceScopeFactory scopes, TimeProvider time, ILogger<RolloutWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<ServerDbContext>();
                // Cheap check first: most of the time nothing is rolling out.
                if (!await db.SoftwareRollouts.AnyAsync(r => RolloutStates.Active.Contains(r.State), stoppingToken)) continue;
                await scope.ServiceProvider.GetRequiredService<Rollouts>().AdvanceAllAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Advancing software rollouts failed; retrying in {Interval}.", Interval);
            }
        }
    }
}
