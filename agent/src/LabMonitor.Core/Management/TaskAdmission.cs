using System.Security.Cryptography;

namespace LabMonitor.Core.Management;

public sealed record AdmissionResult(TaskEnvelope? Task, string? RejectionCode)
{
    public const string VerificationFailed = "VerificationFailed";
    public const string AlreadyAdmitted = "AlreadyAdmitted";
    /// <summary>The task's epoch is older than one this computer already saw: the server was probably restored.</summary>
    public const string RollbackSuspected = "RollbackSuspected";
}

/// <summary>
/// A signature and a durable first admission are necessary, but not sufficient, to execute a
/// task. Callers must additionally enforce capability, authorization, lease and local policy.
/// </summary>
public sealed class TaskAdmission(IExecutionJournal journal)
{
    public async Task<AdmissionResult> VerifyAndAdmitAsync(ReadOnlyMemory<byte> payload, ReadOnlyMemory<byte> signature,
        TrustedSigningKeys trustedKeys, string? keyId, Guid deviceId, Guid leaseId, DateTimeOffset now, long minimumEpoch, CancellationToken ct)
    {
        using var key = trustedKeys.Open(keyId);
        if (key is null) return new(null, AdmissionResult.VerificationFailed);
        return await VerifyAndAdmitAsync(payload, signature, key, deviceId, leaseId, now, minimumEpoch, ct).ConfigureAwait(false);
    }

    private async Task<AdmissionResult> VerifyAndAdmitAsync(ReadOnlyMemory<byte> payload, ReadOnlyMemory<byte> signature,
        ECDsa trustedPublicKey, Guid deviceId, Guid leaseId, DateTimeOffset now, long minimumEpoch, CancellationToken ct)
    {
        var task = TaskEnvelopeVerifier.Verify(payload.Span, signature.Span, trustedPublicKey, deviceId, now);
        if (task is null) return new(null, AdmissionResult.VerificationFailed);
        // Checked before admission, so a task from a restored server leaves no journal record and never runs.
        if (task.Epoch < minimumEpoch) return new(null, AdmissionResult.RollbackSuspected);
        return await journal.TryAdmitAsync(task, payload, leaseId, ct).ConfigureAwait(false)
            ? new(task, null)
            : new(null, AdmissionResult.AlreadyAdmitted);
    }
}
