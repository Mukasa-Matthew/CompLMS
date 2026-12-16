using System.Security.Cryptography;
using System.Text.Json;

namespace LabMonitor.Server.Management;

public sealed record SignedTask(byte[] Payload, byte[] Signature, string KeyId);

/// <summary>
/// Creates a version-three payload (bound to the management generation and epoch, with typed parameters) in a fixed property order using UTC round-trip timestamps.
/// The exact bytes, not a reconstructed JSON object, are signed. No key is loaded from the
/// database: <see cref="ManagementKeyStore"/> opens the active key from private key storage.
/// </summary>
public static class TaskSigner
{
    private static readonly HashSet<string> AllowedTypes = new(StringComparer.Ordinal)
    {
        "RestartDevice", "ShutdownDevice", "SleepDevice", "RefreshInventory", "CheckDeploymentReadiness",
        "InstallSoftware", "UninstallSoftware", "UpgradeSoftware", "VerifySoftware", "ConfigureSoftware",
        "ActivateSoftware", "VerifyActivation", "RestartApprovedService", "CollectDiagnostics", "LockWorkstation", "WakeOnLanRelay"
    };

    public const int Version = 3;
    public const int MaxPayloadBytes = 8192;

    /// <param name="parametersJson">A JSON object built by a typed parameter builder; signed verbatim.</param>
    public static SignedTask Sign(Guid taskId, Guid deviceId, Guid generation, long epoch, string type, string parametersJson,
        DateTimeOffset issuedAt, DateTimeOffset expiresAt, ECDsa privateKey)
    {
        if (taskId == Guid.Empty || deviceId == Guid.Empty || generation == Guid.Empty || epoch <= 0 || !AllowedTypes.Contains(type) ||
            expiresAt <= issuedAt || expiresAt - issuedAt > TimeSpan.FromHours(24))
            throw new ArgumentException("Invalid task envelope.");
        using (var parameters = JsonDocument.Parse(parametersJson))
            if (parameters.RootElement.ValueKind != JsonValueKind.Object) throw new ArgumentException("Task parameters must be a JSON object.");
        if (privateKey.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7")
            throw new CryptographicException("Only P-256 signing keys are supported.");
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("Version", Version);
            writer.WriteString("TaskId", taskId);
            writer.WriteString("DeviceId", deviceId);
            writer.WriteString("Generation", generation);
            writer.WriteNumber("Epoch", epoch);
            writer.WriteString("Type", type);
            writer.WritePropertyName("Parameters");
            writer.WriteRawValue(parametersJson, skipInputValidation: false);
            writer.WriteString("IssuedAt", issuedAt.ToUniversalTime().ToString("O"));
            writer.WriteString("ExpiresAt", expiresAt.ToUniversalTime().ToString("O"));
            writer.WriteEndObject();
        }
        var payload = buffer.ToArray();
        if (payload.Length > MaxPayloadBytes) throw new ArgumentException("Task envelope is too large.");
        var signature = privateKey.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var keyId = Convert.ToHexString(SHA256.HashData(privateKey.ExportSubjectPublicKeyInfo()));
        return new SignedTask(payload, signature, keyId);
    }
}
