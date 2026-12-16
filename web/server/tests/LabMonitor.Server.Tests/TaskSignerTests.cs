using System.Security.Cryptography;
using System.Text.Json;
using LabMonitor.Server.Management;
using LabMonitor.Core.Management;

namespace LabMonitor.Server.Tests;

public sealed class TaskSignerTests
{
    [Fact]
    public void Signs_fixed_payload_bytes_with_explicit_device_and_key_fingerprint()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var task = Guid.NewGuid();
        var device = Guid.NewGuid();
        var now = DateTimeOffset.Parse("2026-12-11T12:00:00Z");
        var signed = TaskSigner.Sign(task, device, Guid.NewGuid(), 1, "RefreshInventory", "{}", now, now.AddMinutes(1), key);
        Assert.True(key.VerifyData(signed.Payload, signed.Signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(key.ExportSubjectPublicKeyInfo())), signed.KeyId);
        using var json = JsonDocument.Parse(signed.Payload);
        Assert.Equal(device, json.RootElement.GetProperty("DeviceId").GetGuid());
        Assert.Equal(task, json.RootElement.GetProperty("TaskId").GetGuid());
        Assert.Equal(3, json.RootElement.GetProperty("Version").GetInt32());
        Assert.Equal(1, json.RootElement.GetProperty("Epoch").GetInt64());
        Assert.NotNull(TaskEnvelopeVerifier.Verify(signed.Payload, signed.Signature, key, device, now));
        Assert.Null(TaskEnvelopeVerifier.Verify(signed.Payload, signed.Signature, key, Guid.NewGuid(), now));
        signed.Payload[^1] ^= 1;
        Assert.False(key.VerifyData(signed.Payload, signed.Signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        Assert.Null(TaskEnvelopeVerifier.Verify(signed.Payload, signed.Signature, key, device, now));
    }

    [Fact]
    public void Refuses_unknown_type_and_excessive_lifetime()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var now = DateTimeOffset.UtcNow;
        Assert.Throws<ArgumentException>(() => TaskSigner.Sign(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, "RunShell", "{}", now, now.AddMinutes(1), key));
        Assert.Throws<ArgumentException>(() => TaskSigner.Sign(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, "RefreshInventory", "{}", now, now.AddDays(2), key));
        Assert.Throws<ArgumentException>(() => TaskSigner.Sign(Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, 1, "RefreshInventory", "{}", now, now.AddMinutes(1), key));
        Assert.Throws<ArgumentException>(() => TaskSigner.Sign(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 0, "RefreshInventory", "{}", now, now.AddMinutes(1), key));
        Assert.Throws<ArgumentException>(() => TaskSigner.Sign(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, "RefreshInventory", "[]", now, now.AddMinutes(1), key));
    }
}
