namespace LabMonitor.Core.Persistence;

public enum AgentRunState
{
    Running,
    Stopped,
}

/// <summary>
/// Local health record in <c>state\agent-status.json</c>. Lets the future LabMonitorUpdater
/// (and administrators) verify that a newly installed version started, reached the server,
/// and stopped cleanly, before committing an update or rolling back.
/// </summary>
public sealed record LocalAgentStatus
{
    public int SchemaVersion { get; init; } = 1;

    public required AgentRunState State { get; init; }

    public required string AgentVersion { get; init; }

    public required int ProcessId { get; init; }

    public required string Environment { get; init; }

    public required DateTimeOffset StartedAtUtc { get; init; }

    public required DateTimeOffset UpdatedAtUtc { get; init; }

    public DateTimeOffset? StoppedAtUtc { get; init; }

    /// <summary>True only when the agent shut down through the normal stop path.</summary>
    public bool CleanShutdown { get; init; }

    public DateTimeOffset? LastSuccessfulContactUtc { get; init; }

    public int ConsecutiveFailures { get; init; }

    public int PendingQueueItems { get; init; }

    public string? Status { get; init; }

    public IReadOnlyList<string> StatusReasons { get; init; } = [];
}

public interface ILocalAgentStatusStore
{
    Task WriteAsync(LocalAgentStatus status, CancellationToken cancellationToken);

    Task<LocalAgentStatus?> ReadAsync(CancellationToken cancellationToken);
}
