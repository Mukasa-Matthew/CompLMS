using Microsoft.Extensions.Logging;

namespace LabMonitor.Core.Identity;

/// <summary>
/// Loads or creates the installation identity and detects cloned identity files.
/// </summary>
public sealed class AgentIdentityService(
    IIdentityStore store,
    IHardwareIdentifierSource hardwareSource,
    TimeProvider timeProvider,
    ILogger<AgentIdentityService> logger) : IAgentIdentityProvider
{
    public const string HardwareMismatchReason =
        "hardware-binding-mismatch: identity file found on different hardware (disk image clone or motherboard replacement)";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private AgentIdentity? _current;

    public AgentIdentity Current =>
        _current ?? throw new InvalidOperationException("Agent identity has not been initialized.");

    public async Task<AgentIdentity> InitializeAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_current is not null)
            {
                return _current;
            }

            var stored = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
            var binding = await TryComputeBindingAsync(cancellationToken).ConfigureAwait(false);
            var now = timeProvider.GetUtcNow();

            AgentIdentity identity;
            if (stored is null)
            {
                identity = new AgentIdentity
                {
                    InstallationId = Guid.NewGuid(),
                    CreatedAtUtc = now,
                    HardwareBinding = binding,
                };
                await store.SaveAsync(identity, cancellationToken).ConfigureAwait(false);
                logger.LogInformation(
                    "Generated new installation identity {InstallationId} (hardware binding {BindingState}).",
                    identity.InstallationId,
                    binding is null ? "unavailable" : "recorded");
            }
            else if (stored.HardwareBinding is not null && binding is not null
                     && !string.Equals(stored.HardwareBinding, binding, StringComparison.Ordinal))
            {
                identity = new AgentIdentity
                {
                    InstallationId = Guid.NewGuid(),
                    CreatedAtUtc = now,
                    HardwareBinding = binding,
                    PreviousInstallationId = stored.InstallationId,
                    RegenerationReason = HardwareMismatchReason,
                    // A server-issued device ID belongs to the original machine and must not be reused.
                    DeviceId = null,
                };
                await store.SaveAsync(identity, cancellationToken).ConfigureAwait(false);
                logger.LogWarning(
                    "Installation identity {PreviousInstallationId} belongs to different hardware. Generated new identity {InstallationId}.",
                    stored.InstallationId,
                    identity.InstallationId);
            }
            else if (stored.HardwareBinding is null && binding is not null)
            {
                identity = stored with { HardwareBinding = binding };
                await store.SaveAsync(identity, cancellationToken).ConfigureAwait(false);
                logger.LogInformation("Recorded hardware binding for installation identity {InstallationId}.", identity.InstallationId);
            }
            else
            {
                identity = stored;
                logger.LogInformation(
                    "Loaded installation identity {InstallationId} created {CreatedAtUtc:o}. DeviceId={DeviceId}",
                    identity.InstallationId,
                    identity.CreatedAtUtc,
                    identity.DeviceId ?? "(not enrolled)");
            }

            _current = identity;
            return identity;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AgentIdentity> SetDeviceIdAsync(string? deviceId, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = Current;
            if (string.Equals(current.DeviceId, deviceId, StringComparison.Ordinal))
            {
                return current;
            }

            var updated = current with { DeviceId = deviceId };
            await store.SaveAsync(updated, cancellationToken).ConfigureAwait(false);
            _current = updated;
            return updated;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<string?> TryComputeBindingAsync(CancellationToken cancellationToken)
    {
        try
        {
            var identifiers = await hardwareSource.TryGetAsync(cancellationToken).ConfigureAwait(false);
            return identifiers is null ? null : HardwareBinding.Compute(identifiers);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Never regenerate an identity because of a transient read failure.
            logger.LogWarning(ex, "Could not read hardware identifiers; clone detection skipped for this start.");
            return null;
        }
    }
}
