using System.Security.Cryptography;
using System.Net;
using System.Text;
using LabMonitor.Core.Communication;
using LabMonitor.Core.Identity;
using LabMonitor.Core.Management;
using LabMonitor.Infrastructure.Persistence;
using LabMonitor.Tests.TestSupport;
using LabMonitor.Tests.Communication;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LabMonitor.Tests.Security;

public sealed class ManagementTaskProcessorTests : IDisposable
{
    private readonly TempDirectory temp = new();
    private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly Guid device = Guid.NewGuid();
    private readonly Guid server = Guid.NewGuid();
    private readonly Dictionary<long, Guid> generations = [];
    private readonly FakeManagementApi api = new();
    private readonly CountingHandler handler = new();

    public void Dispose() { temp.Dispose(); key.Dispose(); }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ManagementTaskProcessor Processor(bool enabled = true, string[]? allowed = null, string[]? keys = null, string? deviceId = null, IManagementApiClient? client = null, Guid? recoveryServerId = null) => new(
        client ?? api, new FileExecutionJournal(temp.Paths), new FileTrustStateStore(temp.Paths), [handler],
        Options.Create(new ManagementOptions
        {
            Enabled = enabled,
            RecoveryServerId = recoveryServerId ?? server,
            AllowedTaskTypes = [.. allowed ?? ["RefreshInventory"]],
            TrustedSigningKeys = [.. keys ?? [Convert.ToBase64String(key.ExportSubjectPublicKeyInfo())]],
        }),
        new FixedIdentity(deviceId ?? device.ToString()), TimeProvider.System, NullLogger<ManagementTaskProcessor>.Instance);

    private ManagementPollResponse Lease(string type = "RefreshInventory", Guid? forDevice = null, ECDsa? signer = null, Guid? taskId = null, long epoch = 1)
    {
        var id = taskId ?? Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        if (!generations.TryGetValue(epoch, out var generation)) generations[epoch] = generation = Guid.NewGuid();
        var json = $$"""{"Version":3,"TaskId":"{{id}}","DeviceId":"{{forDevice ?? device}}","Generation":"{{generation}}","Epoch":{{epoch}},"Type":"{{type}}","Parameters":{},"IssuedAt":"{{now.AddSeconds(-5):O}}","ExpiresAt":"{{now.AddMinutes(10):O}}"}""";
        var payload = Encoding.UTF8.GetBytes(json);
        var signature = (signer ?? key).SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var receiptPayload = Encoding.UTF8.GetBytes($$"""{"purpose":"LabMonitor.RecoveryReceipt.v1","server":"{{server}}","device":"{{forDevice ?? device}}","generation":"{{generation}}","epoch":{{epoch}},"sequence":100,"issued":{{now.AddSeconds(-5).ToUnixTimeSeconds()}},"expires":{{now.AddMinutes(10).ToUnixTimeSeconds()}}}""");
        var receiptSignature = (signer ?? key).SignData(receiptPayload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var keyId = TrustedSigningKeys.Fingerprint((signer ?? key).ExportSubjectPublicKeyInfo());
        return new ManagementPollResponse
        {
            TaskId = id, LeaseId = Guid.NewGuid(), KeyId = keyId,
            Payload = Convert.ToBase64String(payload), Signature = Convert.ToBase64String(signature),
            Receipt = new SignedRecoveryReceipt { KeyId = keyId, Payload = Convert.ToBase64String(receiptPayload), Signature = Convert.ToBase64String(receiptSignature) },
        };
    }

    [Fact]
    public async Task Disabled_by_default_and_never_contacts_the_server()
    {
        Assert.Equal(ManagementCycleOutcome.Disabled, await Processor(enabled: false).RunOnceAsync(Ct));
        Assert.Equal(0, api.Polls);
    }

    [Fact]
    public async Task Missing_keys_or_allowlist_fail_closed()
    {
        Assert.Equal(ManagementCycleOutcome.Misconfigured, await Processor(keys: []).RunOnceAsync(Ct));
        Assert.Equal(ManagementCycleOutcome.Misconfigured, await Processor(keys: ["not base64"]).RunOnceAsync(Ct));
        Assert.Equal(ManagementCycleOutcome.Misconfigured, await Processor(allowed: ["RunShell", "RestartDevice"]).RunOnceAsync(Ct));
        Assert.Equal(ManagementCycleOutcome.NotEnrolled, await Processor(deviceId: "").RunOnceAsync(Ct));
        Assert.Equal(ManagementCycleOutcome.Misconfigured, await Processor(recoveryServerId: Guid.Empty).RunOnceAsync(Ct));
        Assert.Equal(0, api.Polls);
    }

    [Fact]
    public async Task Runs_a_verified_allowed_task_once_and_reports_progress_and_result()
    {
        var lease = Lease();
        api.Next = lease;
        Assert.Equal(ManagementCycleOutcome.Completed, await Processor().RunOnceAsync(Ct));
        Assert.Equal(1, handler.Runs);
        Assert.Equal(["RefreshInventory"], api.LastCapabilities);
        Assert.Equal(4, api.LastRequest!.ProtocolVersion);
        Assert.Equal([(lease.TaskId!.Value, lease.LeaseId!.Value)], api.Acks);
        Assert.Contains(api.Progress, p => p.TaskId == lease.TaskId && p.Request.Percent == 50);
        var result = Assert.Single(api.Results);
        Assert.Equal((lease.TaskId, TaskOutcome.Succeeded, "Done"), (result.TaskId, result.Request.Outcome, result.Request.Code));

        // The same signed task delivered again is refused by the journal and not run.
        api.Next = lease with { LeaseId = Guid.NewGuid() };
        Assert.Equal(ManagementCycleOutcome.Rejected, await Processor().RunOnceAsync(Ct));
        Assert.Equal(1, handler.Runs);
        Assert.Equal(AdmissionResult.AlreadyAdmitted, api.Results[^1].Request.Code);
    }

    [Fact]
    public async Task Missing_or_tampered_receipt_never_acknowledges_or_executes()
    {
        var lease = Lease();
        var signature = Convert.FromBase64String(lease.Receipt!.Signature!);
        signature[0] ^= 1;
        foreach (var invalid in new[] { lease with { Receipt = null }, lease with { Receipt = lease.Receipt with { Signature = Convert.ToBase64String(signature) } } })
        {
            api.Next = invalid;
            Assert.Equal(ManagementCycleOutcome.Rejected, await Processor().RunOnceAsync(Ct));
        }
        Assert.Empty(api.Acks);
        Assert.Equal(0, handler.Runs);
    }

    [Fact]
    public async Task Receipt_from_a_different_server_is_rejected_before_acknowledgement()
    {
        api.Next = Lease();
        Assert.Equal(ManagementCycleOutcome.Rejected, await Processor(recoveryServerId: Guid.NewGuid()).RunOnceAsync(Ct));
        Assert.Empty(api.Acks);
        Assert.Equal(0, handler.Runs);
    }

    [Fact]
    public async Task A_valid_receipt_for_a_different_generation_cannot_authorize_the_task()
    {
        var lease = Lease();
        var now = DateTimeOffset.UtcNow;
        var payload = Encoding.UTF8.GetBytes($$"""{"purpose":"LabMonitor.RecoveryReceipt.v1","server":"{{server}}","device":"{{device}}","generation":"{{Guid.NewGuid()}}","epoch":1,"sequence":100,"issued":{{now.AddSeconds(-5).ToUnixTimeSeconds()}},"expires":{{now.AddMinutes(10).ToUnixTimeSeconds()}}}""");
        var signature = key.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        api.Next = lease with { Receipt = lease.Receipt! with { Payload = Convert.ToBase64String(payload), Signature = Convert.ToBase64String(signature) } };
        Assert.Equal(ManagementCycleOutcome.Rejected, await Processor().RunOnceAsync(Ct));
        Assert.Empty(api.Acks);
        Assert.Equal(0, handler.Runs);
    }

    [Fact]
    public async Task Receipt_persistence_failure_prevents_acknowledgement_and_execution()
    {
        api.Next = Lease();
        var processor = new ManagementTaskProcessor(api, new FileExecutionJournal(temp.Paths), new FailingTrustStore(), [handler],
            Options.Create(new ManagementOptions { Enabled = true, RecoveryServerId = server, AllowedTaskTypes = ["RefreshInventory"], TrustedSigningKeys = [Convert.ToBase64String(key.ExportSubjectPublicKeyInfo())] }),
            new FixedIdentity(device.ToString()), TimeProvider.System, NullLogger<ManagementTaskProcessor>.Instance);
        await Assert.ThrowsAsync<IOException>(() => processor.RunOnceAsync(Ct));
        Assert.Empty(api.Acks);
        Assert.Equal(0, handler.Runs);
    }

    [Fact]
    public async Task Tampered_persisted_receipt_fails_closed_after_restart()
    {
        api.Next = Lease();
        Assert.Equal(ManagementCycleOutcome.Completed, await Processor().RunOnceAsync(Ct));
        var store = new FileTrustStateStore(temp.Paths);
        var state = (await store.LoadAsync(Ct)).State!;
        var signature = Convert.FromBase64String(state.ReceiptEvidence!.Signature!);
        signature[0] ^= 1;
        await store.SaveAsync(state with { ReceiptEvidence = state.ReceiptEvidence with { Signature = Convert.ToBase64String(signature) } }, Ct);
        var polls = api.Polls;
        Assert.Equal(ManagementCycleOutcome.Misconfigured, await Processor().RunOnceAsync(Ct));
        Assert.Equal(polls, api.Polls);
        Assert.Equal(1, handler.Runs);
    }

    [Fact]
    public async Task Replacing_the_historical_signer_public_key_is_rejected()
    {
        api.Next = Lease();
        Assert.Equal(ManagementCycleOutcome.Completed, await Processor().RunOnceAsync(Ct));
        var store = new FileTrustStateStore(temp.Paths);
        var state = (await store.LoadAsync(Ct)).State!;
        using var attacker = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await store.SaveAsync(state with { ReceiptEvidence = state.ReceiptEvidence! with { PublicKey = Convert.ToBase64String(attacker.ExportSubjectPublicKeyInfo()) } }, Ct);
        Assert.Equal(TrustLoadStatus.Corrupt, (await store.LoadAsync(Ct)).Status);
        Assert.Equal(ManagementCycleOutcome.Misconfigured, await Processor().RunOnceAsync(Ct));
        Assert.Equal(1, handler.Runs);
    }

    [Fact]
    public async Task Server_supplied_historical_public_key_is_not_trusted()
    {
        using var attacker = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var lease = Lease();
        api.Next = lease with { Receipt = lease.Receipt! with { PublicKey = Convert.ToBase64String(attacker.ExportSubjectPublicKeyInfo()) } };
        Assert.Equal(ManagementCycleOutcome.Completed, await Processor().RunOnceAsync(Ct));
        var state = (await new FileTrustStateStore(temp.Paths).LoadAsync(Ct)).State!;
        Assert.Equal(Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()), state.ReceiptEvidence!.PublicKey);
    }

    private sealed class FailingTrustStore : ITrustStateStore
    {
        public Task<TrustLoadResult> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(new TrustLoadResult(TrustLoadStatus.Missing, null));
        public Task SaveAsync(TrustState state, CancellationToken cancellationToken) => throw new IOException("simulated disk failure");
    }

    [Fact]
    public async Task Untrusted_key_wrong_device_and_tampered_payload_are_rejected_without_running()
    {
        using var attacker = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        foreach (var lease in new[] { Lease(signer: attacker), Lease(forDevice: Guid.NewGuid()), Lease() with { Payload = Convert.ToBase64String(Encoding.UTF8.GetBytes("{}")) } })
        {
            api.Next = lease;
            Assert.Equal(ManagementCycleOutcome.Rejected, await Processor().RunOnceAsync(Ct));
            Assert.Equal(AdmissionResult.VerificationFailed, api.Results[^1].Request.Code);
        }
        Assert.Equal(0, handler.Runs);
        Assert.Empty(api.Acks);
    }

    [Fact]
    public async Task Signed_but_not_locally_allowed_type_is_journaled_and_rejected()
    {
        api.Next = Lease(type: "RestartDevice");
        Assert.Equal(ManagementCycleOutcome.Rejected, await Processor().RunOnceAsync(Ct));
        Assert.Equal("TaskTypeNotAllowed", api.Results[^1].Request.Code);
        Assert.Equal(0, handler.Runs);
        Assert.Empty(api.Acks);
    }

    [Fact]
    public async Task Task_is_not_run_when_the_server_does_not_confirm_the_lease()
    {
        api.Next = Lease();
        api.AckResult = ApiResult.Rejected("HTTP 409", 409) with { Outcome = ApiOutcome.TransientFailure };
        Assert.Equal(ManagementCycleOutcome.Completed, await Processor().RunOnceAsync(Ct));
        Assert.Equal(0, handler.Runs);
        Assert.Equal("NotStarted", api.Results[^1].Request.Code);
    }

    [Fact]
    public async Task Task_is_not_run_when_acknowledgement_is_rejected_as_a_conflict()
    {
        api.Next = Lease();
        var http = HttpAgentApiClientTests.CreateClient(FakeHttpHandler.Returning(() => new HttpResponseMessage(HttpStatusCode.Conflict)));
        Assert.Equal(ManagementCycleOutcome.Completed, await Processor(client: new ConflictAckApi(api, http)).RunOnceAsync(Ct));
        Assert.Equal(0, handler.Runs);
        Assert.Equal("NotStarted", api.Results[^1].Request.Code);
    }

    [Fact]
    public async Task Rejected_progress_stops_the_handler_before_its_next_action()
    {
        api.Next = Lease();
        api.ProgressResult = ApiResult.Rejected("HTTP 409", 409);
        Assert.Equal(ManagementCycleOutcome.Completed, await Processor().RunOnceAsync(Ct));
        Assert.Equal(0, handler.ActionsAfterProgress);
        Assert.Equal("LeaseConfirmationLost", api.Results[^1].Request.Code);
    }

    private sealed class ConflictAckApi(IManagementApiClient other, IManagementApiClient actualHttp) : IManagementApiClient
    {
        public Task<PollResult> PollAsync(ManagementPollRequest request, CancellationToken ct) => other.PollAsync(request, ct);
        public Task<ApiResult> AcknowledgeAsync(Guid taskId, TaskLeaseRequest request, CancellationToken ct) => actualHttp.AcknowledgeAsync(taskId, request, ct);
        public Task<ApiResult> ReportProgressAsync(Guid taskId, TaskProgressRequest request, CancellationToken ct) => other.ReportProgressAsync(taskId, request, ct);
        public Task<ApiResult> ReportResultAsync(Guid taskId, TaskResultRequest request, CancellationToken ct) => other.ReportResultAsync(taskId, request, ct);
    }

    [Fact]
    public async Task Interrupted_task_is_reported_after_restart_and_never_rerun()
    {
        var journal = new FileExecutionJournal(temp.Paths);
        var lease = Lease();
        var payload = Convert.FromBase64String(lease.Payload!);
        var envelope = TaskEnvelopeVerifier.Verify(payload, Convert.FromBase64String(lease.Signature!), key, device, DateTimeOffset.UtcNow)!;
        Assert.True(await journal.TryAdmitAsync(envelope, payload, lease.LeaseId!.Value, Ct));

        api.Next = null;
        Assert.Equal(ManagementCycleOutcome.NoTask, await Processor().RunOnceAsync(Ct));
        var reported = Assert.Single(api.Results);
        Assert.Equal((lease.TaskId, lease.LeaseId, TaskOutcome.Interrupted), (reported.TaskId, reported.Request.LeaseId, reported.Request.Outcome));
        Assert.Equal(0, handler.Runs);

        // Acknowledged: not reported again.
        Assert.Equal(ManagementCycleOutcome.NoTask, await Processor().RunOnceAsync(Ct));
        Assert.Single(api.Results);
    }

    [Fact]
    public async Task Unacknowledged_result_is_retried_before_polling_new_work()
    {
        api.Next = Lease();
        api.ResultOutcome = ApiResult.Transient("offline");
        Assert.Equal(ManagementCycleOutcome.Completed, await Processor().RunOnceAsync(Ct));
        Assert.Equal(1, api.Polls);

        Assert.Equal(ManagementCycleOutcome.TransportFailure, await Processor().RunOnceAsync(Ct));
        Assert.Equal(1, api.Polls);

        api.ResultOutcome = ApiResult.Success(200);
        api.Next = null;
        Assert.Equal(ManagementCycleOutcome.NoTask, await Processor().RunOnceAsync(Ct));
        Assert.Equal(TaskOutcome.Succeeded, api.Results[^1].Request.Outcome);
        Assert.Equal(1, handler.Runs);
    }

    [Fact]
    public async Task Handler_exception_is_reported_without_its_message()
    {
        handler.Throw = new InvalidOperationException("secret path C:\\\\private");
        api.Next = Lease();
        await Processor().RunOnceAsync(Ct);
        var result = api.Results[^1].Request;
        Assert.Equal(("HandlerError", "InvalidOperationException"), (result.Code, result.Detail));
    }

    private static SignedTrustBundle Bundle(long sequence, ECDsa signer, IEnumerable<ECDsa> trusted, IEnumerable<ECDsa>? revoked = null)
    {
        var json = new System.Text.Json.Nodes.JsonObject
        {
            ["Version"] = 1, ["Sequence"] = sequence, ["IssuedAt"] = DateTimeOffset.UtcNow.ToString("O"),
            ["Trusted"] = new System.Text.Json.Nodes.JsonArray([.. trusted.Select(k => (System.Text.Json.Nodes.JsonNode)Convert.ToBase64String(k.ExportSubjectPublicKeyInfo()))]),
            ["Revoked"] = new System.Text.Json.Nodes.JsonArray([.. (revoked ?? []).Select(k => (System.Text.Json.Nodes.JsonNode)TrustedSigningKeys.Fingerprint(k.ExportSubjectPublicKeyInfo()))]),
        };
        var payload = Encoding.UTF8.GetBytes(json.ToJsonString());
        return new SignedTrustBundle
        {
            KeyId = TrustedSigningKeys.Fingerprint(signer.ExportSubjectPublicKeyInfo()),
            Payload = Convert.ToBase64String(payload),
            Signature = Convert.ToBase64String(signer.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
        };
    }

    [Fact]
    public void Trust_bundle_cannot_revoke_its_own_signer_using_lowercase_hex()
    {
        var publicKey = key.ExportSubjectPublicKeyInfo();
        var fingerprint = TrustedSigningKeys.Fingerprint(publicKey);
        var json = new System.Text.Json.Nodes.JsonObject
        {
            ["Version"] = 1, ["Sequence"] = 1, ["IssuedAt"] = DateTimeOffset.UtcNow.ToString("O"),
            ["Trusted"] = new System.Text.Json.Nodes.JsonArray(Convert.ToBase64String(publicKey)),
            ["Revoked"] = new System.Text.Json.Nodes.JsonArray(fingerprint.ToLowerInvariant()),
        };
        var payload = Encoding.UTF8.GetBytes(json.ToJsonString());
        var signature = key.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var trust = new ManagementTrust([publicKey], new TrustState());
        var result = trust.TryApplyBundle(payload, signature, fingerprint);
        Assert.Equal(TrustBundleResult.SignerRevoked, result.RejectionCode);
        Assert.Equal(0, trust.State.Sequence);
        Assert.True(trust.HasTrustedKey);
    }

    [Fact]
    public async Task Trust_update_signed_by_a_trusted_key_adds_a_rotation_key_and_persists()
    {
        using var next = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        api.Next = new ManagementPollResponse { Trust = Bundle(1, key, [key, next]) };
        Assert.Equal(ManagementCycleOutcome.NoTask, await Processor().RunOnceAsync(Ct));

        // A fresh processor (agent restart) reads the persisted state and trusts the new key.
        api.Next = Lease(signer: next);
        Assert.Equal(ManagementCycleOutcome.Completed, await Processor().RunOnceAsync(Ct));
        Assert.Equal(1, handler.Runs);
        Assert.Equal(1, api.LastRequest!.TrustSequence);
    }

    [Fact]
    public async Task Revoked_receipt_signer_can_verify_only_persisted_history_after_restart()
    {
        using var next = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        api.Next = new ManagementPollResponse { Trust = Bundle(1, key, [key, next]) };
        Assert.Equal(ManagementCycleOutcome.NoTask, await Processor().RunOnceAsync(Ct));
        api.Next = Lease();
        Assert.Equal(ManagementCycleOutcome.Completed, await Processor().RunOnceAsync(Ct));
        api.Next = new ManagementPollResponse { Trust = Bundle(2, next, [next], revoked: [key]) };
        Assert.Equal(ManagementCycleOutcome.NoTask, await Processor().RunOnceAsync(Ct));
        api.Next = Lease(signer: next);
        Assert.Equal(ManagementCycleOutcome.Completed, await Processor().RunOnceAsync(Ct));
        api.Next = Lease(signer: key);
        Assert.Equal(ManagementCycleOutcome.Rejected, await Processor().RunOnceAsync(Ct));
        Assert.Equal(2, handler.Runs);
    }

    [Fact]
    public async Task Revocation_overrides_local_configuration_and_cannot_be_undone_by_an_older_bundle()
    {
        using var next = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        api.Next = new ManagementPollResponse { Trust = Bundle(1, key, [key, next]) };
        await Processor().RunOnceAsync(Ct);
        api.Next = new ManagementPollResponse { Trust = Bundle(2, next, [next], revoked: [key]) };
        await Processor().RunOnceAsync(Ct);

        // The configured key is still in Management:TrustedSigningKeys, but it is revoked.
        api.Next = Lease(signer: key);
        Assert.Equal(ManagementCycleOutcome.Rejected, await Processor().RunOnceAsync(Ct));
        Assert.Equal(AdmissionResult.VerificationFailed, api.Results[^1].Request.Code);

        // Replaying the earlier bundle (lower sequence) or one signed by the revoked key changes nothing.
        api.Next = new ManagementPollResponse { Trust = Bundle(1, next, [key, next]) };
        await Processor().RunOnceAsync(Ct);
        api.Next = new ManagementPollResponse { Trust = Bundle(9, key, [key]) };
        await Processor().RunOnceAsync(Ct);
        api.Next = Lease(signer: key);
        Assert.Equal(ManagementCycleOutcome.Rejected, await Processor().RunOnceAsync(Ct));
        Assert.Equal(0, handler.Runs);
        Assert.Equal(2, api.LastRequest!.TrustSequence);
    }

    [Fact]
    public async Task Trust_updates_from_unknown_keys_or_revoking_their_own_signer_are_ignored()
    {
        using var attacker = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        api.Next = new ManagementPollResponse { Trust = Bundle(5, attacker, [attacker]) };
        await Processor().RunOnceAsync(Ct);
        api.Next = new ManagementPollResponse { Trust = Bundle(6, key, [key], revoked: [key]) };
        await Processor().RunOnceAsync(Ct);
        api.Next = Lease(signer: attacker);
        Assert.Equal(ManagementCycleOutcome.Rejected, await Processor().RunOnceAsync(Ct));
        Assert.Equal(0, api.LastRequest!.TrustSequence);

        api.Next = Lease();
        Assert.Equal(ManagementCycleOutcome.Completed, await Processor().RunOnceAsync(Ct));
        Assert.Equal(1, handler.Runs);
    }

    [Fact]
    public async Task Task_from_an_older_epoch_is_refused_before_admission_as_a_suspected_rollback()
    {
        api.Next = Lease(epoch: 5);
        Assert.Equal(ManagementCycleOutcome.Completed, await Processor().RunOnceAsync(Ct));

        var stale = Lease(epoch: 4);
        api.Next = stale;
        Assert.Equal(ManagementCycleOutcome.Rejected, await Processor().RunOnceAsync(Ct));
        Assert.Equal(AdmissionResult.RollbackSuspected, api.Results[^1].Request.Code);
        Assert.Equal(1, handler.Runs);
        Assert.Equal(5, api.LastRequest!.HighestEpoch);

        // Nothing was journaled, so the stale task leaves no admission behind.
        Assert.False(File.Exists(Path.Combine(temp.Paths.StateDirectory, "execution-journal", stale.TaskId!.Value.ToString("N") + ".json")));
    }

    [Fact]
    public async Task Corrupt_trust_state_fails_closed()
    {
        Directory.CreateDirectory(temp.Paths.StateDirectory);
        await File.WriteAllTextAsync(Path.Combine(temp.Paths.StateDirectory, "management-trust.json"), "{not json", Ct);
        Assert.Equal(ManagementCycleOutcome.Misconfigured, await Processor().RunOnceAsync(Ct));
        Assert.Equal(0, api.Polls);
    }

    [Fact]
    public async Task Receipt_watermark_survives_restart_and_rejects_rollback_and_identity_changes()
    {
        var publicKey = key.ExportSubjectPublicKeyInfo();
        var trust = new ManagementTrust([publicKey], new TrustState());
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var receipt = new RecoveryReceiptVerifier.Receipt(Guid.NewGuid(), device, Guid.NewGuid(), 4, 7, now, now + 60);
        Assert.Null(new ManagementTrust([publicKey], new TrustState { Sequence = 8 }).ObserveVerifiedReceipt(receipt));
        var state = trust.ObserveVerifiedReceipt(receipt);
        Assert.NotNull(state);
        var store = new FileTrustStateStore(temp.Paths);
        await store.SaveAsync(state, Ct);
        var loaded = await new FileTrustStateStore(temp.Paths).LoadAsync(Ct);
        Assert.Equal(TrustLoadStatus.Loaded, loaded.Status);
        var restarted = new ManagementTrust([publicKey], loaded.State!);
        Assert.Equal(receipt, restarted.State.ReceiptWatermark);
        Assert.Null(restarted.ObserveVerifiedReceipt(receipt with { Epoch = 3 }));
        Assert.Null(restarted.ObserveVerifiedReceipt(receipt with { Sequence = 6 }));
        Assert.Null(restarted.ObserveVerifiedReceipt(receipt with { Device = Guid.NewGuid() }));
        Assert.Null(restarted.ObserveVerifiedReceipt(receipt with { Generation = Guid.NewGuid() }));
        var newer = restarted.ObserveVerifiedReceipt(receipt with { Epoch = 5, Sequence = 8, Generation = Guid.NewGuid(), Issued = now + 1, Expires = now + 61 });
        Assert.NotNull(newer);
        await store.SaveAsync(newer, Ct);
        await Assert.ThrowsAsync<IOException>(() => new FileTrustStateStore(temp.Paths).SaveAsync(loaded.State!, Ct));
        Assert.Equal(5, (await store.LoadAsync(Ct)).State!.ReceiptWatermark!.Epoch);
    }

    [Fact]
    public async Task Trust_state_write_fails_closed_if_another_writer_holds_the_lock()
    {
        var lockPath = Path.Combine(temp.Paths.StateDirectory, "management-trust.json.lock");
        await using var held = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        await Assert.ThrowsAsync<IOException>(() => new FileTrustStateStore(temp.Paths).SaveAsync(new TrustState(), Ct));
        Assert.False(File.Exists(Path.Combine(temp.Paths.StateDirectory, "management-trust.json")));
    }

    [Fact]
    public async Task Malformed_persisted_receipt_watermark_fails_closed()
    {
        var path = Path.Combine(temp.Paths.StateDirectory, "management-trust.json");
        await File.WriteAllTextAsync(path, "{\"Version\":1,\"Sequence\":0,\"HighestEpoch\":0,\"BundleKeys\":[],\"RevokedKeyIds\":[],\"ReceiptWatermark\":{\"Epoch\":1,\"Epoch\":2}}", Ct);
        Assert.Equal(TrustLoadStatus.Corrupt, (await new FileTrustStateStore(temp.Paths).LoadAsync(Ct)).Status);
    }

    [Fact]
    public async Task Legacy_trust_state_without_receipt_watermark_remains_readable()
    {
        var path = Path.Combine(temp.Paths.StateDirectory, "management-trust.json");
        await File.WriteAllTextAsync(path, "{\"Version\":1,\"Sequence\":0,\"HighestEpoch\":0,\"BundleKeys\":[],\"RevokedKeyIds\":[]}", Ct);
        var result = await new FileTrustStateStore(temp.Paths).LoadAsync(Ct);
        Assert.Equal(TrustLoadStatus.Loaded, result.Status);
        Assert.Null(result.State!.ReceiptWatermark);
    }

    [Fact]
    public async Task Watermark_without_signed_evidence_cannot_start_management()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var trust = new ManagementTrust([key.ExportSubjectPublicKeyInfo()], new TrustState());
        var state = trust.ObserveVerifiedReceipt(new RecoveryReceiptVerifier.Receipt(server, device, Guid.NewGuid(), 1, 1, now, now + 60));
        Assert.NotNull(state);
        await new FileTrustStateStore(temp.Paths).SaveAsync(state, Ct);
        Assert.Equal(ManagementCycleOutcome.Misconfigured, await Processor().RunOnceAsync(Ct));
        Assert.Equal(0, api.Polls);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"Version\":1,\"Sequence\":0,\"HighestEpoch\":0,\"BundleKeys\":[]}")]
    [InlineData("{\"Version\":1,\"Sequence\":0,\"HighestEpoch\":0,\"BundleKeys\":[],\"RevokedKeyIds\":[\"invalid\"]}")]
    [InlineData("{\"Version\":1,\"Version\":1,\"Sequence\":0,\"HighestEpoch\":0,\"BundleKeys\":[],\"RevokedKeyIds\":[]}")]
    [InlineData("{\"Version\":2,\"Sequence\":0,\"HighestEpoch\":0,\"BundleKeys\":[],\"RevokedKeyIds\":[]}")]
    public async Task Incomplete_or_malformed_trust_state_never_falls_back_to_configured_keys(string json)
    {
        Directory.CreateDirectory(temp.Paths.StateDirectory);
        await File.WriteAllTextAsync(Path.Combine(temp.Paths.StateDirectory, "management-trust.json"), json, Ct);
        Assert.Equal(ManagementCycleOutcome.Misconfigured, await Processor().RunOnceAsync(Ct));
        Assert.Equal(0, api.Polls);
    }

    private sealed class CountingHandler : IManagementTaskHandler
    {
        public int Runs;
        public int ActionsAfterProgress;
        public Exception? Throw;
        public ManagementTaskType Type => ManagementTaskType.RefreshInventory;

        public async Task<TaskOutcome> ExecuteAsync(TaskEnvelope task, Func<int, string, CancellationToken, Task> progress, CancellationToken ct)
        {
            Runs++;
            if (Throw is not null) throw Throw;
            await progress(50, "Half way", ct);
            ActionsAfterProgress++;
            return new TaskOutcome(TaskOutcome.Succeeded, "Done");
        }
    }

    private sealed class FixedIdentity(string deviceId) : IAgentIdentityProvider
    {
        public AgentIdentity Current { get; } = new() { InstallationId = Guid.NewGuid(), DeviceId = deviceId, CreatedAtUtc = DateTimeOffset.UtcNow };
        public Task<AgentIdentity> InitializeAsync(CancellationToken cancellationToken) => Task.FromResult(Current);
        public Task<AgentIdentity> SetDeviceIdAsync(string? deviceId, CancellationToken cancellationToken) => Task.FromResult(Current);
    }

    private sealed class FakeManagementApi : IManagementApiClient
    {
        public ManagementPollResponse? Next;
        public int Polls;
        public IReadOnlyList<string> LastCapabilities = [];
        public ManagementPollRequest? LastRequest;
        public ApiResult AckResult = ApiResult.Success(200);
        public ApiResult ResultOutcome = ApiResult.Success(200);
        public ApiResult ProgressResult = ApiResult.Success(200);
        public List<(Guid, Guid)> Acks { get; } = [];
        public List<(Guid TaskId, TaskProgressRequest Request)> Progress { get; } = [];
        public List<(Guid TaskId, TaskResultRequest Request)> Results { get; } = [];

        public Task<PollResult> PollAsync(ManagementPollRequest request, CancellationToken cancellationToken)
        {
            Polls++;
            LastCapabilities = request.Capabilities;
            LastRequest = request;
            var next = Next;
            Next = null;
            return Task.FromResult(new PollResult(ApiResult.Success(next is null ? 204 : 200), next));
        }

        public Task<ApiResult> AcknowledgeAsync(Guid taskId, TaskLeaseRequest request, CancellationToken cancellationToken)
        {
            Acks.Add((taskId, request.LeaseId));
            return Task.FromResult(AckResult);
        }

        public Task<ApiResult> ReportProgressAsync(Guid taskId, TaskProgressRequest request, CancellationToken cancellationToken)
        {
            Progress.Add((taskId, request));
            return Task.FromResult(ProgressResult);
        }

        public Task<ApiResult> ReportResultAsync(Guid taskId, TaskResultRequest request, CancellationToken cancellationToken)
        {
            Results.Add((taskId, request));
            return Task.FromResult(ResultOutcome);
        }
    }
}
