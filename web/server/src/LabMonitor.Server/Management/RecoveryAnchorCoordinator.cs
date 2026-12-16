using LabMonitor.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace LabMonitor.Server.Management;

/// <summary>
/// Coordinates mutations while the caller holds the exclusive PostgreSQL management advisory lock
/// and an open transaction. Anchor is advanced before database commit; an ambiguous failure leaves
/// a mismatch and must never be repaired automatically. Dispatch remains separately gated until
/// receipt enforcement and a reviewed recovery process are available.
/// </summary>
public sealed class RecoveryAnchorCoordinator(ServerDbContext db, ServerOptions options)
{
    private readonly RecoveryAnchorClient client = new(options);

    public async Task<RecoveryAnchorClient.State> PrepareAsync(CancellationToken ct)
    {
        var result = await client.ReadAsync(ct);
        if (result.Value is not { } anchored) throw new InvalidOperationException("Recovery anchor is unavailable or invalid.");
        var current = await SnapshotAsync(ct);
        if (!Same(anchored, current)) throw new InvalidOperationException("Recovery anchor and database do not match; audited recovery is required.");
        return anchored;
    }

    public async Task AdvanceAsync(RecoveryAnchorClient.State expected, CancellationToken ct)
    {
        // Caller must SaveChanges in its still-open transaction before taking this snapshot.
        var desired = await SnapshotAsync(ct);
        var result = await client.CompareAndSetAsync(expected, desired, ct);
        if (result.Value is null) throw new InvalidOperationException("Recovery anchor update failed or is ambiguous; management remains blocked.");
    }

    private async Task<RecoveryAnchorClient.State> SnapshotAsync(CancellationToken ct)
    {
        var state = await db.ManagementRecoveryStates.AsNoTracking().SingleOrDefaultAsync(s => s.Id == 1, ct);
        var revoked = await db.ManagementSigningKeys.AsNoTracking().Where(k => k.State == SigningKeyStates.Revoked)
            .Select(k => k.KeyId).ToListAsync(ct);
        return new RecoveryAnchorClient.State(options.RecoveryInstallationId, state?.Epoch ?? 0, state?.TrustSequence ?? 0,
            state?.Generation ?? Guid.Empty, revoked.Order(StringComparer.Ordinal).ToArray(), await RecoveryKeyCommitment.ComputeAsync(db, ct));
    }

    private static bool Same(RecoveryAnchorClient.State a, RecoveryAnchorClient.State b) => a.Installation == b.Installation &&
        a.Epoch == b.Epoch && a.Sequence == b.Sequence && a.Generation == b.Generation && a.KeyHash == b.KeyHash &&
        a.Revoked!.SequenceEqual(b.Revoked!, StringComparer.Ordinal);
}
