using System.Text.RegularExpressions;
using System.Security.Cryptography;
using LabMonitor.Server.Data;
using LabMonitor.Server.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LabMonitor.Server.Management;

public sealed record ManagementPollRequest(int ProtocolVersion, IReadOnlyList<string>? Capabilities, long TrustSequence = 0, long HighestEpoch = 0);
/// <summary>Poll answer: a newer trust bundle and/or one leased task. Task fields are null when there is no task.</summary>
public sealed record SignedRecoveryReceipt(string KeyId, string Payload, string Signature);
public sealed record ManagementLease(Guid? TaskId, Guid? LeaseId, string? KeyId, string? Payload, string? Signature, SignedTrustBundle? Trust = null, SignedRecoveryReceipt? Receipt = null);
public sealed record TaskLeaseRequest(Guid LeaseId);
public sealed record TaskProgressRequest(Guid LeaseId, int Percent, string? Message);
public sealed record TaskResultRequest(Guid LeaseId, string? Outcome, string? Code, string? Detail);

public sealed record DispatchResult<T>(T? Value, int StatusCode, string? Error = null)
{
    public static DispatchResult<T> Ok(T value) => new(value, StatusCodes.Status200OK);
    public static DispatchResult<T> Fail(int status, string error) => new(default, status, error);
}

/// <summary>
/// The server half of the management pipeline. Creation and leasing take a shared advisory lock,
/// so they serialize with recovery, activation and key changes (exclusive lock). A task is leased
/// only to its own device, only in the current active generation, and signed at lease time with
/// the active key. Every transition is conditional on the expected state and lease.
/// </summary>
public sealed partial class ManagementDispatch(ServerDbContext db, TimeProvider time, IOptions<ServerOptions> options, ManagementKeyStore keys)
{
    public const int ProtocolVersion = 4;
    public static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan TaskLifetime = TimeSpan.FromHours(1);
    private const string SharedLockSql = "SELECT pg_advisory_xact_lock_shared(58219241530871631)";
    private static readonly HashSet<string> Outcomes = ["Succeeded", "Failed", "Rejected", "Interrupted", "Skipped"];

    private ManagementRecovery Recovery => new(db, time, options, keys);

    public async Task<DispatchResult<DeviceTask>> CreateAsync(Guid deviceId, string? type, string actor, CancellationToken ct)
    {
        // Single-task creation is for inventory refresh; power operations go through RemoteOperations.
        if (type is null || !ManagementRecovery.EnabledTaskTypes.Contains(type))
            return DispatchResult<DeviceTask>.Fail(400, "This task type is not available here. Use remote operations for power and session actions.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync(SharedLockSql, ct);
        var status = await Recovery.GetStatusAsync(ct);
        if (!status.ExecutionEnabled) return DispatchResult<DeviceTask>.Fail(409, "Management is not active. " + string.Join(" ", status.Blockers));
        var device = await db.Devices.AsNoTracking().SingleOrDefaultAsync(d => d.Id == deviceId, ct);
        if (device is null) return DispatchResult<DeviceTask>.Fail(404, "Computer not found.");
        if (device.IsBlocked) return DispatchResult<DeviceTask>.Fail(409, "The computer is blocked.");
        if (device.ManagementPolledAt is null || !(device.ManagementCapabilities ?? "").Split(',').Contains(type))
            return DispatchResult<DeviceTask>.Fail(409, "This computer has not reported that it allows this task. Its agent must have management enabled for this task type.");
        if (await db.DeviceTasks.AnyAsync(t => t.DeviceId == deviceId && t.Type == type &&
                (t.State == TaskStates.Queued || t.State == TaskStates.Leased || t.State == TaskStates.Running), ct))
            return DispatchResult<DeviceTask>.Fail(409, "The same task is already pending for this computer.");

        var now = time.GetUtcNow();
        var task = new DeviceTask
        {
            Id = Guid.NewGuid(), DeviceId = deviceId, Type = type, State = TaskStates.Queued, CreatedAt = now, UpdatedAt = now,
            ExpiresAt = now + TaskLifetime, Generation = status.Generation!.Value, CreatedBy = actor,
        };
        db.DeviceTasks.Add(task);
        db.Audit(now, actor, "management.task.created", device.Hostname, $"{type} {task.Id}");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return DispatchResult<DeviceTask>.Ok(task);
    }

    /// <summary>
    /// Records the device's management capability, checks its self-reported counters for device-local
    /// eligibility, offers a newer trust bundle and leases at most one task to it. These claims do not
    /// establish the freshness of server state.
    /// </summary>
    public async Task<ManagementLease?> PollAsync(Device device, ManagementPollRequest request, CancellationToken ct)
    {
        var lease = await LeaseAsync(device, request, ct);
        var trust = await TrustUpdateAsync(request, ct);
        if (lease is null && trust is null) return null;
        return (lease ?? new ManagementLease(null, null, null, null, null)) with { Trust = trust };
    }

    private async Task<SignedTrustBundle?> TrustUpdateAsync(ManagementPollRequest request, CancellationToken ct)
    {
        if (request.ProtocolVersion != ProtocolVersion) return null;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync(SharedLockSql, ct);
        if (!(await Recovery.GetStatusAsync(ct)).ExecutionEnabled) return null;
        var state = await db.ManagementRecoveryStates.AsNoTracking().SingleOrDefaultAsync(s => s.Id == 1, ct);
        if (state is null || state.Status == ManagementStatuses.RollbackDetected || request.TrustSequence >= state.TrustSequence) return null;
        var bundle = await ManagementTrustBundle.CreateAsync(db, keys, state.TrustSequence, time.GetUtcNow(), ct);
        await tx.CommitAsync(ct);
        return bundle;
    }

    private async Task<ManagementLease?> LeaseAsync(Device device, ManagementPollRequest request, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var capabilities = (request.Capabilities ?? []).Take(20).Where(c => c is not null && TaskTypeName().IsMatch(c)).Distinct().Order().ToList();
        device.ManagementPolledAt = now;
        device.ManagementProtocol = Math.Clamp(request.ProtocolVersion, 0, 1000);
        device.ManagementCapabilities = Text.Clean(string.Join(',', capabilities), 400);
        await db.SaveChangesAsync(ct);
        if (request.ProtocolVersion != ProtocolVersion) return null;
        // These are unauthenticated claims from an authenticated device, not proof of server
        // history. Never let one device change fleet recovery state or advance global counters.
        if (request.HighestEpoch < 0 || request.TrustSequence < 0) return null;
        if (capabilities.Count == 0) return null;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync(SharedLockSql, ct);
        var status = await Recovery.GetStatusAsync(ct);
        if (!status.ExecutionEnabled || status.Generation is not { } generation || status.ActiveKeyId is not { } keyId || status.Epoch <= 0) return null;
        // Quarantine only this poll when the device claims to have seen newer state. Until a
        // protected independent anchor exists, an operator must initiate recovery after a restore.
        if (request.HighestEpoch > status.Epoch || request.TrustSequence > status.TrustSequence) return null;
        var queue = new TaskQueue(db);
        await queue.ExpireQueuedAsync(now, ct);
        await queue.FlagAbandonedAsync(now, ct);
        var candidate = await db.DeviceTasks.AsNoTracking()
            .Where(t => t.DeviceId == device.Id && t.State == TaskStates.Queued && t.Generation == generation && t.ExpiresAt > now &&
                        (t.NotBefore == null || t.NotBefore <= now) && capabilities.Contains(t.Type))
            .OrderBy(t => t.CreatedAt).FirstOrDefaultAsync(ct);
        if (candidate is null) { await tx.CommitAsync(ct); return null; }

        using var key = keys.OpenPrivateKey(keyId);
        if (key is null) return null;
        var leaseId = await queue.TryLeaseAsync(candidate.Id, device.Id, now, LeaseDuration, ct);
        if (leaseId is null) { await tx.CommitAsync(ct); return null; }
        var signed = TaskSigner.Sign(candidate.Id, device.Id, generation, status.Epoch, candidate.Type, candidate.Parameters, now, candidate.ExpiresAt, key);
        if (options.Value.RecoveryInstallationId == Guid.Empty || status.TrustSequence <= 0) return null;
        var receipt = IssueReceipt(options.Value.RecoveryInstallationId, device.Id, generation, status.Epoch, status.TrustSequence, now, key);
        await db.DeviceTasks.Where(t => t.Id == candidate.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.SigningKeyId, signed.KeyId).SetProperty(t => t.LeasedAt, now), ct);
        db.Audit(now, $"agent:{device.Hostname}", "management.task.leased", device.Hostname, $"{candidate.Type} {candidate.Id}");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new ManagementLease(candidate.Id, leaseId.Value, signed.KeyId, Convert.ToBase64String(signed.Payload), Convert.ToBase64String(signed.Signature),
            Receipt: receipt);
    }

    internal static SignedRecoveryReceipt IssueReceipt(Guid server, Guid device, Guid generation, long epoch, long sequence, DateTimeOffset now, ECDsa key)
    {
        var receipt = RecoveryReceipt.Sign(new RecoveryReceipt.Data(server, device, generation, epoch, sequence,
            now.ToUnixTimeSeconds(), now.AddMinutes(10).ToUnixTimeSeconds()), key);
        return new SignedRecoveryReceipt(ManagementKeyStore.Fingerprint(key.ExportSubjectPublicKeyInfo()),
            Convert.ToBase64String(receipt.Payload), Convert.ToBase64String(receipt.Signature));
    }

    public async Task<bool> AcknowledgeAsync(Device device, Guid taskId, Guid leaseId, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync(SharedLockSql, ct);
        if (!(await Recovery.GetStatusAsync(ct)).ExecutionEnabled) return false;
        var now = time.GetUtcNow();
        if (!await new TaskQueue(db).AcknowledgeAsync(taskId, device.Id, leaseId, now, ct)) return false;
        await db.DeviceTasks.Where(t => t.Id == taskId).ExecuteUpdateAsync(s => s.SetProperty(t => t.StartedAt, now), ct);
        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>Progress from a running task also extends its lease.</summary>
    public async Task<bool> ProgressAsync(Device device, Guid taskId, TaskProgressRequest request, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync(SharedLockSql, ct);
        if (!(await Recovery.GetStatusAsync(ct)).ExecutionEnabled) return false;
        var now = time.GetUtcNow();
        var percent = Math.Clamp(request.Percent, 0, 100);
        var message = Text.Clean(request.Message, 200);
        var updated = await db.DeviceTasks.Where(t => t.Id == taskId && t.DeviceId == device.Id && t.LeaseId == request.LeaseId &&
                t.State == TaskStates.Running && t.LeaseUntil > now)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.ProgressPercent, percent).SetProperty(t => t.ProgressMessage, message)
                .SetProperty(t => t.LeaseUntil, now + LeaseDuration).SetProperty(t => t.UpdatedAt, now), ct) == 1;
        await tx.CommitAsync(ct);
        return updated;
    }

    /// <summary>
    /// Accepts the result for the device's own lease. A result arriving after the lease was flagged
    /// for review reconciles the task. Anything else (unknown, other device, stale lease, already
    /// finished) is refused with 409. The agent treats this as a terminal rejection, not as
    /// evidence that the server accepted or stored the result.
    /// </summary>
    public async Task<DispatchResult<DeviceTask>> ResultAsync(Device device, Guid taskId, TaskResultRequest request, CancellationToken ct)
    {
        if (request.Outcome is null || !Outcomes.Contains(request.Outcome) || request.Code is null || !ResultCode().IsMatch(request.Code))
            return DispatchResult<DeviceTask>.Fail(400, "Invalid result.");
        var now = time.GetUtcNow();
        var leaseId = request.LeaseId;
        var previous = await db.DeviceTasks.AsNoTracking().Where(t => t.Id == taskId && t.DeviceId == device.Id && t.LeaseId == leaseId)
            .Select(t => new { t.State, t.Type }).SingleOrDefaultAsync(ct);
        if (previous is null || previous.State is not (TaskStates.Leased or TaskStates.Running or TaskStates.NeedsReview))
            return DispatchResult<DeviceTask>.Fail(409, "No open lease for this result.");
        var state = request.Outcome switch { "Succeeded" => TaskStates.Succeeded, "Skipped" => TaskStates.Skipped, _ => TaskStates.Failed };
        var detail = Text.Clean(request.Detail, 500);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Conditional on the same open states, so concurrent or repeated reports finish the task once.
        var changed = await db.DeviceTasks.Where(t => t.Id == taskId && t.DeviceId == device.Id && t.LeaseId == leaseId &&
                (t.State == TaskStates.Leased || t.State == TaskStates.Running || t.State == TaskStates.NeedsReview))
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.State, state).SetProperty(t => t.Outcome, request.Outcome)
                .SetProperty(t => t.ResultCode, request.Code).SetProperty(t => t.ResultDetail, detail)
                .SetProperty(t => t.CompletedAt, now).SetProperty(t => t.UpdatedAt, now)
                .SetProperty(t => t.ProgressPercent, t => state == TaskStates.Succeeded ? 100 : t.ProgressPercent), ct);
        if (changed != 1) return DispatchResult<DeviceTask>.Fail(409, "The task changed concurrently.");
        if (previous.Type is SoftwareCatalog.Deployments.TaskType or SoftwareCatalog.Deployments.UninstallTaskType)
            await SoftwareCatalog.Deployments.RecordResultAsync(db, taskId, state, request.Code, detail, now, device.Hostname, ct);
        db.Audit(now, $"agent:{device.Hostname}", "management.task.completed", device.Hostname,
            $"{previous.Type} {taskId}: {request.Outcome} ({request.Code}){(previous.State == TaskStates.NeedsReview ? "; reconciled after review flag" : "")}");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return DispatchResult<DeviceTask>.Ok(await db.DeviceTasks.AsNoTracking().SingleAsync(t => t.Id == taskId, ct));
    }

    /// <summary>An administrator closes a task whose outcome could not be determined.</summary>
    public async Task<bool> CloseReviewAsync(Guid taskId, string actor, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var changed = await db.DeviceTasks.Where(t => t.Id == taskId && t.State == TaskStates.NeedsReview)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.State, TaskStates.Failed).SetProperty(t => t.Outcome, "Reviewed")
                .SetProperty(t => t.ResultCode, "ClosedByAdministrator").SetProperty(t => t.CompletedAt, now).SetProperty(t => t.UpdatedAt, now), ct);
        if (changed != 1) return false;
        db.Audit(now, actor, "management.task.review-closed", taskId.ToString());
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    [GeneratedRegex("^[A-Z][A-Za-z]{1,40}$")] private static partial Regex TaskTypeName();
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9]{0,63}$")] private static partial Regex ResultCode();
}
