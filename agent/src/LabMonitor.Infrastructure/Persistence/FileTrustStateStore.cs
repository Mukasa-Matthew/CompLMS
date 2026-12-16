using System.Text.Json;
using System.Security.Cryptography;
using LabMonitor.Core.Configuration;
using LabMonitor.Core.Management;

namespace LabMonitor.Infrastructure.Persistence;

/// <summary>
/// Stores <see cref="TrustState"/> as <c>state/management-trust.json</c> in the protected data
/// directory. Writes go to a new temporary file, are flushed to disk and then renamed over the old
/// file, so a crash leaves either the old or the new state. Anything unreadable is reported as
/// corrupt; the caller then refuses to run tasks instead of guessing.
/// </summary>
public sealed class FileTrustStateStore(AgentPaths paths) : ITrustStateStore
{
    private const int MaxBytes = 64 * 1024;
    private static readonly string[] RequiredProperties = ["Version", "Sequence", "HighestEpoch", "BundleKeys", "RevokedKeyIds"];

    private string FilePath => Path.Combine(paths.StateDirectory, "management-trust.json");

    public async Task<TrustLoadResult> LoadAsync(CancellationToken cancellationToken)
    {
        var observed = false;
        try
        {
            var attributes = File.GetAttributes(FilePath);
            observed = true;
            if ((attributes & FileAttributes.ReparsePoint) != 0) return new(TrustLoadStatus.Corrupt, null);
            var file = new FileInfo(FilePath);
            if (file.Length is 0 or > MaxBytes || file.LinkTarget is not null) return new(TrustLoadStatus.Corrupt, null);
            var bytes = await File.ReadAllBytesAsync(file.FullName, cancellationToken).ConfigureAwait(false);
            if (bytes.Length is 0 or > MaxBytes) return new(TrustLoadStatus.Corrupt, null);
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 3 });
            if (document.RootElement.ValueKind != JsonValueKind.Object) return new(TrustLoadStatus.Corrupt, null);
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
                if (!names.Add(property.Name)) return new(TrustLoadStatus.Corrupt, null);
            if (!RequiredProperties.All(names.Contains) || names.Except(RequiredProperties.Concat(["ReceiptWatermark", "ReceiptEvidence"]), StringComparer.Ordinal).Any())
                return new(TrustLoadStatus.Corrupt, null);
            if (document.RootElement.TryGetProperty("ReceiptWatermark", out var receipt) && receipt.ValueKind != JsonValueKind.Null)
            {
                if (receipt.ValueKind != JsonValueKind.Object) return new(TrustLoadStatus.Corrupt, null);
                var properties = receipt.EnumerateObject().Select(p => p.Name).ToArray();
                string[] expected = ["Server", "Device", "Generation", "Epoch", "Sequence", "Issued", "Expires"];
                if (properties.Length != expected.Length || properties.Distinct(StringComparer.Ordinal).Count() != expected.Length || properties.Except(expected, StringComparer.Ordinal).Any())
                    return new(TrustLoadStatus.Corrupt, null);
            }
            if (document.RootElement.TryGetProperty("ReceiptEvidence", out var evidence) && evidence.ValueKind != JsonValueKind.Null)
            {
                if (evidence.ValueKind != JsonValueKind.Object) return new(TrustLoadStatus.Corrupt, null);
                var properties = evidence.EnumerateObject().Select(p => p.Name).ToArray();
                string[] required = ["KeyId", "Payload", "Signature"];
                if (!required.All(properties.Contains) || properties.Distinct(StringComparer.Ordinal).Count() != properties.Length || properties.Except(required.Append("PublicKey"), StringComparer.Ordinal).Any())
                    return new(TrustLoadStatus.Corrupt, null);
            }
            var state = JsonSerializer.Deserialize<TrustState>(bytes);
            if (state is null || state.Version is not (1 or 2 or 3) || (state.Version >= 2 && state.ReceiptWatermark is null) ||
                (state.Version == 3 && state.ReceiptEvidence is null) || (state.Version < 3 && state.ReceiptEvidence is not null) ||
                (state.Version == 1 && state.ReceiptWatermark is not null) || state.Sequence < 0 || state.HighestEpoch < 0 ||
                state.BundleKeys is null || state.BundleKeys.Count > 16 || state.RevokedKeyIds is null ||
                state.RevokedKeyIds.Any(id => id is null || id.Length != 64 || !id.All(Uri.IsHexDigit) || id != id.ToUpperInvariant()))
                return new(TrustLoadStatus.Corrupt, null);
            if (state.ReceiptWatermark is { } watermark && (watermark.Server == Guid.Empty || watermark.Device == Guid.Empty || watermark.Generation == Guid.Empty ||
                watermark.Epoch <= 0 || watermark.Sequence <= 0 || watermark.Issued < 0 || watermark.Expires <= watermark.Issued ||
                watermark.Expires - watermark.Issued > 86400 || watermark.Epoch > state.HighestEpoch)) return new(TrustLoadStatus.Corrupt, null);
            if (state.ReceiptEvidence is { } signed && (signed.KeyId is null || signed.KeyId.Length != 64 || !signed.KeyId.All(Uri.IsHexDigit) ||
                signed.Payload is null || signed.Payload.Length > 2732 || signed.Signature is null || signed.Signature.Length > 88 ||
                Convert.FromBase64String(signed.Payload).Length is 0 or > 2048 || Convert.FromBase64String(signed.Signature).Length != 64))
                return new(TrustLoadStatus.Corrupt, null);
            if (state.ReceiptEvidence?.PublicKey is { } publicKey)
            {
                if (publicKey.Length > 684) return new(TrustLoadStatus.Corrupt, null);
                var keyBytes = Convert.FromBase64String(publicKey);
                _ = new TrustedSigningKeys([keyBytes]);
                if (TrustedSigningKeys.Fingerprint(keyBytes) != state.ReceiptEvidence.KeyId) return new(TrustLoadStatus.Corrupt, null);
            }
            foreach (var key in state.BundleKeys)
            {
                if (key is null) return new(TrustLoadStatus.Corrupt, null);
                _ = new TrustedSigningKeys([Convert.FromBase64String(key)]);
            }
            return new(TrustLoadStatus.Loaded, state);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(observed ? TrustLoadStatus.Corrupt : TrustLoadStatus.Missing, null);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException or FormatException or CryptographicException or ArgumentException)
        {
            return new(TrustLoadStatus.Corrupt, null);
        }
    }

    public async Task SaveAsync(TrustState state, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);
        Directory.CreateDirectory(paths.StateDirectory);
        // A second agent process must not overwrite a newer durable watermark with stale state.
        // Lock contention fails closed; the worker may retry after the other process finishes.
        var lockPath = FilePath + ".lock";
        if (new FileInfo(lockPath).LinkTarget is not null ||
            File.Exists(lockPath) && (File.GetAttributes(lockPath) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Trust-state lock cannot be a symbolic link.");
        await using var stateLock = new FileStream(lockPath, new FileStreamOptions
        {
            Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None,
            Options = FileOptions.Asynchronous,
        });
        var previous = await LoadAsync(cancellationToken).ConfigureAwait(false);
        if (previous.Status == TrustLoadStatus.Corrupt || previous.State is { } old && !IsMonotonic(old, state))
            throw new IOException("Trust state is corrupt or the proposed update would roll it back.");
        var temporary = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, new FileStreamOptions
                         {
                             Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                             Options = FileOptions.WriteThrough,
                         }))
            {
                await JsonSerializer.SerializeAsync(stream, state, cancellationToken: cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, FilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static bool IsMonotonic(TrustState previous, TrustState next)
    {
        if (next.Version < previous.Version || next.Sequence < previous.Sequence || next.HighestEpoch < previous.HighestEpoch ||
            previous.RevokedKeyIds.Except(next.RevokedKeyIds, StringComparer.Ordinal).Any()) return false;
        if (next.Sequence == previous.Sequence && (!next.BundleKeys.SequenceEqual(previous.BundleKeys, StringComparer.Ordinal) ||
            !next.RevokedKeyIds.SequenceEqual(previous.RevokedKeyIds, StringComparer.Ordinal))) return false;
        if (previous.ReceiptWatermark is not { } old) return true;
        if (next.ReceiptWatermark is not { } current) return false;
        return current.Server == old.Server && current.Device == old.Device && current.Epoch >= old.Epoch &&
            current.Sequence >= old.Sequence && current.Issued >= old.Issued &&
            (current.Epoch == old.Epoch ? current.Generation == old.Generation : current.Generation != old.Generation);
    }
}
