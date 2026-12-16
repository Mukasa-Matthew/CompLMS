using System.Security.Cryptography;
using System.Text;
using LabMonitor.Server.Management;
using LabMonitor.Core.Management;

namespace LabMonitor.Server.Tests;

public sealed class RecoveryReceiptTests
{
    [Fact]
    public void Signature_is_device_and_server_bound_and_expiring()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var attacker = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var now = DateTimeOffset.UtcNow;
        var data = new RecoveryReceipt.Data(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, 2, now.ToUnixTimeSeconds(), now.ToUnixTimeSeconds() + 60);
        var receipt = RecoveryReceipt.Sign(data, key);
        Assert.Equal(data, RecoveryReceipt.Verify(receipt.Payload, receipt.Signature, key, data.Server, data.Device, now));
        Assert.Null(RecoveryReceipt.Verify(receipt.Payload, receipt.Signature, key, Guid.NewGuid(), data.Device, now));
        Assert.Null(RecoveryReceipt.Verify(receipt.Payload, receipt.Signature, key, data.Server, Guid.NewGuid(), now));
        Assert.Null(RecoveryReceipt.Verify(receipt.Payload, receipt.Signature, attacker, data.Server, data.Device, now));
        Assert.Null(RecoveryReceipt.Verify(receipt.Payload, receipt.Signature, key, data.Server, data.Device, now.AddMinutes(1)));
        receipt.Payload[^2] ^= 1;
        Assert.Null(RecoveryReceipt.Verify(receipt.Payload, receipt.Signature, key, data.Server, data.Device, now));
    }

    [Fact]
    public void Even_a_signed_payload_with_duplicate_fields_is_rejected()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var server = Guid.NewGuid();
        var device = Guid.NewGuid();
        var payload = Encoding.UTF8.GetBytes($$"""{"purpose":"LabMonitor.RecoveryReceipt.v1","server":"{{server}}","device":"{{device}}","generation":"{{Guid.NewGuid()}}","epoch":1,"epoch":2,"sequence":1,"issued":{{now}},"expires":{{now + 60}}}""");
        var signature = key.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        Assert.Null(RecoveryReceipt.Verify(payload, signature, key, server, device, DateTimeOffset.FromUnixTimeSeconds(now)));
    }

    [Fact]
    public void Agent_verifies_server_signed_receipt_and_rejects_tampering_and_wrong_identity()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicKey = key.ExportSubjectPublicKeyInfo();
        var keys = new TrustedSigningKeys([publicKey]);
        var keyId = TrustedSigningKeys.Fingerprint(publicKey);
        var now = DateTimeOffset.UtcNow;
        var data = new RecoveryReceipt.Data(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 3, 4, now.ToUnixTimeSeconds(), now.ToUnixTimeSeconds() + 60);
        var signed = RecoveryReceipt.Sign(data, key);
        var verified = RecoveryReceiptVerifier.Verify(signed.Payload, signed.Signature, keys, keyId, data.Server, data.Device, now);
        Assert.NotNull(verified);
        Assert.Equal(data.Generation, verified.Generation);
        Assert.Null(RecoveryReceiptVerifier.Verify(signed.Payload, signed.Signature, keys, keyId, Guid.NewGuid(), data.Device, now));
        Assert.Null(RecoveryReceiptVerifier.Verify(signed.Payload, signed.Signature, keys, keyId, data.Server, data.Device, now.AddMinutes(1)));
        signed.Signature[0] ^= 1;
        Assert.Null(RecoveryReceiptVerifier.Verify(signed.Payload, signed.Signature, keys, keyId, data.Server, data.Device, now));
    }
}
