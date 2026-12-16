using System.Security.Cryptography;
using System.Text.Json;
using LabMonitor.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace LabMonitor.Server.Management;

public sealed record SignedTrustBundle(string KeyId, string Payload, string Signature);

/// <summary>
/// Authenticated trusted-key updates for agents. The bundle lists the public keys agents should
/// trust (pending, active and retired) and every revoked key ID, with a sequence number that only
/// increases. It is signed by the active key, so an agent accepts it only when it already trusts
/// that key: a compromised key cannot be used to vouch for keys the agents have never trusted.
/// </summary>
public static class ManagementTrustBundle
{
    public const int Version = 1;

    public static byte[] Serialize(long sequence, DateTimeOffset issuedAt, IEnumerable<byte[]> trusted, IEnumerable<string> revoked)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("Version", Version);
            writer.WriteNumber("Sequence", sequence);
            writer.WriteString("IssuedAt", issuedAt.ToUniversalTime().ToString("O"));
            writer.WriteStartArray("Trusted");
            foreach (var key in trusted) writer.WriteStringValue(Convert.ToBase64String(key));
            writer.WriteEndArray();
            writer.WriteStartArray("Revoked");
            foreach (var id in revoked) writer.WriteStringValue(id);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return buffer.ToArray();
    }

    /// <summary>The bundle for the current sequence, signed with the active key; null when none can be signed.</summary>
    public static async Task<SignedTrustBundle?> CreateAsync(ServerDbContext db, ManagementKeyStore keys, long sequence, DateTimeOffset now, CancellationToken ct)
    {
        if (sequence <= 0) return null;
        var all = await db.ManagementSigningKeys.AsNoTracking().OrderBy(k => k.CreatedAt).ThenBy(k => k.KeyId).ToListAsync(ct);
        var active = all.FirstOrDefault(k => k.State == SigningKeyStates.Active);
        if (active is null) return null;
        using var key = keys.OpenPrivateKey(active.KeyId);
        if (key is null) return null;
        var payload = Serialize(sequence, now,
            all.Where(k => k.State is SigningKeyStates.Pending or SigningKeyStates.Active or SigningKeyStates.Retired).Select(k => k.PublicKey),
            all.Where(k => k.State == SigningKeyStates.Revoked).Select(k => k.KeyId));
        var signature = key.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return new SignedTrustBundle(active.KeyId, Convert.ToBase64String(payload), Convert.ToBase64String(signature));
    }

    /// <summary>
    /// Records that the key set changed. Must be called inside the transaction that changes it, after
    /// taking the exclusive management lock. When independently anchored, ignore legacy unverified
    /// agent reports; the trusted anchor and database must already have been reconciled.
    /// </summary>
    public static async Task BumpSequenceAsync(ServerDbContext db, CancellationToken ct, bool ignoreUnverifiedReports = false)
    {
        var state = await ManagementRecovery.GetOrCreateStateAsync(db, ct);
        state.TrustSequence = checked((ignoreUnverifiedReports ? state.TrustSequence : Math.Max(state.TrustSequence, state.HighestReportedTrustSequence)) + 1);
    }
}
