using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LabMonitor.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LabMonitor.Server.SoftwareCatalog;

public sealed record InstallProfile(
    List<string>? InstallArguments,
    List<int>? SuccessExitCodes,
    List<int>? RebootExitCodes,
    int TimeoutMinutes,
    int MinFreeDiskMb,
    string? DetectionDisplayName,
    string? DetectionVersion,
    string? DetectionVersionMatch,
    List<string>? UninstallArguments,
    bool RequiresLicense,
    string? LicenseNote);

/// <summary>Result of a lifecycle operation: null error means success.</summary>
public readonly record struct LifecycleResult(string? Error, int StatusCode = 409)
{
    public static readonly LifecycleResult Ok = new(null, 200);
    public static LifecycleResult NotFound => new("Not found.", 404);
    public static LifecycleResult Invalid(string error) => new(error, 400);
    public static LifecycleResult Conflict(string error) => new(error, 409);
}

/// <summary>
/// Enforces the package approval gates. Every transition runs under one advisory lock, re-reads the
/// artifact's security evidence and is audited. Nothing here installs anything.
/// </summary>
public sealed class PackageLifecycle(ServerDbContext db, TimeProvider time, IOptions<ServerOptions> options)
{
    private const long LockKey = 58219241530871633;
    private static readonly string[] SignatureExceptions = [SignatureStatuses.Unsigned, SignatureStatuses.Untrusted, SignatureStatuses.Unsupported];
    private static readonly string[] Reviewed = [VersionStates.SecurityReviewed, VersionStates.ReadyForTesting, VersionStates.Tested, VersionStates.Approved];

    public async Task<(SoftwarePackage? Package, LifecycleResult Result)> CreatePackageAsync(string name, string? publisher, string? description, string actor, CancellationToken ct)
    {
        name = name?.Trim() ?? "";
        if (!ValidText(name, 1, 120) || !ValidText(publisher, 0, 120) || !ValidText(description, 0, 1000)) return (null, LifecycleResult.Invalid("Name (1–120 characters), publisher (up to 120) and description (up to 1000) must be plain text."));
        return await LockedAsync(async () =>
        {
            if (await db.SoftwarePackages.AnyAsync(p => p.Name == name && p.ArchivedAt == null, ct)) return (null, LifecycleResult.Conflict("A package with this name already exists."));
            var package = new SoftwarePackage { Id = Guid.NewGuid(), Name = name, Publisher = Blank(publisher), Description = Blank(description), CreatedAt = time.GetUtcNow(), CreatedBy = actor };
            db.SoftwarePackages.Add(package);
            db.Audit(package.CreatedAt, actor, "package.created", package.Id.ToString(), name);
            return ((SoftwarePackage?)package, LifecycleResult.Ok);
        }, ct);
    }

    public Task<LifecycleResult> UpdatePackageAsync(Guid id, string name, string? publisher, string? description, string actor, CancellationToken ct) =>
        LockedAsync(async () =>
        {
            name = name?.Trim() ?? "";
            if (!ValidText(name, 1, 120) || !ValidText(publisher, 0, 120) || !ValidText(description, 0, 1000)) return LifecycleResult.Invalid("Invalid package details.");
            var package = await db.SoftwarePackages.SingleOrDefaultAsync(p => p.Id == id, ct);
            if (package is null) return LifecycleResult.NotFound;
            if (package.ArchivedAt is not null) return LifecycleResult.Conflict("The package is archived.");
            if (await db.SoftwarePackages.AnyAsync(p => p.Id != id && p.Name == name && p.ArchivedAt == null, ct)) return LifecycleResult.Conflict("A package with this name already exists.");
            package.Name = name;
            package.Publisher = Blank(publisher);
            package.Description = Blank(description);
            db.Audit(time.GetUtcNow(), actor, "package.updated", id.ToString(), name);
            return LifecycleResult.Ok;
        }, ct);

    /// <summary>Sets how many licences are owned; null stops counting. Serialized with deployments by the lifecycle lock.</summary>
    public Task<LifecycleResult> SetLicenseSeatsAsync(Guid id, int? seats, string actor, CancellationToken ct) =>
        LockedAsync(async () =>
        {
            if (seats is < 1 or > LicenseUsage.MaxSeats) return LifecycleResult.Invalid($"The number of licences must be between 1 and {LicenseUsage.MaxSeats}, or empty to stop counting.");
            var package = await db.SoftwarePackages.SingleOrDefaultAsync(p => p.Id == id, ct);
            if (package is null) return LifecycleResult.NotFound;
            if (package.ArchivedAt is not null) return LifecycleResult.Conflict("The package is archived.");
            if (package.LicenseSeats == seats) return LifecycleResult.Ok;
            db.Audit(time.GetUtcNow(), actor, "package.licences_changed", id.ToString(),
                $"{(package.LicenseSeats?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "not counted")} → {(seats?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "not counted")}");
            package.LicenseSeats = seats;
            return LifecycleResult.Ok;
        }, ct);

    public async Task<(PackageVersion? Version, LifecycleResult Result)> AddVersionAsync(Guid packageId, Guid artifactId, string version, string actor, CancellationToken ct)
    {
        version = version?.Trim() ?? "";
        if (!ValidText(version, 1, 64)) return (null, LifecycleResult.Invalid("Version must be 1–64 characters."));
        return await LockedAsync(async () =>
        {
            var package = await db.SoftwarePackages.SingleOrDefaultAsync(p => p.Id == packageId, ct);
            if (package is null) return (null, LifecycleResult.NotFound);
            if (package.ArchivedAt is not null) return (null, LifecycleResult.Conflict("The package is archived."));
            var artifact = await db.CatalogArtifacts.SingleOrDefaultAsync(a => a.Id == artifactId, ct);
            if (artifact is null) return (null, LifecycleResult.Invalid("Installer not found."));
            if (artifact.State == ArtifactStates.Rejected) return (null, LifecycleResult.Conflict("Malware was detected in this installer."));
            if (await db.PackageVersions.AnyAsync(v => v.ArtifactId == artifactId && v.State != VersionStates.Archived, ct))
                return (null, LifecycleResult.Conflict("This installer is already used by another package version."));
            if (await db.PackageVersions.AnyAsync(v => v.PackageId == packageId && v.Version == version && v.State != VersionStates.Archived, ct))
                return (null, LifecycleResult.Conflict("This version already exists for the package."));
            var created = new PackageVersion { Id = Guid.NewGuid(), PackageId = packageId, ArtifactId = artifactId, Version = version, CreatedAt = time.GetUtcNow(), CreatedBy = actor };
            if (artifact.ContainerType.StartsWith("Compound", StringComparison.Ordinal)) created.RebootExitCodes = [3010, 1641];
            created.ExecutionHash = ExecutionHash(created, artifact.Sha256);
            db.PackageVersions.Add(created);
            db.Audit(created.CreatedAt, actor, "package.version.created", created.Id.ToString(), $"{package.Name} {version}; installer {artifact.Sha256}");
            return ((PackageVersion?)created, LifecycleResult.Ok);
        }, ct);
    }

    /// <summary>Changes execution settings. Any reviewed, tested or approved state falls back to SecurityReviewed:
    /// the new settings must be tested and approved again.</summary>
    public Task<LifecycleResult> UpdateProfileAsync(Guid versionId, InstallProfile profile, string actor, CancellationToken ct) =>
        LockedAsync(async () =>
        {
            if (ValidateProfile(profile) is { } error) return LifecycleResult.Invalid(error);
            var (version, artifact) = await LoadAsync(versionId, ct);
            if (version is null || artifact is null) return LifecycleResult.NotFound;
            if (version.State is VersionStates.Revoked or VersionStates.Archived) return LifecycleResult.Conflict($"A {version.State.ToLowerInvariant()} version cannot be changed.");
            version.InstallArguments = profile.InstallArguments ?? [];
            version.SuccessExitCodes = profile.SuccessExitCodes is { Count: > 0 } success ? success.Distinct().Order().ToList() : [0];
            version.RebootExitCodes = (profile.RebootExitCodes ?? []).Distinct().Order().ToList();
            version.TimeoutMinutes = profile.TimeoutMinutes;
            version.MinFreeDiskMb = profile.MinFreeDiskMb;
            version.DetectionDisplayName = Blank(profile.DetectionDisplayName);
            version.DetectionVersion = Blank(profile.DetectionVersion);
            version.DetectionVersionMatch = profile.DetectionVersionMatch ?? "Exact";
            version.UninstallArguments = profile.UninstallArguments;
            version.RequiresLicense = profile.RequiresLicense;
            version.LicenseNote = profile.RequiresLicense ? Blank(profile.LicenseNote) : null;
            var hash = ExecutionHash(version, artifact.Sha256);
            if (hash == version.ExecutionHash) return LifecycleResult.Ok;
            version.ExecutionHash = hash;
            var now = time.GetUtcNow();
            if (version.State is VersionStates.ReadyForTesting or VersionStates.Tested or VersionStates.Approved)
            {
                db.Audit(now, actor, "package.version.invalidated", version.Id.ToString(), $"Execution settings changed while {version.State}; testing and approval must be repeated.");
                ClearTestAndApproval(version);
                version.State = VersionStates.SecurityReviewed;
            }
            db.Audit(now, actor, "package.version.profile_updated", version.Id.ToString(), hash);
            return LifecycleResult.Ok;
        }, ct);

    public Task<LifecycleResult> SecurityReviewAsync(Guid versionId, string? signatureException, string actor, CancellationToken ct) =>
        LockedAsync(async () =>
        {
            var (version, artifact) = await LoadAsync(versionId, ct);
            if (version is null || artifact is null) return LifecycleResult.NotFound;
            if (version.State != VersionStates.Draft) return LifecycleResult.Conflict("Only a draft version can be security reviewed.");
            if (SecurityGate(artifact) is { } blocked) return LifecycleResult.Conflict(blocked);
            signatureException = Blank(signatureException);
            if (artifact.SignatureStatus != SignatureStatuses.Valid)
            {
                if (!SignatureExceptions.Contains(artifact.SignatureStatus))
                    return LifecycleResult.Conflict($"The signature check result is {artifact.SignatureStatus}; this cannot be accepted.");
                if (signatureException is null || !ValidText(signatureException, 20, 1000))
                    return LifecycleResult.Conflict($"The signature is {artifact.SignatureStatus}. Record why this installer is still trustworthy (at least 20 characters), for example where it was downloaded from and how its publisher was confirmed.");
            }
            else signatureException = null;
            var now = time.GetUtcNow();
            version.State = VersionStates.SecurityReviewed;
            version.SecurityReviewedAt = now;
            version.SecurityReviewedBy = actor;
            version.ReviewedSignatureStatus = artifact.SignatureStatus;
            version.ReviewedMalwareStatus = artifact.MalwareStatus;
            version.SignatureExceptionReason = signatureException;
            db.Audit(now, actor, "package.version.security_reviewed", version.Id.ToString(),
                $"signature {artifact.SignatureStatus}; malware {artifact.MalwareStatus}" + (signatureException is null ? "" : $"; exception: {signatureException}"));
            return LifecycleResult.Ok;
        }, ct);

    public Task<LifecycleResult> ReadyForTestingAsync(Guid versionId, string actor, CancellationToken ct) =>
        LockedAsync(async () =>
        {
            var (version, artifact) = await LoadAsync(versionId, ct);
            if (version is null || artifact is null) return LifecycleResult.NotFound;
            if (version.State != VersionStates.SecurityReviewed) return LifecycleResult.Conflict("The version must be security reviewed first.");
            if (StillReviewed(version, artifact) is { } changed) return LifecycleResult.Conflict(changed);
            if (version.DetectionDisplayName is null || version.DetectionVersion is null)
                return LifecycleResult.Conflict("Set how a successful installation is verified (application name and version) first.");
            version.State = VersionStates.ReadyForTesting;
            db.Audit(time.GetUtcNow(), actor, "package.version.ready_for_testing", version.Id.ToString(), version.ExecutionHash);
            return LifecycleResult.Ok;
        }, ct);

    /// <summary>Records the outcome of an installation on an isolated test computer. A failure keeps the version
    /// ready for testing so the profile can be corrected.</summary>
    public Task<LifecycleResult> RecordTestAsync(Guid versionId, bool passed, string? evidence, Guid? deviceId, string actor, CancellationToken ct) =>
        LockedAsync(async () =>
        {
            evidence = Blank(evidence);
            if (evidence is null || !ValidText(evidence, 20, 4000)) return LifecycleResult.Invalid("Describe what was tested and observed (20–4000 characters).");
            var (version, artifact) = await LoadAsync(versionId, ct);
            if (version is null || artifact is null) return LifecycleResult.NotFound;
            if (version.State != VersionStates.ReadyForTesting) return LifecycleResult.Conflict("The version is not ready for testing.");
            if (deviceId is not null && !await db.Devices.AnyAsync(d => d.Id == deviceId, ct)) return LifecycleResult.Invalid("Test computer not found.");
            var now = time.GetUtcNow();
            version.LastTestResult = passed ? "Passed" : "Failed";
            version.TestEvidence = evidence;
            version.TestDeviceId = deviceId;
            version.TestedAt = now;
            version.TestedBy = actor;
            if (passed)
            {
                version.State = VersionStates.Tested;
                version.TestedExecutionHash = version.ExecutionHash;
            }
            db.Audit(now, actor, passed ? "package.version.test_passed" : "package.version.test_failed", version.Id.ToString(), evidence.Length > 400 ? evidence[..400] : evidence);
            return LifecycleResult.Ok;
        }, ct);

    public Task<LifecycleResult> ApproveAsync(Guid versionId, string actor, CancellationToken ct) =>
        LockedAsync(async () =>
        {
            var (version, artifact) = await LoadAsync(versionId, ct);
            if (version is null || artifact is null) return LifecycleResult.NotFound;
            if (version.State != VersionStates.Tested) return LifecycleResult.Conflict("Only a tested version can be approved.");
            if (StillReviewed(version, artifact) is { } changed) return LifecycleResult.Conflict(changed);
            if (version.TestedExecutionHash != ExecutionHash(version, artifact.Sha256)) return LifecycleResult.Conflict("The execution settings changed after testing.");
            if (options.Value.PackageApprovalRequiresSecondPerson && string.Equals(version.TestedBy, actor, StringComparison.OrdinalIgnoreCase))
                return LifecycleResult.Conflict("A different administrator must approve the version than the one who recorded the test.");
            if (await VerifyStoredFileAsync(artifact, ct) is { } fileProblem) return LifecycleResult.Conflict(fileProblem);
            var now = time.GetUtcNow();
            version.State = VersionStates.Approved;
            version.ApprovedAt = now;
            version.ApprovedBy = actor;
            version.ApprovedExecutionHash = version.ExecutionHash;
            version.ApprovedSha256 = artifact.Sha256;
            db.Audit(now, actor, "package.version.approved", version.Id.ToString(), $"installer {artifact.Sha256}; settings {version.ExecutionHash}");
            return LifecycleResult.Ok;
        }, ct);

    public Task<LifecycleResult> RevokeAsync(Guid versionId, string? reason, string actor, CancellationToken ct) =>
        LockedAsync(async () =>
        {
            reason = Blank(reason);
            if (reason is null || !ValidText(reason, 5, 1000)) return LifecycleResult.Invalid("Give a reason (5–1000 characters).");
            var version = await db.PackageVersions.SingleOrDefaultAsync(v => v.Id == versionId, ct);
            if (version is null) return LifecycleResult.NotFound;
            if (version.State != VersionStates.Approved) return LifecycleResult.Conflict("Only an approved version can be revoked.");
            var now = time.GetUtcNow();
            version.State = VersionStates.Revoked;
            version.RevokedAt = now;
            version.RevokedBy = actor;
            version.RevokedReason = reason;
            db.Audit(now, actor, "package.version.revoked", version.Id.ToString(), reason);
            return LifecycleResult.Ok;
        }, ct);

    public Task<LifecycleResult> ArchiveVersionAsync(Guid versionId, string actor, CancellationToken ct) =>
        LockedAsync(async () =>
        {
            var version = await db.PackageVersions.SingleOrDefaultAsync(v => v.Id == versionId, ct);
            if (version is null) return LifecycleResult.NotFound;
            if (version.State == VersionStates.Approved) return LifecycleResult.Conflict("Revoke the approval before archiving.");
            if (version.State == VersionStates.Archived) return LifecycleResult.Ok;
            version.State = VersionStates.Archived;
            db.Audit(time.GetUtcNow(), actor, "package.version.archived", version.Id.ToString());
            return LifecycleResult.Ok;
        }, ct);

    public Task<LifecycleResult> ArchivePackageAsync(Guid packageId, string actor, CancellationToken ct) =>
        LockedAsync(async () =>
        {
            var package = await db.SoftwarePackages.SingleOrDefaultAsync(p => p.Id == packageId, ct);
            if (package is null) return LifecycleResult.NotFound;
            if (await db.PackageVersions.AnyAsync(v => v.PackageId == packageId && v.State == VersionStates.Approved, ct))
                return LifecycleResult.Conflict("Revoke approved versions before archiving the package.");
            var now = time.GetUtcNow();
            package.ArchivedAt ??= now;
            package.ArchivedBy ??= actor;
            await db.PackageVersions.Where(v => v.PackageId == packageId && v.State != VersionStates.Revoked)
                .ExecuteUpdateAsync(s => s.SetProperty(v => v.State, VersionStates.Archived), ct);
            db.Audit(now, actor, "package.archived", packageId.ToString(), package.Name);
            return LifecycleResult.Ok;
        }, ct);

    /// <summary>
    /// Called when an artifact's security evidence is re-established (recheck). Reviewed versions whose evidence
    /// no longer matches fall back to Draft; approval is withdrawn. Runs inside the caller's unit of work.
    /// </summary>
    public static async Task InvalidateForArtifactAsync(ServerDbContext db, CatalogArtifact artifact, DateTimeOffset now, CancellationToken ct)
    {
        var versions = await db.PackageVersions.Where(v => v.ArtifactId == artifact.Id && Reviewed.Contains(v.State)).ToListAsync(ct);
        foreach (var version in versions)
        {
            if (StillReviewed(version, artifact) is not { } reason) continue;
            db.Audit(now, "catalog-analysis", "package.version.invalidated", version.Id.ToString(), $"{reason} (was {version.State})");
            ClearTestAndApproval(version);
            version.State = VersionStates.Draft;
            version.SecurityReviewedAt = null;
            version.SecurityReviewedBy = null;
            version.ReviewedSignatureStatus = null;
            version.ReviewedMalwareStatus = null;
            version.SignatureExceptionReason = null;
        }
    }

    /// <summary>The checks deployment must repeat at dispatch time: approved, unchanged settings, unchanged evidence.</summary>
    public static string? DeploymentGate(PackageVersion version, CatalogArtifact artifact)
    {
        if (version.State != VersionStates.Approved) return "The package version is not approved.";
        if (version.ApprovedExecutionHash is null || version.ApprovedExecutionHash != ExecutionHash(version, artifact.Sha256)) return "The execution settings no longer match the approval.";
        if (version.ApprovedSha256 != artifact.Sha256) return "The installer does not match the approval.";
        return StillReviewed(version, artifact);
    }

    public static string? ValidateProfile(InstallProfile profile)
    {
        if (!ValidArguments(profile.InstallArguments)) return "Install arguments: at most 24, each up to 260 characters, no control characters.";
        if (profile.UninstallArguments is not null && !ValidArguments(profile.UninstallArguments)) return "Uninstall arguments: at most 24, each up to 260 characters, no control characters.";
        if (profile.SuccessExitCodes is { Count: > 16 } || profile.RebootExitCodes is { Count: > 16 }) return "At most 16 exit codes per list.";
        if (profile.SuccessExitCodes is { } success && profile.RebootExitCodes is { } reboot && success.Intersect(reboot).Any()) return "An exit code cannot mean both success and restart required.";
        if (profile.TimeoutMinutes is < 1 or > 240) return "Timeout must be between 1 and 240 minutes.";
        if (profile.MinFreeDiskMb is < 0 or > 1_000_000) return "Minimum free disk space is out of range.";
        if (!ValidText(profile.DetectionDisplayName, 0, 200) || Blank(profile.DetectionDisplayName) is { } name && (name[..^1].Contains('*') || name.TrimEnd('*').Trim().Length < 2))
            return "The application name to verify needs at least 2 characters; * is only allowed at the end.";
        if (!ValidText(profile.DetectionVersion, 0, 64)) return "The expected version must be up to 64 characters.";
        if (profile.DetectionVersionMatch is not (null or "Exact" or "AtLeast")) return "Version match must be Exact or AtLeast.";
        if (profile.DetectionVersionMatch == "AtLeast" && profile.DetectionVersion is { } v && !System.Version.TryParse(v, out _)) return "AtLeast needs a numeric version such as 2.56.1.2.";
        if (!ValidText(profile.LicenseNote, 0, 1000)) return "License note is too long.";
        return null;
    }

    /// <summary>Canonical hash of the artifact and every setting that affects what runs on a computer.</summary>
    public static string ExecutionHash(PackageVersion v, string artifactSha256)
    {
        var canonical = JsonSerializer.Serialize(new object?[]
        {
            1, artifactSha256, v.InstallArguments, v.SuccessExitCodes, v.RebootExitCodes, v.TimeoutMinutes, v.MinFreeDiskMb,
            v.DetectionDisplayName, v.DetectionVersion, v.DetectionVersionMatch, v.UninstallArguments,
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    private static string? SecurityGate(CatalogArtifact artifact)
    {
        if (artifact.State == ArtifactStates.Rejected) return "Malware was detected in this installer.";
        if (artifact.AnalysisState != "NeedsReview") return "The installer has not finished analysis.";
        if (artifact.MalwareStatus != MalwareStatuses.Clean) return $"The malware scan result is {artifact.MalwareStatus}; a clean scan with current definitions is required.";
        return null;
    }

    /// <summary>Null when the artifact's current evidence still matches what was reviewed.</summary>
    private static string? StillReviewed(PackageVersion version, CatalogArtifact artifact)
    {
        if (SecurityGate(artifact) is { } blocked) return blocked;
        if (artifact.SignatureStatus != version.ReviewedSignatureStatus) return $"The signature result changed from {version.ReviewedSignatureStatus} to {artifact.SignatureStatus}.";
        return null;
    }

    private static void ClearTestAndApproval(PackageVersion version)
    {
        version.TestedAt = null;
        version.TestedBy = null;
        version.TestedExecutionHash = null;
        version.ApprovedAt = null;
        version.ApprovedBy = null;
        version.ApprovedExecutionHash = null;
        version.ApprovedSha256 = null;
    }

    private async Task<string?> VerifyStoredFileAsync(CatalogArtifact artifact, CancellationToken ct)
    {
        var directory = options.Value.CatalogDirectory;
        if (directory is null || !Path.IsPathFullyQualified(directory)) return "Catalog storage is not configured.";
        var file = new FileInfo(Path.Combine(directory, artifact.Id.ToString("N") + ".quarantine"));
        if (!file.Exists || file.LinkTarget is not null || file.Length != artifact.Size) return "The stored installer is missing or changed.";
        await using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var digest = await SHA256.HashDataAsync(stream, ct);
        if (!CryptographicOperations.FixedTimeEquals(digest, Convert.FromHexString(artifact.Sha256))) return "The stored installer no longer matches its checksum.";
        // Approved artifacts are read-only on disk as well as in the database.
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file.FullName, UnixFileMode.UserRead);
        return null;
    }

    private async Task<(PackageVersion?, CatalogArtifact?)> LoadAsync(Guid versionId, CancellationToken ct)
    {
        var version = await db.PackageVersions.SingleOrDefaultAsync(v => v.Id == versionId, ct);
        if (version is null) return (null, null);
        return (version, await db.CatalogArtifacts.SingleOrDefaultAsync(a => a.Id == version.ArtifactId, ct));
    }

    private async Task<T> LockedAsync<T>(Func<Task<T>> action, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync($"SELECT pg_advisory_xact_lock({LockKey})", ct);
        var result = await action();
        var error = result switch { LifecycleResult r => r.Error, ValueTuple<SoftwarePackage?, LifecycleResult> p => p.Item2.Error, ValueTuple<PackageVersion?, LifecycleResult> p => p.Item2.Error, _ => null };
        if (error is not null) return result;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return result;
    }

    private static bool ValidArguments(List<string>? arguments) =>
        arguments is null || arguments.Count <= 24 && arguments.All(a => a is { Length: > 0 and <= 260 } && !a.Any(char.IsControl));

    private static bool ValidText(string? value, int min, int max) =>
        value is null ? min == 0 : value.Trim().Length >= min && value.Length <= max && !value.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'));

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
