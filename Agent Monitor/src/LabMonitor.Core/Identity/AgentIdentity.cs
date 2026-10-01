namespace LabMonitor.Core.Identity;

/// <summary>
/// Persistent identity of this agent installation.
/// <para>
/// <see cref="InstallationId"/> is generated locally on first start and never derived from
/// hardware, hostname or network data. <see cref="DeviceId"/> is reserved for the identifier
/// the central server will issue during enrollment; it stays null until then.
/// </para>
/// </summary>
public sealed record AgentIdentity
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public required Guid InstallationId { get; init; }

    /// <summary>Server-managed device identifier (future enrollment). Null until enrolled.</summary>
    public string? DeviceId { get; init; }

    public required DateTimeOffset CreatedAtUtc { get; init; }

    /// <summary>
    /// One-way hash of the SMBIOS UUID and BIOS serial at creation time. Used only to detect
    /// that the identity file was copied to different hardware (e.g. by disk imaging).
    /// </summary>
    public string? HardwareBinding { get; init; }

    /// <summary>Set when this identity replaced another one because the hardware binding changed.</summary>
    public Guid? PreviousInstallationId { get; init; }

    public string? RegenerationReason { get; init; }
}
