using System.Security.Cryptography;
using System.Text;
using LabMonitor.Core.Management;

namespace LabMonitor.Tests.Security;

public sealed class TaskEnvelopeTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-11T12:00:00Z");
    private static readonly Guid Device = Guid.Parse("a3beb7b1-4ce5-4601-88b9-cc7c4a1b717c");
    private static readonly Guid Task = Guid.Parse("82902ff2-10f0-4b06-aa88-b6ff84670e62");
    private static readonly Guid Generation = Guid.Parse("0b7f4b8a-5d8e-4d4c-9f39-35b2f3a1d0c1");
    private static string Payload(string extra = "", string type = "RefreshInventory", string expiry = "2026-12-11T13:00:00Z", int version = 3, string issued = "2026-12-11T11:00:00Z") =>
        $$"""{"Version":{{version}},"TaskId":"{{Task}}","DeviceId":"{{Device}}","Generation":"{{Generation}}","Epoch":7,"Type":"{{type}}","Parameters":{},"IssuedAt":"{{issued}}","ExpiresAt":"{{expiry}}"{{extra}}}""";

    private static TaskEnvelope? Verify(string json, Guid? expected = null, bool tamper = false, bool wrongKey = false)
    {
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var payload = Encoding.UTF8.GetBytes(json);
        var signature = signer.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        if (tamper) payload[0] ^= 1;
        return TaskEnvelopeVerifier.Verify(payload, signature, wrongKey ? other : signer, expected ?? Device, Now);
    }

    [Fact] public void Accepts_valid_signed_envelope() { Assert.Equal(Task, Verify(Payload())?.TaskId); Assert.Equal(Generation, Verify(Payload())?.Generation); }
    [Fact] public void Rejects_version_one_and_missing_generation()
    {
        Assert.Null(Verify(Payload(version: 1)));
        Assert.Null(Verify(Payload().Replace($"\"Generation\":\"{Generation}\",", "", StringComparison.Ordinal)));
        Assert.Null(Verify(Payload().Replace(Generation.ToString(), Guid.Empty.ToString(), StringComparison.Ordinal)));
    }
    [Fact] public void Tolerates_small_clock_skew_only()
    {
        Assert.NotNull(Verify(Payload(issued: "2026-12-11T12:04:00Z")));
        Assert.Null(Verify(Payload(issued: "2026-12-11T12:06:00Z")));
    }
    [Fact] public void Rejects_tampering_and_wrong_key() { Assert.Null(Verify(Payload(), tamper: true)); Assert.Null(Verify(Payload(), wrongKey: true)); }
    [Fact] public void Rejects_wrong_device_and_expired_task() { Assert.Null(Verify(Payload(), Guid.NewGuid())); Assert.Null(Verify(Payload(expiry: "2026-12-11T12:00:00Z"))); }
    [Fact] public void Rejects_unknown_types_extra_and_duplicate_fields()
    {
        Assert.Null(Verify(Payload(type: "RunShell")));
        Assert.Null(Verify(Payload(extra: ",\"Command\":\"anything\"")));
        Assert.Null(Verify(Payload(extra: ",\"Version\":3")));
    }
    [Fact] public void Rejects_excessive_validity() => Assert.Null(Verify(Payload(expiry: "2026-12-13T12:00:00Z")));
    [Fact] public void Rejects_missing_required_fields_and_oversized_payloads()
    {
        Assert.Null(Verify(Payload().Replace("\"Type\":\"RefreshInventory\",", "", StringComparison.Ordinal)));
        Assert.Null(Verify(Payload(extra: ",\"Padding\":\"" + new string('a', 5000) + "\"")));
    }
}
