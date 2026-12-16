using System.Security.Cryptography;
using System.Text;
using LabMonitor.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace LabMonitor.Server.Management;

/// <summary>Canonical SHA-256 commitment to ordered signing-key identifiers, state and public bytes.</summary>
public static class RecoveryKeyCommitment
{
    public static async Task<string> ComputeAsync(ServerDbContext db, CancellationToken ct)
    {
        var keys = await db.ManagementSigningKeys.AsNoTracking().Select(k => new { k.KeyId, k.State, k.PublicKey }).ToListAsync(ct);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var key in keys.OrderBy(k => k.KeyId, StringComparer.Ordinal))
        {
            if (key.KeyId.Length != 64 || !key.KeyId.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F') ||
                key.State is not (SigningKeyStates.Pending or SigningKeyStates.Active or SigningKeyStates.Retired or SigningKeyStates.Revoked) || key.PublicKey is null || key.PublicKey.Length > 1024)
                throw new InvalidOperationException("Invalid signing key state; recovery integrity cannot be established.");
            hash.AppendData(Encoding.UTF8.GetBytes(key.KeyId + ":" + key.State + ":" + Convert.ToBase64String(key.PublicKey) + "\n"));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
