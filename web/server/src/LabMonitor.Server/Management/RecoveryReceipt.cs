using System.Security.Cryptography;
using System.Text.Json;

namespace LabMonitor.Server.Management;

/// <summary>
/// Domain-separated recovery receipt primitive. Verification proves provenance and binding only;
/// the caller must independently establish freshness using the trusted anchor and key policy.
/// This primitive is not wired to polling or management dispatch.
/// </summary>
public static class RecoveryReceipt
{
    private const string Purpose = "LabMonitor.RecoveryReceipt.v1";
    private const int MaxPayload = 2048;
    private static readonly string[] Fields = ["purpose", "server", "device", "generation", "epoch", "sequence", "issued", "expires"];
    public sealed record Data(Guid Server, Guid Device, Guid Generation, long Epoch, long Sequence, long Issued, long Expires);
    public sealed record Signed(byte[] Payload, byte[] Signature);

    public static Signed Sign(Data data, ECDsa key)
    {
        if (!Valid(data) || !IsP256(key)) throw new ArgumentException("Invalid receipt or key.");
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("purpose", Purpose);
            writer.WriteString("server", data.Server);
            writer.WriteString("device", data.Device);
            writer.WriteString("generation", data.Generation);
            writer.WriteNumber("epoch", data.Epoch);
            writer.WriteNumber("sequence", data.Sequence);
            writer.WriteNumber("issued", data.Issued);
            writer.WriteNumber("expires", data.Expires);
            writer.WriteEndObject();
        }
        var payload = buffer.ToArray();
        return new Signed(payload, key.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    public static Data? Verify(byte[] payload, byte[] signature, ECDsa key, Guid server, Guid device, DateTimeOffset now)
    {
        if (payload.Length is 0 or > MaxPayload || signature.Length != 64) return null;
        try
        {
            if (!IsP256(key)) return null;
            if (!key.VerifyData(payload, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) return null;
            using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 2 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var names = root.EnumerateObject().Select(p => p.Name).ToArray();
            if (names.Length != Fields.Length || names.Distinct(StringComparer.Ordinal).Count() != Fields.Length || names.Except(Fields, StringComparer.Ordinal).Any()) return null;
            if (root.GetProperty("purpose").GetString() != Purpose) return null;
            var receipt = new Data(root.GetProperty("server").GetGuid(), root.GetProperty("device").GetGuid(),
                root.GetProperty("generation").GetGuid(), root.GetProperty("epoch").GetInt64(), root.GetProperty("sequence").GetInt64(),
                root.GetProperty("issued").GetInt64(), root.GetProperty("expires").GetInt64());
            var current = now.ToUnixTimeSeconds();
            return Valid(receipt) && receipt.Server == server && receipt.Device == device && receipt.Issued <= current && current < receipt.Expires ? receipt : null;
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or CryptographicException or OverflowException)
        {
            return null;
        }
    }

    private static bool Valid(Data d) => d.Server != Guid.Empty && d.Device != Guid.Empty && d.Generation != Guid.Empty &&
        d.Epoch > 0 && d.Sequence > 0 && d.Issued >= 0 && d.Expires > d.Issued && d.Expires - d.Issued <= 86400;

    private static bool IsP256(ECDsa key) => key.KeySize == 256 && key.ExportParameters(false).Curve.Oid.Value == "1.2.840.10045.3.1.7";
}
