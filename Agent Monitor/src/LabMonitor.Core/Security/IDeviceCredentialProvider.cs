namespace LabMonitor.Core.Security;

/// <summary>
/// Per-device credential issued by the server during (future) enrollment. Each device has
/// its own credential; there is no shared secret across machines.
/// </summary>
public sealed record DeviceCredential(string Scheme, string Token)
{
    /// <summary>Redacted so a credential can never leak through logging or diagnostics.</summary>
    public override string ToString() => $"{Scheme} ***";
}

public interface IDeviceCredentialProvider
{
    /// <returns>Null when the device has not been enrolled.</returns>
    Task<DeviceCredential?> GetAsync(CancellationToken cancellationToken);
}

/// <summary>Protected local storage for the device credential (written by future enrollment).</summary>
public interface IDeviceCredentialStore : IDeviceCredentialProvider
{
    Task SaveAsync(DeviceCredential credential, CancellationToken cancellationToken);

    Task DeleteAsync(CancellationToken cancellationToken);
}
