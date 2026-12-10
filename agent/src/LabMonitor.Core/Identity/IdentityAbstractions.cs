namespace LabMonitor.Core.Identity;

/// <summary>Reads firmware identifiers used for clone detection.</summary>
public interface IHardwareIdentifierSource
{
    /// <returns>Null when the identifiers cannot be read right now (e.g. WMI failure).</returns>
    Task<HardwareIdentifiers?> TryGetAsync(CancellationToken cancellationToken);
}

/// <summary>Durable storage for <see cref="AgentIdentity"/>.</summary>
public interface IIdentityStore
{
    Task<AgentIdentity?> LoadAsync(CancellationToken cancellationToken);

    Task SaveAsync(AgentIdentity identity, CancellationToken cancellationToken);
}

public interface IAgentIdentityProvider
{
    /// <summary>The initialized identity. Throws if <see cref="InitializeAsync"/> has not completed.</summary>
    AgentIdentity Current { get; }

    Task<AgentIdentity> InitializeAsync(CancellationToken cancellationToken);

    /// <summary>Records the server-issued device ID (null when the enrollment was revoked).</summary>
    Task<AgentIdentity> SetDeviceIdAsync(string? deviceId, CancellationToken cancellationToken);
}
