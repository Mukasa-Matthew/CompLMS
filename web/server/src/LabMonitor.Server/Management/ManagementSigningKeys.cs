using System.Security.Cryptography;
using LabMonitor.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LabMonitor.Server.Management;

public static class SigningKeyStates
{
    /// <summary>Created; agents can be given its public key before it is used.</summary>
    public const string Pending = "Pending";
    /// <summary>The single key used for new signatures.</summary>
    public const string Active = "Active";
    /// <summary>Replaced by rotation; no longer used for new signatures.</summary>
    public const string Retired = "Retired";
    /// <summary>Must never be used again, for example after suspected compromise.</summary>
    public const string Revoked = "Revoked";
}

/// <summary>A task signing key. The private key never enters the database.</summary>
public sealed class ManagementSigningKey
{
    /// <summary>Uppercase hex SHA-256 of the DER SubjectPublicKeyInfo, as the agent computes it.</summary>
    public required string KeyId { get; set; }
    public required byte[] PublicKey { get; set; }
    public required string State { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public required string CreatedBy { get; set; }
    public DateTimeOffset? ActivatedAt { get; set; }
    public DateTimeOffset? RetiredAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

/// <summary>
/// P-256 private keys live as PKCS#8 PEM files (mode 0600) in a private directory (mode 0700)
/// outside the web root, configured by <c>LabMonitor:ManagementKeyDirectory</c>. Keys are created
/// only by the local <c>--create-management-signing-key</c> command; the web application can
/// activate or revoke them but cannot create or export them.
/// </summary>
public sealed class ManagementKeyStore(ServerDbContext db, IOptions<ServerOptions> options, IWebHostEnvironment environment, TimeProvider time)
{
    private const UnixFileMode Unsafe = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
                                        UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    public static string Fingerprint(byte[] subjectPublicKeyInfo) => Convert.ToHexString(SHA256.HashData(subjectPublicKeyInfo));

    /// <summary>Validated key directory, or null with the reason it cannot be used.</summary>
    public (string? Directory, string? Problem) ResolveDirectory(bool create = false)
    {
        var configured = options.Value.ManagementKeyDirectory;
        if (string.IsNullOrWhiteSpace(configured) || !Path.IsPathFullyQualified(configured)) return (null, "ManagementKeyDirectory is not configured.");
        if (OperatingSystem.IsWindows()) return (null, "Key storage requires Unix file permissions.");
        var directory = Path.GetFullPath(configured);
        var webRoot = Path.GetFullPath(environment.WebRootPath ?? Path.Combine(environment.ContentRootPath, "wwwroot"));
        if (directory == webRoot || directory.StartsWith(webRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return (null, "Key storage cannot be in the web root.");
        for (var path = new DirectoryInfo(directory); path is not null; path = path.Parent)
            if (path.Exists && path.LinkTarget is not null) return (null, "Key storage cannot use symlinks.");
        if (create) Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        if (!Directory.Exists(directory)) return (null, "Key storage directory does not exist.");
        if ((File.GetUnixFileMode(directory) & Unsafe) != 0) return (null, "Key storage directory must be private to the server account (0700).");
        return (directory, null);
    }

    /// <summary>Local command only. Writes the private key file and records the public key as Pending.</summary>
    public async Task<ManagementSigningKey> CreateAsync(string actor, CancellationToken ct)
    {
        if (OperatingSystem.IsWindows()) throw new InvalidOperationException("Key storage requires Unix file permissions.");
        var (directory, problem) = ResolveDirectory(create: true);
        if (directory is null) throw new InvalidOperationException(problem);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicKey = key.ExportSubjectPublicKeyInfo();
        var record = new ManagementSigningKey
        {
            KeyId = Fingerprint(publicKey), PublicKey = publicKey, State = SigningKeyStates.Pending, CreatedAt = time.GetUtcNow(), CreatedBy = actor,
        };
        var path = Path.Combine(directory, record.KeyId + ".pem");
        await using (var stream = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.WriteThrough,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        }))
        await using (var writer = new StreamWriter(stream))
        {
            await writer.WriteAsync(key.ExportPkcs8PrivateKeyPem());
        }

        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await ManagementRoles.LockAsync(db, ct);
            var coordinator = string.IsNullOrWhiteSpace(options.Value.RecoveryAnchorUrl) ? null : new RecoveryAnchorCoordinator(db, options.Value);
            var anchor = coordinator is null ? null : await coordinator.PrepareAsync(ct);
            db.ManagementSigningKeys.Add(record);
            await ManagementTrustBundle.BumpSequenceAsync(db, ct, ignoreUnverifiedReports: coordinator is not null);
            db.Audit(record.CreatedAt, actor, "management.key.created", record.KeyId);
            await db.SaveChangesAsync(ct);
            if (coordinator is not null) await coordinator.AdvanceAsync(anchor!, ct);
            await tx.CommitAsync(ct);
        }
        catch
        {
            File.Delete(path);
            throw;
        }

        return record;
    }

    /// <summary>Opens the private key for <paramref name="keyId"/> after checking file safety and the fingerprint.</summary>
    public ECDsa? OpenPrivateKey(string keyId)
    {
        var (directory, _) = ResolveDirectory();
        if (directory is null || keyId.Length != 64 || !keyId.All(Uri.IsHexDigit)) return null;
        var file = new FileInfo(Path.Combine(directory, keyId + ".pem"));
        if (!file.Exists || file.LinkTarget is not null || file.Length > 4096 || (file.UnixFileMode & Unsafe) != 0) return null;
        var key = ECDsa.Create();
        try
        {
            key.ImportFromPem(File.ReadAllText(file.FullName));
            if (key.KeySize != 256 || Fingerprint(key.ExportSubjectPublicKeyInfo()) != keyId) { key.Dispose(); return null; }
            return key;
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            key.Dispose();
            return null;
        }
    }

    /// <summary>Makes <paramref name="keyId"/> the signing key; the previous active key is retired.</summary>
    public async Task<string?> ActivateAsync(string keyId, string actor, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await ManagementRoles.LockAsync(db, ct);
        var coordinator = string.IsNullOrWhiteSpace(options.Value.RecoveryAnchorUrl) ? null : new RecoveryAnchorCoordinator(db, options.Value);
        var anchor = coordinator is null ? null : await coordinator.PrepareAsync(ct);
        var key = await db.ManagementSigningKeys.SingleOrDefaultAsync(k => k.KeyId == keyId, ct);
        if (key is null) return "Unknown key.";
        if (key.State is not (SigningKeyStates.Pending or SigningKeyStates.Retired)) return $"A {key.State.ToLowerInvariant()} key cannot be activated.";
        using (var privateKey = OpenPrivateKey(keyId))
            if (privateKey is null) return "The private key file is missing, unreadable or not private to the server account.";
        var now = time.GetUtcNow();
        foreach (var active in await db.ManagementSigningKeys.Where(k => k.State == SigningKeyStates.Active).ToListAsync(ct))
        {
            active.State = SigningKeyStates.Retired;
            active.RetiredAt = now;
            db.Audit(now, actor, "management.key.retired", active.KeyId);
        }
        key.State = SigningKeyStates.Active;
        key.ActivatedAt = now;
        db.Audit(now, actor, "management.key.activated", key.KeyId);
        await ManagementTrustBundle.BumpSequenceAsync(db, ct, ignoreUnverifiedReports: coordinator is not null);
        await db.SaveChangesAsync(ct);
        if (coordinator is not null) await coordinator.AdvanceAsync(anchor!, ct);
        await tx.CommitAsync(ct);
        return null;
    }

    /// <summary>Permanently stops using a key. Revoking the active key stops all dispatch until another is activated.</summary>
    public async Task<string?> RevokeAsync(string keyId, string actor, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await ManagementRoles.LockAsync(db, ct);
        var coordinator = string.IsNullOrWhiteSpace(options.Value.RecoveryAnchorUrl) ? null : new RecoveryAnchorCoordinator(db, options.Value);
        var anchor = coordinator is null ? null : await coordinator.PrepareAsync(ct);
        var key = await db.ManagementSigningKeys.SingleOrDefaultAsync(k => k.KeyId == keyId, ct);
        if (key is null) return "Unknown key.";
        if (key.State == SigningKeyStates.Revoked) return "The key is already revoked.";
        var now = time.GetUtcNow();
        key.State = SigningKeyStates.Revoked;
        key.RevokedAt = now;
        // Work already signed with this key but not yet acknowledged must not proceed silently.
        var affected = await db.DeviceTasks.Where(t => t.SigningKeyId == keyId && t.State == TaskStates.Leased)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.State, TaskStates.NeedsReview).SetProperty(t => t.UpdatedAt, now), ct);
        db.Audit(now, actor, "management.key.revoked", key.KeyId, affected > 0 ? $"{affected} leased task(s) moved to review" : null);
        await ManagementTrustBundle.BumpSequenceAsync(db, ct, ignoreUnverifiedReports: coordinator is not null);
        await db.SaveChangesAsync(ct);
        if (coordinator is not null) await coordinator.AdvanceAsync(anchor!, ct);
        await tx.CommitAsync(ct);
        return null;
    }
}
