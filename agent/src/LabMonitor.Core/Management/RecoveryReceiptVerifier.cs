using System.Security.Cryptography;
using System.Text.Json;

namespace LabMonitor.Core.Management;

/// <summary>
/// Verifies a server-signed recovery receipt. A valid signature is not proof of freshness;
/// the server must also verify its independent anchor and the agent must persist monotonic state.
/// This verifier is not yet wired into the management worker.
/// </summary>
public static class RecoveryReceiptVerifier
{
    private static readonly string[] Fields = ["purpose", "server", "device", "generation", "epoch", "sequence", "issued", "expires"];
    public sealed record Receipt(Guid Server, Guid Device, Guid Generation, long Epoch, long Sequence, long Issued, long Expires);

    public static Receipt? Verify(byte[] payload, byte[] signature, TrustedSigningKeys keys, string? keyId,
        Guid server, Guid device, DateTimeOffset now)
    {
        if (payload.Length is 0 or > 2048 || signature.Length != 64 || server == Guid.Empty || device == Guid.Empty) return null;
        try
        {
            using var signer = keys.Open(keyId);
            if (signer is null || !signer.VerifyData(payload, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) return null;
            using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 2 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var names = root.EnumerateObject().Select(p => p.Name).ToArray();
            if (names.Length != Fields.Length || names.Distinct(StringComparer.Ordinal).Count() != Fields.Length || names.Except(Fields, StringComparer.Ordinal).Any()) return null;
            if (root.GetProperty("purpose").GetString() != "LabMonitor.RecoveryReceipt.v1") return null;
            var receipt = new Receipt(root.GetProperty("server").GetGuid(), root.GetProperty("device").GetGuid(), root.GetProperty("generation").GetGuid(),
                root.GetProperty("epoch").GetInt64(), root.GetProperty("sequence").GetInt64(), root.GetProperty("issued").GetInt64(), root.GetProperty("expires").GetInt64());
            var current = now.ToUnixTimeSeconds();
            return receipt.Server == server && receipt.Device == device && receipt.Generation != Guid.Empty && receipt.Epoch > 0 && receipt.Sequence > 0 &&
                receipt.Issued >= 0 && receipt.Expires > receipt.Issued && receipt.Expires - receipt.Issued <= 86400 &&
                receipt.Issued <= current && current < receipt.Expires ? receipt : null;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or CryptographicException or OverflowException)
        {
            return null;
        }
    }
}
