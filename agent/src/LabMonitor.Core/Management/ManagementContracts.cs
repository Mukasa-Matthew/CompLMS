using LabMonitor.Core.Communication;

namespace LabMonitor.Core.Management;

/// <summary>
/// Remote management is off unless explicitly enabled in the protected machine configuration,
/// with at least one trusted signing key and an allowlist of task types. Keys are never
/// accepted from the server: an administrator installs them with the agent configuration.
/// </summary>
public sealed class ManagementOptions
{
    public const string SectionName = "Management";

    public bool Enabled { get; set; }

    /// <summary>Pinned identity of the management server installation.</summary>
    public Guid RecoveryServerId { get; set; }

    /// <summary>Base64 DER SubjectPublicKeyInfo of P-256 server signing keys. Two may overlap during rotation.</summary>
    public List<string> TrustedSigningKeys { get; set; } = [];
    // Keys delivered later by authenticated trust bundles are added to these; revocations remove
    // keys permanently, including configured ones.

    /// <summary>Task types this computer may run. Empty means none.</summary>
    public List<string> AllowedTaskTypes { get; set; } = [];

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Upper bound for one handler run; the server lease is extended by progress reports.</summary>
    public TimeSpan TaskTimeout { get; set; } = TimeSpan.FromMinutes(4);
}

public static class ManagementRoutes
{
    public const string Poll = "api/v1/agents/management/poll";
    public static string Acknowledge(Guid taskId) => $"api/v1/agents/management/tasks/{taskId}/ack";
    public static string Progress(Guid taskId) => $"api/v1/agents/management/tasks/{taskId}/progress";
    public static string Result(Guid taskId) => $"api/v1/agents/management/tasks/{taskId}/result";
    public static string Artifact(Guid taskId) => $"api/v1/agents/management/tasks/{taskId}/artifact";
}

/// <summary>A server-signed list of trusted and revoked signing keys (see <see cref="ManagementTrust"/>).</summary>
public sealed record SignedTrustBundle
{
    public string? KeyId { get; init; }
    public string? Payload { get; init; }
    public string? Signature { get; init; }
}

public sealed record SignedRecoveryReceipt
{
    public string? KeyId { get; init; }
    public string? Payload { get; init; }
    public string? Signature { get; init; }
    /// <summary>Locally retained signer public key for historical watermark verification.</summary>
    public string? PublicKey { get; init; }
}

/// <summary>
/// A poll answer: an optional newer trust bundle and an optional leased task. Only signed payloads
/// are trusted, and only after verification against keys this computer already trusts.
/// </summary>
public sealed record ManagementPollResponse
{
    public Guid? TaskId { get; init; }
    public Guid? LeaseId { get; init; }
    public string? KeyId { get; init; }
    public string? Payload { get; init; }
    public string? Signature { get; init; }
    public SignedTrustBundle? Trust { get; init; }
    public SignedRecoveryReceipt? Receipt { get; init; }

    public bool HasTask => TaskId is not null || LeaseId is not null || Payload is not null;
}

public sealed record ManagementPollRequest
{
    public int ProtocolVersion { get; init; } = 4;
    /// <summary>Task types the local policy allows; the server never offers others.</summary>
    public IReadOnlyList<string> Capabilities { get; init; } = [];
    /// <summary>Sequence of the last trust bundle this computer accepted.</summary>
    public long TrustSequence { get; init; }
    /// <summary>Highest management epoch this computer has seen; lets the server notice that its database went back in time.</summary>
    public long HighestEpoch { get; init; }
}

public sealed record TaskLeaseRequest(Guid LeaseId);

public sealed record TaskProgressRequest(Guid LeaseId, int Percent, string? Message);

public sealed record TaskResultRequest(Guid LeaseId, string Outcome, string Code, string? Detail);

public sealed record PollResult(ApiResult Result, ManagementPollResponse? Response);

/// <summary>Outbound-only management transport over the existing authenticated agent channel.</summary>
public interface IManagementApiClient
{
    Task<PollResult> PollAsync(ManagementPollRequest request, CancellationToken cancellationToken);
    Task<ApiResult> AcknowledgeAsync(Guid taskId, TaskLeaseRequest request, CancellationToken cancellationToken);
    Task<ApiResult> ReportProgressAsync(Guid taskId, TaskProgressRequest request, CancellationToken cancellationToken);
    Task<ApiResult> ReportResultAsync(Guid taskId, TaskResultRequest request, CancellationToken cancellationToken);
}

/// <summary>An allowlisted, typed task implementation. There is deliberately no generic command handler.</summary>
public interface IManagementTaskHandler
{
    ManagementTaskType Type { get; }

    /// <param name="progress">Best-effort progress report (0-100 and a short message); also extends the server lease.</param>
    Task<TaskOutcome> ExecuteAsync(TaskEnvelope task, Func<int, string, CancellationToken, Task> progress, CancellationToken cancellationToken);

    /// <summary>Longer limit for handlers that need it (installations); null uses ManagementOptions.TaskTimeout.</summary>
    TimeSpan? MaxDuration(TaskEnvelope task) => null;
}

/// <summary>The lease of the task currently executing, for handlers that call back to the server (downloads).</summary>
public sealed class ActiveLease
{
    private (Guid TaskId, Guid LeaseId)? _current;

    public void Set(Guid taskId, Guid leaseId) => _current = (taskId, leaseId);
    public void Clear() => _current = null;

    /// <summary>The lease for this task, only while it is the one running.</summary>
    public Guid? For(Guid taskId) => _current is { } c && c.TaskId == taskId ? c.LeaseId : null;
}
