namespace LabMonitor.Server.Management;

/// <summary>
/// Durable queue record. A task is dispatchable only in the management generation it was
/// created in, while management is active and a signing key is available.
/// </summary>
public sealed class DeviceTask
{
    public Guid Id { get; set; }
    public Guid DeviceId { get; set; }
    public required string Type { get; set; }
    public required string State { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? LeaseUntil { get; set; }
    public Guid? LeaseId { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    /// <summary>Management generation at creation; tasks from earlier generations are never leased.</summary>
    public Guid Generation { get; set; }
    public string CreatedBy { get; set; } = "";
    public string? SigningKeyId { get; set; }
    public DateTimeOffset? LeasedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public int? ProgressPercent { get; set; }
    public string? ProgressMessage { get; set; }
    /// <summary>Outcome reported by the agent (Succeeded, Failed, Rejected, Interrupted) or set by review.</summary>
    public string? Outcome { get; set; }
    public string? ResultCode { get; set; }
    public string? ResultDetail { get; set; }
    /// <summary>Typed parameters as a JSON object, signed into the envelope. Never contains secrets.</summary>
    public string Parameters { get; set; } = "{}";
    /// <summary>Scheduled tasks are not leased before this time.</summary>
    public DateTimeOffset? NotBefore { get; set; }
    /// <summary>Groups tasks created together (several computers, a lab, or a deployment wave).</summary>
    public Guid? BatchId { get; set; }
    /// <summary>For relayed tasks (Wake-on-LAN): the computer acted upon, when it is not the one running the task.</summary>
    public Guid? TargetDeviceId { get; set; }
}

public static class TaskStates
{
    public const string Queued = "Queued";
    public const string Leased = "Leased";
    public const string Running = "Running";
    public const string Succeeded = "Succeeded";
    public const string Failed = "Failed";
    public const string Canceled = "Canceled";
    public const string Expired = "Expired";
    public const string NeedsReview = "NeedsReview";
    /// <summary>The agent deliberately did not act (for example someone was signed in).</summary>
    public const string Skipped = "Skipped";

    public static bool IsTerminal(string state) => state is Succeeded or Failed or Canceled or Expired or Skipped;
}
