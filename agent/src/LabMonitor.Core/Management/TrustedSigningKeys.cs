using System.Security.Cryptography;

namespace LabMonitor.Core.Management;

/// <summary>
/// An explicitly provisioned public-key set. Keys are identified by the uppercase SHA-256
/// fingerprint of their DER SubjectPublicKeyInfo. Never populate this set from a task response.
/// </summary>
public sealed class TrustedSigningKeys
{
    private readonly Dictionary<string, byte[]> keys = new(StringComparer.Ordinal);

    public TrustedSigningKeys(IEnumerable<byte[]> trustedPublicKeys)
    {
        foreach (var input in trustedPublicKeys)
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(input, out var read);
            if (read != input.Length || key.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7")
                throw new CryptographicException("Only complete P-256 public keys are supported.");
            var id = Fingerprint(input);
            keys.Add(id, input.ToArray());
        }
    }

    public int Count => keys.Count;

    public static string Fingerprint(ReadOnlySpan<byte> subjectPublicKeyInfo) =>
        Convert.ToHexString(SHA256.HashData(subjectPublicKeyInfo));

    public ECDsa? Open(string? keyId)
    {
        if (keyId is null || !keys.TryGetValue(keyId, out var bytes)) return null;
        var key = ECDsa.Create();
        try { key.ImportSubjectPublicKeyInfo(bytes, out _); return key; }
        catch { key.Dispose(); throw; }
    }
}
