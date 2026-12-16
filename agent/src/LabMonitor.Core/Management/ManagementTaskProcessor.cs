using LabMonitor.Core.Communication;
using LabMonitor.Core.Identity;
using LabMonitor.Core.Normalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LabMonitor.Core.Management;

public enum ManagementCycleOutcome { Disabled, Misconfigured, NotEnrolled, TransportFailure, NoTask, Rejected, Completed }

/// <summary>
/// One management cycle: report outcomes the server has not acknowledged, then poll for at most
/// one task. A task runs only when, in order: its signature verifies against a locally trusted
/// key for this device, a durable journal admission succeeds (first delivery only), its type is
/// in the local allowlist with a registered handler, and the server acknowledges the lease.
/// A task admitted before a crash is reported as interrupted and never run again.
/// </summary>
public sealed class ManagementTaskProcessor(
    IManagementApiClient api,
    IExecutionJournal journal,
    ITrustStateStore trustStore,
    IEnumerable<IManagementTaskHandler> handlers,
    IOptions<ManagementOptions> options,
    IAgentIdentityProvider identity,
    TimeProvider time,
    ILogger<ManagementTaskProcessor> logger,
    ActiveLease? activeLease = null)
{
    private sealed class LeaseConfirmationException : Exception;
    /// <summary>Hard ceiling for any handler, whatever it asks for.</summary>
    private static readonly TimeSpan MaxHandlerDuration = TimeSpan.FromHours(5);

    public const int MaxDetailLength = 500;
    private const int MaxReconcilePerCycle = 20;
    private ManagementTrust? trust;

    public async Task<ManagementCycleOutcome> RunOnceAsync(CancellationToken ct)
    {
        var settings = options.Value;
        if (!settings.Enabled) return ManagementCycleOutcome.Disabled;
        var current = await LoadTrustAsync(settings, ct).ConfigureAwait(false);
        var allowed = AllowedHandlers(settings);
        if (current is null || !current.HasTrustedKey || allowed.Count == 0) return ManagementCycleOutcome.Misconfigured;
        if (!Guid.TryParse(identity.Current.DeviceId, out var deviceId) || deviceId == Guid.Empty) return ManagementCycleOutcome.NotEnrolled;
        if (settings.RecoveryServerId == Guid.Empty) return ManagementCycleOutcome.Misconfigured;

        // Earlier outcomes go first, so the server's view never falls further behind.
        if (!await ReconcileAsync(ct).ConfigureAwait(false)) return ManagementCycleOutcome.TransportFailure;

        var poll = await api.PollAsync(new ManagementPollRequest
        {
            Capabilities = [.. allowed.Keys.Select(t => t.ToString()).Order()],
            TrustSequence = current.State.Sequence,
            HighestEpoch = current.State.HighestEpoch,
        }, ct).ConfigureAwait(false);
        if (!poll.Result.IsSuccess) return ManagementCycleOutcome.TransportFailure;
        if (poll.Response?.Trust is { } bundle) await ApplyTrustBundleAsync(current, bundle, ct).ConfigureAwait(false);
        if (poll.Response is not { HasTask: true } lease) return ManagementCycleOutcome.NoTask;
        if (lease.TaskId is not { } leasedTaskId || lease.LeaseId is not { } leaseId || leasedTaskId == Guid.Empty || leaseId == Guid.Empty)
            return ManagementCycleOutcome.Rejected;

        var signedReceipt = lease.Receipt;
        var receiptPayload = Decode(signedReceipt?.Payload, 2048);
        var receiptSignature = Decode(signedReceipt?.Signature, 64);
        var receipt = receiptPayload is null || receiptSignature is null ? null :
            RecoveryReceiptVerifier.Verify(receiptPayload, receiptSignature, current.Keys, signedReceipt?.KeyId,
                settings.RecoveryServerId, deviceId, time.GetUtcNow());
        if (receipt is null || current.ObserveVerifiedReceipt(receipt) is null)
        {
            var reason = receipt is not null && receipt.Epoch < current.State.HighestEpoch ? AdmissionResult.RollbackSuspected : AdmissionResult.VerificationFailed;
            await api.ReportResultAsync(leasedTaskId, new TaskResultRequest(leaseId, TaskOutcome.Rejected, reason, null), ct).ConfigureAwait(false);
            return ManagementCycleOutcome.Rejected;
        }
        try
        {
            using var receiptSigner = current.Keys.Open(signedReceipt!.KeyId);
            if (receiptSigner is null) { trust = null; return ManagementCycleOutcome.Rejected; }
            var evidenceToStore = signedReceipt with { PublicKey = Convert.ToBase64String(receiptSigner.ExportSubjectPublicKeyInfo()) };
            await SaveTrustSafelyAsync(current.AttachReceiptEvidence(evidenceToStore), ct).ConfigureAwait(false);
        }
        catch { trust = null; throw; }

        var payload = Decode(lease.Payload, TaskEnvelopeVerifier.MaxPayloadBytes);
        var signature = Decode(lease.Signature, 64);
        var admission = payload is null || signature is null
            ? new AdmissionResult(null, AdmissionResult.VerificationFailed)
            : await new TaskAdmission(journal).VerifyAndAdmitAsync(payload, signature, current.Keys, lease.KeyId, deviceId, leaseId,
                time.GetUtcNow(), current.State.HighestEpoch, ct).ConfigureAwait(false);
        if (admission.Task is not { } task)
        {
            // Nothing was admitted, so nothing is journaled; the server learns why the lease was refused.
            logger.LogWarning("Management task {TaskId} refused: {Reason}.", leasedTaskId, admission.RejectionCode);
            await api.ReportResultAsync(leasedTaskId, new TaskResultRequest(leaseId, TaskOutcome.Rejected, admission.RejectionCode!, null), ct).ConfigureAwait(false);
            return ManagementCycleOutcome.Rejected;
        }

        if (task.Epoch != receipt.Epoch || task.Generation != receipt.Generation)
        {
            await FinishAsync(task.TaskId, leaseId, new TaskOutcome(TaskOutcome.Rejected, "ReceiptTaskMismatch"), ct).ConfigureAwait(false);
            return ManagementCycleOutcome.Rejected;
        }

        // Persist the higher epoch before anything runs, so a later rollback is noticed even after a crash.
        if (current.ObserveEpoch(task.Epoch) is { } observed) await SaveTrustSafelyAsync(observed, ct).ConfigureAwait(false);

        if (task.TaskId != leasedTaskId)
        {
            await FinishAsync(task.TaskId, leaseId, new TaskOutcome(TaskOutcome.Rejected, "TaskIdMismatch"), ct).ConfigureAwait(false);
            await api.ReportResultAsync(leasedTaskId, new TaskResultRequest(leaseId, TaskOutcome.Rejected, "TaskIdMismatch", null), ct).ConfigureAwait(false);
            return ManagementCycleOutcome.Rejected;
        }

        if (!allowed.TryGetValue(task.Type, out var handler))
        {
            logger.LogWarning("Management task {TaskId} of type {Type} is not allowed on this computer.", task.TaskId, task.Type);
            await FinishAsync(task.TaskId, leaseId, new TaskOutcome(TaskOutcome.Rejected, "TaskTypeNotAllowed"), ct).ConfigureAwait(false);
            return ManagementCycleOutcome.Rejected;
        }

        var ack = await api.AcknowledgeAsync(task.TaskId, new TaskLeaseRequest(leaseId), ct).ConfigureAwait(false);
        if (!ack.IsSuccess)
        {
            await FinishAsync(task.TaskId, leaseId, new TaskOutcome(TaskOutcome.Failed, "NotStarted", "The server did not confirm the lease."), ct).ConfigureAwait(false);
            return ManagementCycleOutcome.Completed;
        }

        logger.LogInformation("Running management task {TaskId} ({Type}).", task.TaskId, task.Type);
        TaskOutcome outcome;
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            var limit = handler.MaxDuration(task) is { } requested && requested > settings.TaskTimeout ? requested : settings.TaskTimeout;
            deadline.CancelAfter(limit < MaxHandlerDuration ? limit : MaxHandlerDuration);
            activeLease?.Set(task.TaskId, leaseId);
            try
            {
                outcome = await handler.ExecuteAsync(task, async (percent, message, token) =>
                {
                    var result = await api.ReportProgressAsync(task.TaskId, new TaskProgressRequest(leaseId, Math.Clamp(percent, 0, 100), TextNormalizer.Clean(message, 200)), token).ConfigureAwait(false);
                    if (!result.IsSuccess)
                    {
                        // Signal cancellation to any in-flight work before control returns to the handler.
                        deadline.Cancel();
                        throw new LeaseConfirmationException();
                    }
                }, deadline.Token).ConfigureAwait(false);
            }
            catch (LeaseConfirmationException)
            {
                outcome = new TaskOutcome(TaskOutcome.Failed, "LeaseConfirmationLost", "The server did not confirm task progress.");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                outcome = new TaskOutcome(TaskOutcome.Failed, "TimedOut");
            }
            catch (OperationCanceledException)
            {
                // Service shutdown: the outcome is unknown and the next start reports it as interrupted.
                throw;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Management task {TaskId} failed.", task.TaskId);
                outcome = new TaskOutcome(TaskOutcome.Failed, "HandlerError", ex.GetType().Name);
            }
            finally { activeLease?.Clear(); }
        }

        await FinishAsync(task.TaskId, leaseId, outcome, ct).ConfigureAwait(false);
        logger.LogInformation("Management task {TaskId} finished: {Outcome} ({Code}).", task.TaskId, outcome.Outcome, outcome.Code);
        return ManagementCycleOutcome.Completed;
    }

    private async Task FinishAsync(Guid taskId, Guid leaseId, TaskOutcome outcome, CancellationToken ct)
    {
        var sanitized = outcome with { Detail = TextNormalizer.Clean(outcome.Detail, MaxDetailLength) };
        await journal.RecordOutcomeAsync(taskId, sanitized, ct).ConfigureAwait(false);
        await ReportAsync(new UnreportedTask(taskId, leaseId, sanitized), ct).ConfigureAwait(false);
    }

    private async Task<bool> ReconcileAsync(CancellationToken ct)
    {
        foreach (var entry in await journal.ListUnreportedAsync(MaxReconcilePerCycle, ct).ConfigureAwait(false))
        {
            var outcome = entry.Outcome;
            if (outcome is null)
            {
                outcome = new TaskOutcome(TaskOutcome.Interrupted, "AgentStoppedDuringTask");
                await journal.RecordOutcomeAsync(entry.TaskId, outcome, ct).ConfigureAwait(false);
                logger.LogWarning("Management task {TaskId} was interrupted by an agent restart; it will not be run again.", entry.TaskId);
            }

            if (!await ReportAsync(entry with { Outcome = outcome }, ct).ConfigureAwait(false)) return false;
        }

        return true;
    }

    /// <returns>False when the report should be retried later.</returns>
    private async Task<bool> ReportAsync(UnreportedTask entry, CancellationToken ct)
    {
        var outcome = entry.Outcome!;
        var result = await api.ReportResultAsync(entry.TaskId, new TaskResultRequest(entry.LeaseId, outcome.Outcome, outcome.Code, outcome.Detail), ct).ConfigureAwait(false);
        // A permanent rejection, including a lease conflict, is terminal for this local report;
        // it does not prove the server accepted the result.
        if (result.IsSuccess || result.Outcome == ApiOutcome.Rejected)
        {
            if (result.Outcome == ApiOutcome.Rejected)
                logger.LogWarning("Server rejected the result for management task {TaskId} (HTTP {Status}); the local outcome is retained for review.", entry.TaskId, result.StatusCode);
            await journal.MarkReportedAsync(entry.TaskId, ct).ConfigureAwait(false);
            return true;
        }

        return false;
    }

    private Dictionary<ManagementTaskType, IManagementTaskHandler> AllowedHandlers(ManagementOptions settings)
    {
        var allowed = new Dictionary<ManagementTaskType, IManagementTaskHandler>();
        foreach (var name in settings.AllowedTaskTypes)
        {
            if (!Enum.TryParse<ManagementTaskType>(name, ignoreCase: false, out var type) || !Enum.IsDefined(type)) continue;
            var handler = handlers.FirstOrDefault(h => h.Type == type);
            if (handler is not null) allowed[type] = handler;
        }

        return allowed;
    }

    private async Task ApplyTrustBundleAsync(ManagementTrust current, SignedTrustBundle bundle, CancellationToken ct)
    {
        var payload = Decode(bundle.Payload, ManagementTrust.MaxBundleBytes);
        var signature = Decode(bundle.Signature, 64);
        var result = payload is null || signature is null
            ? new TrustBundleResult(null, TrustBundleResult.Malformed)
            : current.TryApplyBundle(payload, signature, bundle.KeyId);
        if (result.State is { } accepted)
        {
            await SaveTrustSafelyAsync(accepted, ct).ConfigureAwait(false);
            logger.LogInformation("Accepted management trust update {Sequence}: {Trusted} trusted key(s), {Revoked} revoked.",
                accepted.Sequence, current.Keys.Count, accepted.RevokedKeyIds.Count);
        }
        else if (result.RejectionCode != TrustBundleResult.NotNewer)
        {
            logger.LogWarning("Management trust update refused: {Reason}.", result.RejectionCode);
        }
    }

    private async Task SaveTrustSafelyAsync(TrustState state, CancellationToken ct)
    {
        try { await trustStore.SaveAsync(state, ct).ConfigureAwait(false); }
        catch { trust = null; throw; }
    }

    /// <summary>
    /// Loads configured keys and the persisted trust state once. A corrupt state file fails closed:
    /// falling back to configuration alone could trust a key that was revoked.
    /// </summary>
    private async Task<ManagementTrust?> LoadTrustAsync(ManagementOptions settings, CancellationToken ct)
    {
        if (trust is not null) return trust;
        List<byte[]> configured;
        try
        {
            configured = settings.TrustedSigningKeys.Select(Convert.FromBase64String).ToList();
            _ = new TrustedSigningKeys(configured);
        }
        catch (Exception ex) when (ex is FormatException or System.Security.Cryptography.CryptographicException or ArgumentException)
        {
            logger.LogError("Management is enabled but a configured trusted signing key is invalid; no task will run.");
            return null;
        }

        var loaded = await trustStore.LoadAsync(ct).ConfigureAwait(false);
        if (loaded.Status == TrustLoadStatus.Corrupt)
        {
            logger.LogError("The management trust state is unreadable; no task will run until it is repaired (see the Windows test guide).");
            return null;
        }

        try
        {
            trust = new ManagementTrust(configured, loaded.State ?? new TrustState());
            if (loaded.State is { Version: >= 2 } state)
            {
                if (state.ReceiptWatermark is not { } watermark || state.ReceiptEvidence is not { } evidence ||
                    watermark.Issued > time.GetUtcNow().ToUnixTimeSeconds() || !Guid.TryParse(identity.Current.DeviceId, out var deviceId))
                {
                    trust = null;
                    return null;
                }
                var payload = Decode(evidence.Payload, 2048);
                var signature = Decode(evidence.Signature, 64);
                var proofKeys = trust.Keys;
                // A revoked key cannot authenticate new work. Its locally retained public key may
                // verify only the already-persisted watermark, if that fingerprint is revoked.
                if (evidence.KeyId is not null && state.RevokedKeyIds.Contains(evidence.KeyId, StringComparer.Ordinal) && evidence.PublicKey is not null)
                {
                    var historic = Convert.FromBase64String(evidence.PublicKey);
                    if (TrustedSigningKeys.Fingerprint(historic) != evidence.KeyId) { trust = null; return null; }
                    proofKeys = new TrustedSigningKeys([historic]);
                }
                var verified = payload is null || signature is null ? null : RecoveryReceiptVerifier.Verify(payload, signature, proofKeys,
                    evidence.KeyId, settings.RecoveryServerId, deviceId, DateTimeOffset.FromUnixTimeSeconds(watermark.Issued));
                if (verified != watermark) { trust = null; return null; }
            }
        }
        catch (Exception ex) when (ex is FormatException or System.Security.Cryptography.CryptographicException or ArgumentOutOfRangeException)
        {
            trust = null;
            logger.LogError("The management trust state contains an invalid key; no task will run.");
            return null;
        }

        if (!trust.HasTrustedKey) logger.LogError("Management is enabled but no trusted signing key remains; no task will run.");
        return trust;
    }

    private static byte[]? Decode(string? base64, int maxBytes)
    {
        if (base64 is null || base64.Length > (maxBytes + 2) / 3 * 4) return null;
        try
        {
            var bytes = Convert.FromBase64String(base64);
            return bytes.Length is > 0 && bytes.Length <= maxBytes ? bytes : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
