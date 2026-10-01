using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using LabMonitor.Core.Configuration;
using LabMonitor.Core.Security;
using LabMonitor.Core.Serialization;
using LabMonitor.Infrastructure.Persistence;
using Microsoft.Extensions.Logging;

namespace LabMonitor.Infrastructure.Security;

/// <summary>
/// Stores the per-device credential in <c>secrets\device-credential.bin</c>, encrypted with
/// DPAPI in the service account's user scope (LocalSystem or NT SERVICE\LabMonitorAgent),
/// inside a directory only SYSTEM and Administrators can access. Never written in plain text.
/// Changing the service account makes the file unreadable; the device then re-enrolls.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiDeviceCredentialStore(AgentPaths paths, ILogger<DpapiDeviceCredentialStore> logger) : IDeviceCredentialStore
{
    private const int MaxFileBytes = 16 * 1024;

    // Binds the blob to this purpose so other DPAPI data of the same account cannot be swapped in.
    private static readonly byte[] Entropy = "LabMonitor.DeviceCredential.v1"u8.ToArray();

    private readonly Lock _gate = new();
    private DeviceCredential? _cached;
    private bool _loaded;

    public string FilePath => Path.Combine(paths.SecretsDirectory, "device-credential.bin");

    public async Task<DeviceCredential?> GetAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_loaded)
            {
                return _cached;
            }
        }

        var credential = await LoadAsync(cancellationToken).ConfigureAwait(false);
        lock (_gate)
        {
            _cached = credential;
            _loaded = true;
        }

        return credential;
    }

    public async Task SaveAsync(DeviceCredential credential, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(credential);
        var plain = JsonSerializer.SerializeToUtf8Bytes(new StoredCredential(credential.Scheme, credential.Token), AgentJson.Options);
        try
        {
            var protectedBytes = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
            await AtomicFile.WriteAllBytesAsync(FilePath, protectedBytes, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }

        lock (_gate)
        {
            _cached = credential;
            _loaded = true;
        }

        logger.LogInformation("Device credential stored (DPAPI protected).");
    }

    public Task DeleteAsync(CancellationToken cancellationToken)
    {
        AtomicFile.TryDelete(FilePath);
        lock (_gate)
        {
            _cached = null;
            _loaded = true;
        }

        logger.LogInformation("Device credential removed.");
        return Task.CompletedTask;
    }

    private async Task<DeviceCredential?> LoadAsync(CancellationToken cancellationToken)
    {
        var info = new FileInfo(FilePath);
        if (!info.Exists)
        {
            return null;
        }

        byte[]? plain = null;
        try
        {
            if (info.Length > MaxFileBytes)
            {
                throw new InvalidDataException("file too large");
            }

            var protectedBytes = await File.ReadAllBytesAsync(FilePath, cancellationToken).ConfigureAwait(false);
            plain = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
            var stored = JsonSerializer.Deserialize<StoredCredential>(plain, AgentJson.Options);
            return stored is { Scheme.Length: > 0, Token.Length: > 0 }
                ? new DeviceCredential(stored.Scheme, stored.Token)
                : throw new InvalidDataException("incomplete credential");
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            // Message only: never include decrypted content in logs.
            logger.LogError("Device credential could not be read ({Reason}); continuing without credentials.", ex.GetType().Name);
            return null;
        }
        finally
        {
            if (plain is not null)
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
    }

    private sealed record StoredCredential(string Scheme, string Token);
}
