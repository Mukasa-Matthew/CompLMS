using System.Security.Cryptography;
using LabMonitor.Core.Communication;
using LabMonitor.Core.Management;
using LabMonitor.Infrastructure.Persistence;
using LabMonitor.Server.Management;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using AgentLeaseRequest = LabMonitor.Core.Management.TaskLeaseRequest;
using AgentProgressRequest = LabMonitor.Core.Management.TaskProgressRequest;
using AgentResultRequest = LabMonitor.Core.Management.TaskResultRequest;
using AgentPollRequest = LabMonitor.Core.Management.ManagementPollRequest;

namespace LabMonitor.Server.Tests;

public sealed class ReceiptAdmissionIntegrationTests
{
    [Fact]
    public async Task Server_signed_task_and_receipt_are_persisted_and_run_once()
    {
        var ct = TestContext.Current.CancellationToken;
        var directory = Path.Combine(Path.GetTempPath(), "labmonitor-receipt-test-" + Guid.NewGuid().ToString("N"));
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var device = Guid.NewGuid();
        var server = Guid.NewGuid();
        var generation = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var taskId = Guid.NewGuid();
        var task = TaskSigner.Sign(taskId, device, generation, 1, "RefreshInventory", "{}", now.AddSeconds(-5), now.AddMinutes(10), key);
        var receipt = ManagementDispatch.IssueReceipt(server, device, generation, 1, 1, now.AddSeconds(-5), key);
        var serverLease = new ManagementLease(taskId, Guid.NewGuid(), task.KeyId, Convert.ToBase64String(task.Payload), Convert.ToBase64String(task.Signature), Receipt: receipt);
        var wire = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(serverLease, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        var lease = System.Text.Json.JsonSerializer.Deserialize<ManagementPollResponse>(wire, LabMonitor.Core.Serialization.AgentJson.Options)!;
        var api = new Api { Next = lease };
        var handler = new ManagementPipelineTests.RecordingInventoryHandler();
        var paths = new LabMonitor.Core.Configuration.AgentPaths(directory);
        var settings = Options.Create(new ManagementOptions { Enabled = true, RecoveryServerId = server, AllowedTaskTypes = ["RefreshInventory"], TrustedSigningKeys = [Convert.ToBase64String(key.ExportSubjectPublicKeyInfo())] });
        ManagementTaskProcessor Processor() => new(api, new FileExecutionJournal(paths), new FileTrustStateStore(paths), [handler], settings,
            new ManagementPipelineTests.FixedIdentity(device), TimeProvider.System, NullLogger<ManagementTaskProcessor>.Instance);
        try
        {
            Assert.Equal(ManagementCycleOutcome.Completed, await Processor().RunOnceAsync(ct));
            Assert.Single(handler.Runs);
            var persisted = await new FileTrustStateStore(paths).LoadAsync(ct);
            Assert.Equal(3, persisted.State!.Version);
            Assert.Equal(generation, persisted.State.ReceiptWatermark!.Generation);
            Assert.NotNull(persisted.State.ReceiptEvidence);
            api.Next = lease with { LeaseId = Guid.NewGuid() };
            Assert.Equal(ManagementCycleOutcome.Rejected, await Processor().RunOnceAsync(ct));
            Assert.Single(handler.Runs);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class Api : IManagementApiClient
    {
        public ManagementPollResponse? Next;
        public Task<PollResult> PollAsync(AgentPollRequest request, CancellationToken cancellationToken) => Task.FromResult(new PollResult(ApiResult.Success(), Next));
        public Task<ApiResult> AcknowledgeAsync(Guid taskId, AgentLeaseRequest request, CancellationToken cancellationToken) => Task.FromResult(ApiResult.Success());
        public Task<ApiResult> ReportProgressAsync(Guid taskId, AgentProgressRequest request, CancellationToken cancellationToken) => Task.FromResult(ApiResult.Success());
        public Task<ApiResult> ReportResultAsync(Guid taskId, AgentResultRequest request, CancellationToken cancellationToken) => Task.FromResult(ApiResult.Success());
    }
}
