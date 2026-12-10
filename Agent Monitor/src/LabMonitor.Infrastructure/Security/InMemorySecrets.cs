using LabMonitor.Core.Security;

namespace LabMonitor.Infrastructure.Security;

/// <summary>
/// Development/test hosts without DPAPI: the credential lives only in memory, so the agent
/// enrolls again at every start. Nothing is ever written to disk.
/// </summary>
public sealed class InMemoryDeviceCredentialStore : IDeviceCredentialStore
{
    private volatile DeviceCredential? _credential;

    public Task<DeviceCredential?> GetAsync(CancellationToken cancellationToken) => Task.FromResult(_credential);

    public Task SaveAsync(DeviceCredential credential, CancellationToken cancellationToken)
    {
        _credential = credential;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(CancellationToken cancellationToken)
    {
        _credential = null;
        return Task.CompletedTask;
    }
}

/// <summary>Development/test hosts: the enrollment code comes from LABMONITOR_ENROLLMENT_CODE.</summary>
public sealed class EnvironmentEnrollmentCodeStore : IEnrollmentCodeStore
{
    public const string VariableName = "LABMONITOR_ENROLLMENT_CODE";

    private string? _code = EnrollmentCode.Normalize(Environment.GetEnvironmentVariable(VariableName));

    public Task<string?> GetAsync(CancellationToken cancellationToken) => Task.FromResult(_code);

    public Task SaveAsync(string code, CancellationToken cancellationToken)
    {
        _code = EnrollmentCode.Normalize(code) ?? throw new ArgumentException("Invalid enrollment code.", nameof(code));
        return Task.CompletedTask;
    }

    public Task DeleteAsync(CancellationToken cancellationToken)
    {
        _code = null;
        return Task.CompletedTask;
    }
}
