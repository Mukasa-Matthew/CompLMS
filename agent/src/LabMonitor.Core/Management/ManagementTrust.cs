using System.Security.Cryptography;
using System.Text.Json;

namespace LabMonitor.Core.Management;

/// <summary>
/// Locally persisted trust state. <see cref="Sequence"/> and <see cref="HighestEpoch"/> only ever
/// increase; <see cref="RevokedKeyIds"/> only ever grows. Together they are this computer's
/// independent anchor against a restored server database.
/// </summary>
public sealed record TrustState
{
    public int Version { get; init; } = 1;
    /// <summary>Sequence of the last accepted trust bundle (0 = none yet).</summary>
    public long Sequence { get; init; }
    /// <summary>Highest management epoch seen in an admitted task.</summary>
    public long HighestEpoch { get; init; }
    /// <summary>Base64 SubjectPublicKeyInfo of keys trusted by the last accepted bundle.</summary>
    public IReadOnlyList<string> BundleKeys { get; init; } = [];
    /// <summary>Key IDs that must never be trusted again, even if configured locally.</summary>
    public IReadOnlyList<string> RevokedKeyIds { get; init; } = [];
    /// <summary>Last verified receipt watermark. Protected by the agent state directory ACL.</summary>
    public RecoveryReceiptVerifier.Receipt? ReceiptWatermark { get; init; }
    /// <summary>Signed evidence for the receipt watermark; version 3 states require it.</summary>
    public SignedRecoveryReceipt? ReceiptEvidence { get; init; }
}

public enum TrustLoadStatus { Missing, Loaded, Corrupt }

public sealed record TrustLoadResult(TrustLoadStatus Status, TrustState? State);

/// <summary>Durable storage for <see cref="TrustState"/>; writes must be atomic.</summary>
public interface ITrustStateStore
{
    Task<TrustLoadResult> LoadAsync(CancellationToken cancellationToken);
    Task SaveAsync(TrustState state, CancellationToken cancellationToken);
}

public sealed record TrustBundleResult(TrustState? State, string? RejectionCode)
{
    public const string UnknownSigner = "TrustBundleUnknownSigner";
    public const string BadSignature = "TrustBundleBadSignature";
    public const string Malformed = "TrustBundleMalformed";
    public const string NotNewer = "TrustBundleNotNewer";
    public const string SignerRevoked = "TrustBundleSignerRevoked";
}

/// <summary>
/// Trusted signing keys = locally configured keys ∪ keys from the last accepted bundle, minus every
/// key ever revoked. A bundle is accepted only when it is signed by a key that is trusted right now,
/// is strictly newer than the last accepted bundle and does not revoke its own signer. The server can
/// therefore rotate and revoke keys, but a forged or replayed bundle changes nothing.
/// </summary>
public sealed class ManagementTrust
{
    public const int BundleVersion = 1;
    public const int MaxBundleBytes = 16 * 1024;
    private const int MaxTrustedKeys = 16;
    private const int MaxRevokedKeys = 256;
    private static readonly string[] BundleProperties = ["Version", "Sequence", "IssuedAt", "Trusted", "Revoked"];

    private readonly IReadOnlyList<byte[]> configured;

    public ManagementTrust(IReadOnlyList<byte[]> configuredKeys, TrustState state)
    {
        configured = configuredKeys;
        State = state;
        Keys = Build(configuredKeys, state);
    }

    public TrustState State { get; private set; }

    public TrustedSigningKeys Keys { get; private set; }

    public bool HasTrustedKey => Keys.Count > 0;

    public TrustBundleResult TryApplyBundle(ReadOnlySpan<byte> payload, ReadOnlySpan<byte> signature, string? keyId)
    {
        if (payload.IsEmpty || payload.Length > MaxBundleBytes || signature.Length != 64) return new(null, TrustBundleResult.Malformed);
        using var signer = Keys.Open(keyId);
        if (signer is null) return new(null, TrustBundleResult.UnknownSigner);
        if (!signer.VerifyData(payload, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            return new(null, TrustBundleResult.BadSignature);

        long sequence;
        List<string> trusted;
        List<string> revoked;
        try
        {
            using var doc = JsonDocument.Parse(payload.ToArray(), new JsonDocumentOptions { MaxDepth = 3 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new(null, TrustBundleResult.Malformed);
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in root.EnumerateObject())
                if (!names.Add(property.Name)) return new(null, TrustBundleResult.Malformed);
            if (!names.SetEquals(BundleProperties) || root.GetProperty("Version").GetInt32() != BundleVersion)
                return new(null, TrustBundleResult.Malformed);
            sequence = root.GetProperty("Sequence").GetInt64();
            trusted = Strings(root.GetProperty("Trusted"), MaxTrustedKeys);
            revoked = Strings(root.GetProperty("Revoked"), MaxRevokedKeys);
            if (revoked.Any(id => id.Length != 64 || !id.All(Uri.IsHexDigit))) return new(null, TrustBundleResult.Malformed);
            foreach (var key in trusted) _ = new TrustedSigningKeys([Convert.FromBase64String(key)]);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or KeyNotFoundException or CryptographicException)
        {
            return new(null, TrustBundleResult.Malformed);
        }

        if (sequence <= State.Sequence) return new(null, TrustBundleResult.NotNewer);
        if (revoked.Contains(keyId!, StringComparer.OrdinalIgnoreCase)) return new(null, TrustBundleResult.SignerRevoked);

        var next = State with
        {
            Sequence = sequence,
            BundleKeys = trusted,
            RevokedKeyIds = [.. State.RevokedKeyIds.Union(revoked.Select(r => r.ToUpperInvariant()), StringComparer.Ordinal).Order(StringComparer.Ordinal)],
        };
        Replace(next);
        return new(next, null);
    }

    /// <summary>Records a newly seen epoch; returns the state to persist, or null when unchanged.</summary>
    public TrustState? ObserveEpoch(long epoch)
    {
        if (epoch <= State.HighestEpoch) return null;
        var next = State with { HighestEpoch = epoch };
        Replace(next);
        return next;
    }

    /// <summary>
    /// Compare an already signature-verified receipt with the persisted watermark. The caller must
    /// persist the returned state before admitting work. This does not establish server freshness.
    /// </summary>
    public TrustState? ObserveVerifiedReceipt(RecoveryReceiptVerifier.Receipt receipt)
    {
        var previous = State.ReceiptWatermark;
        if (receipt.Server == Guid.Empty || receipt.Device == Guid.Empty || receipt.Generation == Guid.Empty ||
            receipt.Epoch <= 0 || receipt.Sequence <= 0 || receipt.Issued < 0 || receipt.Expires <= receipt.Issued ||
            receipt.Expires - receipt.Issued > 86400 || receipt.Epoch < State.HighestEpoch || receipt.Sequence < State.Sequence) return null;
        if (previous is not null && (receipt.Server != previous.Server || receipt.Device != previous.Device ||
            receipt.Epoch < previous.Epoch || receipt.Sequence < previous.Sequence || receipt.Issued < previous.Issued ||
            (receipt.Epoch == previous.Epoch && receipt.Generation != previous.Generation) ||
            (receipt.Epoch > previous.Epoch && receipt.Generation == previous.Generation))) return null;
        if (previous == receipt) return State;
        var next = State with { Version = State.ReceiptEvidence is null ? 2 : 3, ReceiptWatermark = receipt, HighestEpoch = Math.Max(State.HighestEpoch, receipt.Epoch) };
        Replace(next);
        return next;
    }

    public TrustState AttachReceiptEvidence(SignedRecoveryReceipt evidence)
    {
        if (State.ReceiptWatermark is null) throw new InvalidOperationException("A verified receipt watermark is required.");
        var next = State with { Version = 3, ReceiptEvidence = evidence };
        Replace(next);
        return next;
    }

    private void Replace(TrustState next)
    {
        State = next;
        Keys = Build(configured, next);
    }

    private static TrustedSigningKeys Build(IReadOnlyList<byte[]> configuredKeys, TrustState state)
    {
        var revoked = state.RevokedKeyIds.ToHashSet(StringComparer.Ordinal);
        var all = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var key in configuredKeys.Concat(state.BundleKeys.Select(Convert.FromBase64String)))
        {
            var id = TrustedSigningKeys.Fingerprint(key);
            if (!revoked.Contains(id)) all.TryAdd(id, key);
        }

        return new TrustedSigningKeys(all.Values);
    }

    private static List<string> Strings(JsonElement array, int max)
    {
        if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() > max) throw new FormatException();
        return [.. array.EnumerateArray().Select(e => e.GetString() ?? throw new FormatException())];
    }
}
