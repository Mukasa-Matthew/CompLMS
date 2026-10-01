using LabMonitor.Core.Security;

namespace LabMonitor.Infrastructure.Security;

/// <summary>Until enrollment exists, the agent has no device credential.</summary>
public sealed class NullDeviceCredentialProvider : IDeviceCredentialProvider
{
    public Task<DeviceCredential?> GetAsync(CancellationToken cancellationToken) => Task.FromResult<DeviceCredential?>(null);
}
