using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using LabMonitor.Core.Configuration;
using LabMonitor.Core.Security;
using LabMonitor.Infrastructure.Persistence;
using Microsoft.Extensions.Logging;

namespace LabMonitor.Infrastructure.Security;

/// <summary>
/// Stores the site enrollment code in <c>secrets\enrollment-code.bin</c>. The installer writes
/// it as an administrator and the service reads it as its own account, so DPAPI machine scope
/// is used; access is restricted by the SYSTEM/Administrators-only ACL of the data directory.
/// The code is kept after enrollment so the device can enroll again if the server forgets it.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiEnrollmentCodeStore(AgentPaths paths, ILogger<DpapiEnrollmentCodeStore> logger) : IEnrollmentCodeStore
{
    private const int MaxFileBytes = 4 * 1024;

    private static readonly byte[] Entropy = "LabMonitor.EnrollmentCode.v1"u8.ToArray();

    public string FilePath => Path.Combine(paths.SecretsDirectory, "enrollment-code.bin");

    public async Task<string?> GetAsync(CancellationToken cancellationToken)
    {
        var info = new FileInfo(FilePath);
        if (!info.Exists)
        {
            return null;
        }

        try
        {
            if (info.Length > MaxFileBytes)
            {
                throw new InvalidDataException("file too large");
            }

            var protectedBytes = await File.ReadAllBytesAsync(FilePath, cancellationToken).ConfigureAwait(false);
            var plain = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.LocalMachine);
            try
            {
                return EnrollmentCode.Normalize(Encoding.UTF8.GetString(plain)) ?? throw new InvalidDataException("invalid code");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
        catch (Exception ex) when (ex is CryptographicException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            logger.LogError("Enrollment code could not be read ({Reason}); re-run install-service.ps1 with -EnrollmentCode.", ex.GetType().Name);
            return null;
        }
    }

    public async Task SaveAsync(string code, CancellationToken cancellationToken)
    {
        var normalized = EnrollmentCode.Normalize(code) ?? throw new ArgumentException("Invalid enrollment code.", nameof(code));
        var plain = Encoding.UTF8.GetBytes(normalized);
        try
        {
            var protectedBytes = ProtectedData.Protect(plain, Entropy, DataProtectionScope.LocalMachine);
            await AtomicFile.WriteAllBytesAsync(FilePath, protectedBytes, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public Task DeleteAsync(CancellationToken cancellationToken)
    {
        AtomicFile.TryDelete(FilePath);
        return Task.CompletedTask;
    }
}
