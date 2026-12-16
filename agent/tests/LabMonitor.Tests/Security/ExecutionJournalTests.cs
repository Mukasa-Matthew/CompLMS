using System.Text;
using System.Security.Cryptography;
using LabMonitor.Core.Management;
using LabMonitor.Infrastructure.Persistence;
using LabMonitor.Tests.TestSupport;

namespace LabMonitor.Tests.Security;

public sealed class ExecutionJournalTests : IDisposable
{
    private readonly TempDirectory temp = new();
    private static readonly byte[] Payload = Encoding.UTF8.GetBytes("signed bytes");
    private static readonly Guid Lease = Guid.NewGuid();
    private static TaskEnvelope NewTask() => new(3, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1,
        ManagementTaskType.RefreshInventory, System.Text.Json.JsonDocument.Parse("{}").RootElement, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(5));
    private static string Json(TaskEnvelope task, DateTimeOffset now) =>
        $$"""{"Version":3,"TaskId":"{{task.TaskId}}","DeviceId":"{{task.DeviceId}}","Generation":"{{task.Generation}}","Epoch":1,"Type":"RefreshInventory","Parameters":{},"IssuedAt":"{{now.AddMinutes(-1):O}}","ExpiresAt":"{{now.AddMinutes(5):O}}"}""";
    public void Dispose() => temp.Dispose();

    [Fact]
    public async Task Duplicate_delivery_is_rejected_across_journal_instances()
    {
        var task = NewTask();
        Assert.True(await new FileExecutionJournal(temp.Paths).TryAdmitAsync(task, Payload, Lease, TestContext.Current.CancellationToken));
        Assert.False(await new FileExecutionJournal(temp.Paths).TryAdmitAsync(task, Payload, Lease, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Concurrent_delivery_admits_at_most_once()
    {
        var task = NewTask();
        var attempts = Enumerable.Range(0, 20).Select(_ => Task.Run(() =>
            new FileExecutionJournal(temp.Paths).TryAdmitAsync(task, Payload, Lease, TestContext.Current.CancellationToken)));
        Assert.Equal(1, (await Task.WhenAll(attempts)).Count(admitted => admitted));
    }

    [Fact]
    public async Task Incomplete_record_fails_closed_after_crash()
    {
        var task = NewTask();
        var directory = Path.Combine(temp.Paths.StateDirectory, "execution-journal");
        Directory.CreateDirectory(directory);
        await File.WriteAllBytesAsync(Path.Combine(directory, task.TaskId.ToString("N") + ".json"), [], TestContext.Current.CancellationToken);
        Assert.False(await new FileExecutionJournal(temp.Paths).TryAdmitAsync(task, Payload, Lease, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Signature_validation_precedes_durable_admission_and_replay_is_rejected()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var now = DateTimeOffset.UtcNow;
        var task = NewTask();
        var json = Json(task, now);
        var bytes = Encoding.UTF8.GetBytes(json);
        var signature = key.SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var gate = new TaskAdmission(new FileExecutionJournal(temp.Paths));
        var ct = TestContext.Current.CancellationToken;
        var publicKey = key.ExportSubjectPublicKeyInfo();
        var trusted = new TrustedSigningKeys([publicKey]);
        var keyId = TrustedSigningKeys.Fingerprint(publicKey);
        Assert.Equal(AdmissionResult.VerificationFailed, (await gate.VerifyAndAdmitAsync(bytes, signature, trusted, keyId, Guid.NewGuid(), Lease, now, 0, ct)).RejectionCode);
        Assert.NotNull((await gate.VerifyAndAdmitAsync(bytes, signature, trusted, keyId, task.DeviceId, Lease, now, 0, ct)).Task);
        Assert.Equal(AdmissionResult.AlreadyAdmitted, (await gate.VerifyAndAdmitAsync(bytes, signature, trusted, keyId, task.DeviceId, Lease, now, 0, ct)).RejectionCode);
    }

    [Fact]
    public async Task Only_explicitly_trusted_rotation_keys_can_admit_tasks()
    {
        using var oldKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var newKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var oldPublic = oldKey.ExportSubjectPublicKeyInfo();
        var newPublic = newKey.ExportSubjectPublicKeyInfo();
        var keyId = TrustedSigningKeys.Fingerprint(oldPublic);
        var task = NewTask();
        var now = DateTimeOffset.UtcNow;
        var json = Json(task, now);
        var bytes = Encoding.UTF8.GetBytes(json);
        var signature = oldKey.SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var gate = new TaskAdmission(new FileExecutionJournal(temp.Paths));
        var ct = TestContext.Current.CancellationToken;
        Assert.Null((await gate.VerifyAndAdmitAsync(bytes, signature, new TrustedSigningKeys([newPublic]), keyId, task.DeviceId, Lease, now, 0, ct)).Task);
        Assert.NotNull((await gate.VerifyAndAdmitAsync(bytes, signature, new TrustedSigningKeys([oldPublic, newPublic]), keyId, task.DeviceId, Lease, now, 0, ct)).Task);
    }

    [Fact]
    public async Task Outcomes_are_recorded_once_and_unreported_tasks_are_listed_until_acknowledged()
    {
        var ct = TestContext.Current.CancellationToken;
        var journal = new FileExecutionJournal(temp.Paths);
        var running = NewTask();
        var finished = NewTask();
        Assert.True(await journal.TryAdmitAsync(running, Payload, Lease, ct));
        Assert.True(await journal.TryAdmitAsync(finished, Payload, Lease, ct));
        await journal.RecordOutcomeAsync(finished.TaskId, new TaskOutcome(TaskOutcome.Succeeded, "Done"), ct);
        await journal.RecordOutcomeAsync(finished.TaskId, new TaskOutcome(TaskOutcome.Failed, "Changed"), ct);

        var pending = await new FileExecutionJournal(temp.Paths).ListUnreportedAsync(10, ct);
        Assert.Equal(2, pending.Count);
        Assert.All(pending, p => Assert.Equal(Lease, p.LeaseId));
        Assert.Null(pending.Single(p => p.TaskId == running.TaskId).Outcome);
        Assert.Equal("Done", pending.Single(p => p.TaskId == finished.TaskId).Outcome!.Code);

        await journal.MarkReportedAsync(finished.TaskId, ct);
        Assert.Equal(running.TaskId, Assert.Single(await journal.ListUnreportedAsync(10, ct)).TaskId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => journal.RecordOutcomeAsync(Guid.NewGuid(), new TaskOutcome(TaskOutcome.Failed, "X"), ct));
    }
}
