using LabMonitor.Core.Communication;
using LabMonitor.Core.Configuration;
using LabMonitor.Core.Contracts;
using LabMonitor.Core.Identity;
using LabMonitor.Core.Security;
using Microsoft.Extensions.Logging;

namespace LabMonitor.Core.Services;

/// <summary>
/// Exchanges the site enrollment code for this device's own credential before anything is
/// sent, and discards the credential when the server reports it unknown (401) so the device
/// enrolls again. A blocked device (403) keeps its credential and simply backs off.
/// Without an enrollment code the agent sends unauthenticated requests, as before.
/// </summary>
public sealed class DeviceEnrollmentService(
    IDeviceCredentialProvider credentials,
    IEnrollmentCodeStore codes,
    IEnrollmentClient client,
    IAgentIdentityProvider identity,
    AgentRuntimeInfo runtime,
    ILogger<DeviceEnrollmentService> logger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <returns>Null when requests may be sent now; otherwise the outcome to report instead of sending.</returns>
    public async Task<ApiResult?> EnsureEnrolledAsync(CancellationToken cancellationToken)
    {
        if (credentials is not IDeviceCredentialStore store)
        {
            return null;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var credential = await store.GetAsync(cancellationToken).ConfigureAwait(false);
            var current = identity.Current;
            if (credential is not null && current.DeviceId is not null)
            {
                return null;
            }

            var code = await codes.GetAsync(cancellationToken).ConfigureAwait(false);
            if (code is null)
            {
                return null;
            }

            var request = new EnrollmentRequest
            {
                EnrollmentCode = code,
                InstallationId = current.InstallationId,
                PreviousInstallationId = current.PreviousInstallationId,
                Hostname = PayloadFactory.Hostname,
                AgentVersion = runtime.AgentVersion,
            };

            var result = await client.EnrollAsync(request, cancellationToken).ConfigureAwait(false);
            if (result.Result.IsSuccess && result.Response is { DeviceId: { } deviceId, CredentialScheme: { } scheme, Credential: { } token })
            {
                await store.SaveAsync(new DeviceCredential(scheme, token), cancellationToken).ConfigureAwait(false);
                await identity.SetDeviceIdAsync(deviceId, cancellationToken).ConfigureAwait(false);
                logger.LogInformation("Enrolled with the server as device {DeviceId}.", deviceId);
                return null;
            }

            return result.Result.Outcome switch
            {
                ApiOutcome.Success => ApiResult.Transient("Server returned an invalid enrollment response", result.Result.StatusCode),
                // Retrying cannot fix a refused code, but the data must be kept until IT staff fix it.
                ApiOutcome.AuthenticationFailure or ApiOutcome.Rejected => result.Result with
                {
                    Outcome = ApiOutcome.AuthenticationFailure,
                    Detail = $"enrollment refused (HTTP {result.Result.StatusCode}): the enrollment code is wrong, expired or revoked, or this device is blocked",
                },
                _ => result.Result,
            };
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <param name="usedCredential">The credential the failed request carried; a newer one is left alone.</param>
    public async Task HandleAuthenticationFailureAsync(ApiResult result, DeviceCredential? usedCredential, CancellationToken cancellationToken)
    {
        if (result.StatusCode != 401 || usedCredential is null || credentials is not IDeviceCredentialStore store)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = await store.GetAsync(cancellationToken).ConfigureAwait(false);
            if (current is null || current != usedCredential)
            {
                return;
            }

            await store.DeleteAsync(cancellationToken).ConfigureAwait(false);
            await identity.SetDeviceIdAsync(null, cancellationToken).ConfigureAwait(false);
            var hasCode = await codes.GetAsync(cancellationToken).ConfigureAwait(false) is not null;
            if (hasCode)
            {
                logger.LogWarning("The server no longer recognizes this device's credential. It was removed; the device will enroll again.");
            }
            else
            {
                logger.LogError("The server no longer recognizes this device's credential and no enrollment code is configured. Re-run install-service.ps1 with -EnrollmentCode.");
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>Runs enrollment before each request and reacts to credential rejections.</summary>
public sealed class EnrollingApiClient(
    IAgentApiClient inner,
    DeviceEnrollmentService enrollment,
    IDeviceCredentialProvider credentials) : IAgentApiClient
{
    public Task<ApiResult> SendHeartbeatAsync(HeartbeatRequest request, CancellationToken cancellationToken) =>
        SendAsync(ct => inner.SendHeartbeatAsync(request, ct), cancellationToken);

    public Task<ApiResult> SendInventoryAsync(InventoryReport report, CancellationToken cancellationToken) =>
        SendAsync(ct => inner.SendInventoryAsync(report, ct), cancellationToken);

    public Task<ApiResult> SendTelemetryAsync(TelemetryReport report, CancellationToken cancellationToken) =>
        SendAsync(ct => inner.SendTelemetryAsync(report, ct), cancellationToken);

    private async Task<ApiResult> SendAsync(Func<CancellationToken, Task<ApiResult>> send, CancellationToken cancellationToken)
    {
        var notReady = await enrollment.EnsureEnrolledAsync(cancellationToken).ConfigureAwait(false);
        if (notReady is not null)
        {
            return notReady;
        }

        var used = await credentials.GetAsync(cancellationToken).ConfigureAwait(false);
        var result = await send(cancellationToken).ConfigureAwait(false);
        if (result.Outcome == ApiOutcome.AuthenticationFailure)
        {
            await enrollment.HandleAuthenticationFailureAsync(result, used, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }
}
