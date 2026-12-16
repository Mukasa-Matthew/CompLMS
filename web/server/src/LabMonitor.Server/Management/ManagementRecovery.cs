using LabMonitor.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LabMonitor.Server.Management;

public static class ManagementStatuses
{
    public const string RecoveryRequired = "RecoveryRequired";
    public const string Active = "Active";
    /// <summary>Legacy persisted state requiring operator recovery. Device claims no longer set this status.</summary>
    public const string RollbackDetected = "RollbackDetected";
}

/// <summary>The single management state row. Absent means management has never been activated.</summary>
public sealed class ManagementRecoveryState
{
    public int Id { get; set; }
    public Guid Generation { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public string Status { get; set; } = ManagementStatuses.RecoveryRequired;
    public DateTimeOffset? ActivatedAt { get; set; }
    public string? ActivatedBy { get; set; }
    /// <summary>Monotonic number signed into every task; raised on every activation.</summary>
    public long Epoch { get; set; }
    /// <summary>Monotonic sequence of the trusted-key bundle; raised on every key change.</summary>
    public long TrustSequence { get; set; }
    /// <summary>Legacy persisted watermark. Unverified device reports must not update this field.</summary>
    public long HighestReportedEpoch { get; set; }
    public long HighestReportedTrustSequence { get; set; }
    public DateTimeOffset? RollbackDetectedAt { get; set; }
}

public sealed record ManagementStatus(bool DispatchConfigured, string Status, Guid? Generation, DateTimeOffset? RecoveryStartedAt,
    DateTimeOffset? ActivatedAt, string? ActiveKeyId, bool ActiveKeyUsable, bool ExecutionEnabled, IReadOnlyList<string> Blockers,
    long Epoch = 0, long TrustSequence = 0, DateTimeOffset? RollbackDetectedAt = null, string AnchorStatus = "NotConfigured");

public sealed class ManagementRecovery(ServerDbContext db, TimeProvider time, IOptions<ServerOptions>? options = null, ManagementKeyStore? keys = null)
{
    /// <summary>Only these task types can be created. Privileged actions stay unavailable until their Windows verification gates pass.</summary>
    public static readonly IReadOnlySet<string> EnabledTaskTypes = new HashSet<string>(StringComparer.Ordinal) { "RefreshInventory" };

    private Task<bool> IsAdministratorAsync(string actor, CancellationToken ct) =>
        db.ManagementRoleGrants.AnyAsync(g => g.Role == "ManagementAdministrator" && db.AdminUsers.Any(u => u.Id == g.UserId && u.Username == actor), ct);

    public async Task<ManagementStatus> GetStatusAsync(CancellationToken ct)
    {
        var state = await db.ManagementRecoveryStates.AsNoTracking().SingleOrDefaultAsync(s => s.Id == 1, ct);
        var active = await db.ManagementSigningKeys.AsNoTracking().Where(k => k.State == SigningKeyStates.Active).Select(k => k.KeyId).FirstOrDefaultAsync(ct);
        var usable = false;
        if (active is not null && keys is not null)
            using (var key = keys.OpenPrivateKey(active)) usable = key is not null;
        var configured = options?.Value.ManagementDispatchEnabled == true;
        var anchor = options is null ? new RecoveryAnchorClient.ReadResult(null, "NotConfigured") :
            await new RecoveryAnchorClient(options.Value).ReadAsync(ct);
        var anchorStatus = anchor.Status;
        if (anchor.Value is { } anchored && (anchored.Epoch != (state?.Epoch ?? 0) ||
            anchored.Sequence != (state?.TrustSequence ?? 0) || anchored.Generation != (state?.Generation ?? Guid.Empty)))
            anchorStatus = "Mismatch";
        if (anchor.Value is { } observed)
        {
            var revoked = await db.ManagementSigningKeys.AsNoTracking().Where(k => k.State == SigningKeyStates.Revoked)
                .Select(k => k.KeyId).ToListAsync(ct);
            if (!revoked.Order(StringComparer.Ordinal).SequenceEqual(observed.Revoked!, StringComparer.Ordinal)) anchorStatus = "Mismatch";
            try { if (await RecoveryKeyCommitment.ComputeAsync(db, ct) != observed.KeyHash) anchorStatus = "Mismatch"; }
            catch (InvalidOperationException) { anchorStatus = "InvalidResponse"; }
        }
        var blockers = new List<string>();
        if (!configured) blockers.Add("Dispatch is disabled in the server configuration (LabMonitor:ManagementDispatchEnabled).");
        if (anchorStatus != "Available") blockers.Add("The independent recovery anchor is unavailable or does not match the database (" + anchorStatus + ").");
        // Fail closed until the independently persisted recovery anchor is integrated and its
        // current state can be authenticated and compared with this database on every dispatch.
        blockers.Add("Recovery integrity cannot be established: the independent recovery anchor is not yet integrated.");
        if (active is null) blockers.Add("No signing key is active.");
        else if (!usable) blockers.Add("The active signing key's private key file is missing or unsafe.");
        if (state?.Status == ManagementStatuses.RollbackDetected)
            blockers.Add("A computer has seen a newer management state than this database holds, so the database may have been restored from a backup. Start recovery, review open tasks, then activate.");
        else if (state?.Status != ManagementStatuses.Active) blockers.Add("A management administrator must activate management (or complete recovery).");
        var generation = state is null || state.Generation == Guid.Empty ? (Guid?)null : state.Generation;
        return new ManagementStatus(configured, state?.Status ?? ManagementStatuses.RecoveryRequired, generation, state?.StartedAt,
            state?.ActivatedAt, active, usable, blockers.Count == 0, blockers, state?.Epoch ?? 0, state?.TrustSequence ?? 0, state?.RollbackDetectedAt, anchorStatus);
    }

    /// <summary>The single state row, created on first use as "never activated".</summary>
    public static async Task<ManagementRecoveryState> GetOrCreateStateAsync(ServerDbContext db, CancellationToken ct)
    {
        var state = await db.ManagementRecoveryStates.SingleOrDefaultAsync(s => s.Id == 1, ct);
        if (state is null)
        {
            state = new ManagementRecoveryState { Id = 1, Status = ManagementStatuses.RecoveryRequired };
            db.ManagementRecoveryStates.Add(state);
        }

        return state;
    }

    public async Task<bool> BeginAsync(string actor, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await ManagementRoles.LockAsync(db, ct);
        if (!await IsAdministratorAsync(actor, ct)) return false;
        var now = time.GetUtcNow();
        var state = await GetOrCreateStateAsync(db, ct);
        RecoveryAnchorClient? anchorClient = null;
        RecoveryAnchorClient.State? anchored = null;
        if (options is not null && !string.IsNullOrWhiteSpace(options.Value.RecoveryAnchorUrl))
        {
            anchorClient = new RecoveryAnchorClient(options.Value);
            anchored = (await anchorClient.ReadAsync(ct)).Value;
            if (anchored is null || Math.Max(anchored.Epoch, state.Epoch) == long.MaxValue ||
                Math.Max(anchored.Sequence, state.TrustSequence) == long.MaxValue) return false;
            // Restore independently retained revocations before a later trust bundle can be issued.
            foreach (var keyId in anchored.Revoked!)
            {
                var existing = await db.ManagementSigningKeys.SingleOrDefaultAsync(k => k.KeyId == keyId, ct);
                if (existing is null)
                    db.ManagementSigningKeys.Add(new ManagementSigningKey { KeyId = keyId, PublicKey = [], State = SigningKeyStates.Revoked,
                        CreatedAt = now, CreatedBy = "recovery", RevokedAt = now });
                else if (existing.State != SigningKeyStates.Revoked) { existing.State = SigningKeyStates.Revoked; existing.RevokedAt = now; }
            }
            // A restored database may wrongly name an old key as active. Require an explicit
            // post-recovery key activation instead of silently resuming its use.
            foreach (var activeKey in await db.ManagementSigningKeys.Where(k => k.State == SigningKeyStates.Active).ToListAsync(ct))
            {
                if (activeKey.State == SigningKeyStates.Active)
                {
                    activeKey.State = SigningKeyStates.Retired;
                    activeKey.RetiredAt = now;
                    db.Audit(now, actor, "management.key.retired", activeKey.KeyId, "Retired during recovery; explicit reactivation required.");
                }
            }
            state.Epoch = Math.Max(anchored.Epoch, state.Epoch) + 1;
            state.TrustSequence = Math.Max(anchored.Sequence, state.TrustSequence) + 1;
            // The old reports were unauthenticated. Reconciliation is explicitly audited below.
            state.HighestReportedEpoch = anchored.Epoch;
            state.HighestReportedTrustSequence = anchored.Sequence;
        }
        state.Generation = Guid.NewGuid();
        state.StartedAt = now;
        state.RollbackDetectedAt = null;
        state.Status = ManagementStatuses.RecoveryRequired;
        state.ActivatedAt = null;
        state.ActivatedBy = null;
        // Never replay ambiguous work. Preserve its record for explicit reconciliation.
        await db.DeviceTasks.Where(t => t.State == TaskStates.Queued)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.State, TaskStates.Canceled).SetProperty(t => t.UpdatedAt, now), ct);
        await db.DeviceTasks.Where(t => t.State == TaskStates.Leased || t.State == TaskStates.Running)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.State, TaskStates.NeedsReview).SetProperty(t => t.UpdatedAt, now), ct);
        db.Audit(now, actor, "management.recovery.started", state.Generation.ToString(), anchored is null ? null :
            $"Reconciled independently anchored epoch {anchored.Epoch}, trust sequence {anchored.Sequence}, and {anchored.Revoked!.Count} revocation(s).");
        await db.SaveChangesAsync(ct);
        if (anchorClient is not null && anchored is not null)
        {
            var revoked = await db.ManagementSigningKeys.AsNoTracking().Where(k => k.State == SigningKeyStates.Revoked)
                .Select(k => k.KeyId).ToListAsync(ct);
            var desired = new RecoveryAnchorClient.State(anchored.Installation, state.Epoch, state.TrustSequence,
                state.Generation, revoked.Order(StringComparer.Ordinal).ToArray(), await RecoveryKeyCommitment.ComputeAsync(db, ct));
            if ((await anchorClient.CompareAndSetAsync(anchored, desired, ct)).Value is null)
                throw new InvalidOperationException("Recovery anchor update failed or is ambiguous; management remains blocked.");
        }
        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>
    /// Activates management, or completes recovery, in a new generation. Requires server
    /// configuration to allow dispatch and a usable active signing key. Returns an error or null.
    /// </summary>
    public async Task<string?> ActivateAsync(string actor, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await ManagementRoles.LockAsync(db, ct);
        if (!await IsAdministratorAsync(actor, ct)) return "Only a management administrator can activate management.";
        var status = await GetStatusAsync(ct);
        var blockers = status.Blockers.Where(b => !b.StartsWith("A management administrator", StringComparison.Ordinal)).ToList();
        if (blockers.Count > 0) return string.Join(" ", blockers);
        var now = time.GetUtcNow();
        var state = await db.ManagementRecoveryStates.SingleOrDefaultAsync(s => s.Id == 1, ct);
        if (state?.Status == ManagementStatuses.Active) return "Management is already active.";
        if (state?.Status == ManagementStatuses.RollbackDetected) return "A possible database restore was detected. Start recovery before activating.";
        state ??= await GetOrCreateStateAsync(db, ct);
        if (options is null || string.IsNullOrWhiteSpace(options.Value.RecoveryAnchorUrl)) return "The independent recovery anchor is not configured.";
        var coordinator = new RecoveryAnchorCoordinator(db, options.Value);
        var anchored = await coordinator.PrepareAsync(ct);
        if (state.Epoch == long.MaxValue || state.TrustSequence == long.MaxValue)
            return "Management recovery counters are exhausted; activation cannot safely continue.";
        if (state.StartedAt == default) state.StartedAt = now;
        // A fresh generation: nothing created before activation can ever be dispatched. The epoch and
        // trust sequence move above the independently verified anchored state; legacy agent claims
        // are not used as authority.
        state.Generation = Guid.NewGuid();
        state.Epoch++;
        state.TrustSequence++;
        state.Status = ManagementStatuses.Active;
        state.ActivatedAt = now;
        state.ActivatedBy = actor;
        db.Audit(now, actor, "management.activated", state.Generation.ToString(), $"Signing key {status.ActiveKeyId}; epoch {state.Epoch}");
        await db.SaveChangesAsync(ct);
        await coordinator.AdvanceAsync(anchored, ct);
        await tx.CommitAsync(ct);
        return null;
    }
}
