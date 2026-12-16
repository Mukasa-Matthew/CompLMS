using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LabMonitor.Core.Management;

// Signature validation alone does not authorize execution: durable replay protection, the local
// allowlist, the rollback anchor and a registered handler are also required (see ManagementTaskProcessor).
public enum ManagementTaskType
{
    RestartDevice, ShutdownDevice, SleepDevice, RefreshInventory, CheckDeploymentReadiness,
    InstallSoftware, UninstallSoftware, UpgradeSoftware, VerifySoftware, ConfigureSoftware,
    ActivateSoftware, VerifyActivation, RestartApprovedService, CollectDiagnostics,
    LockWorkstation, WakeOnLanRelay
}

/// <summary>
/// Version 3 binds each task to the server's management generation and its monotonic epoch, and
/// carries typed parameters. Parameters are part of the signed bytes; each handler validates
/// them strictly against its own schema before doing anything.
/// </summary>
public sealed record TaskEnvelope(int Version, Guid TaskId, Guid DeviceId, Guid Generation, long Epoch, ManagementTaskType Type,
    JsonElement Parameters, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt);

public static class TaskEnvelopeVerifier
{
    public const int CurrentVersion = 3;
    public const int MaxPayloadBytes = 8192;
    private const int MaxParameterDepth = 4;
    /// <summary>Tolerated difference between the server's and the agent's clocks for IssuedAt.</summary>
    public static readonly TimeSpan MaxClockSkew = TimeSpan.FromMinutes(5);
    private static readonly string[] RequiredProperties = ["Version", "TaskId", "DeviceId", "Generation", "Epoch", "Type", "Parameters", "IssuedAt", "ExpiresAt"];
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter<ManagementTaskType>(allowIntegerValues: false) }
    };

    /// <summary>Verifies the exact signed bytes before parsing; never implies permission to execute.</summary>
    public static TaskEnvelope? Verify(ReadOnlySpan<byte> payload, ReadOnlySpan<byte> signature,
        ECDsa trustedPublicKey, Guid expectedDevice, DateTimeOffset now)
    {
        if (payload.IsEmpty || payload.Length > MaxPayloadBytes || signature.Length != 64 ||
            expectedDevice == Guid.Empty ||
            !trustedPublicKey.VerifyData(payload, signature, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            return null;

        try
        {
            // Reject duplicate properties anywhere, which otherwise have ambiguous JSON semantics.
            using var doc = JsonDocument.Parse(payload.ToArray(), new JsonDocumentOptions { MaxDepth = MaxParameterDepth + 1 });
            if (doc.RootElement.ValueKind != JsonValueKind.Object || HasDuplicateProperties(doc.RootElement)) return null;
            var names = doc.RootElement.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            if (names.Count != RequiredProperties.Length || !names.SetEquals(RequiredProperties)) return null;
            if (doc.RootElement.GetProperty("Parameters").ValueKind != JsonValueKind.Object) return null;

            var task = JsonSerializer.Deserialize<TaskEnvelope>(payload, JsonOptions);
            if (task is null || task.Version != CurrentVersion || task.TaskId == Guid.Empty || task.Generation == Guid.Empty ||
                task.Epoch <= 0 || task.DeviceId != expectedDevice || !Enum.IsDefined(task.Type) ||
                task.IssuedAt > now + MaxClockSkew || task.ExpiresAt <= now || task.ExpiresAt <= task.IssuedAt ||
                task.ExpiresAt - task.IssuedAt > TimeSpan.FromHours(24)) return null;
            return task with { Parameters = task.Parameters.Clone() };
        }
        catch (JsonException) { return null; }
    }

    private static bool HasDuplicateProperties(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in element.EnumerateObject())
                    if (!names.Add(property.Name) || HasDuplicateProperties(property.Value)) return true;
                return false;
            case JsonValueKind.Array:
                return element.EnumerateArray().Any(HasDuplicateProperties);
            default:
                return false;
        }
    }
}
