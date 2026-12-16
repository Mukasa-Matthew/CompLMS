namespace LabMonitor.Core.Management;

/// <summary>How a task ended on this computer. Codes and details never contain secrets.</summary>
public sealed record TaskOutcome(string Outcome, string Code, string? Detail = null)
{
    public const string Succeeded = "Succeeded";
    public const string Failed = "Failed";
    public const string Rejected = "Rejected";
    /// <summary>Admitted but the agent stopped before recording a result. The task is never re-run.</summary>
    public const string Interrupted = "Interrupted";
}

/// <summary>An admitted task whose outcome the server has not yet acknowledged.</summary>
public sealed record UnreportedTask(Guid TaskId, Guid LeaseId, TaskOutcome? Outcome);

/// <summary>
/// Durable, fail-closed admission records. A successful admission must be persisted before
/// any handler runs. Records are never removed automatically, including after expiration.
/// </summary>
public interface IExecutionJournal
{
    /// <summary>Creates the admission record; false when one already exists (replay or duplicate delivery).</summary>
    Task<bool> TryAdmitAsync(TaskEnvelope verifiedTask, ReadOnlyMemory<byte> signedPayload, Guid leaseId, CancellationToken cancellationToken);

    /// <summary>Records the outcome once; a later call for the same task keeps the first outcome.</summary>
    Task RecordOutcomeAsync(Guid taskId, TaskOutcome outcome, CancellationToken cancellationToken);

    /// <summary>Marks that the server acknowledged the outcome.</summary>
    Task MarkReportedAsync(Guid taskId, CancellationToken cancellationToken);

    /// <summary>Admitted tasks without a server acknowledgement, oldest first and bounded.</summary>
    Task<IReadOnlyList<UnreportedTask>> ListUnreportedAsync(int max, CancellationToken cancellationToken);
}
