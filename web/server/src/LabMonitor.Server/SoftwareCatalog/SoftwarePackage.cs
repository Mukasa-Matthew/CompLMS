namespace LabMonitor.Server.SoftwareCatalog;

/// <summary>An application in the catalog (for example "Git for Windows"). Names and publishers are entered or
/// corrected by an administrator; extracted metadata is only a suggestion.</summary>
public sealed class SoftwarePackage
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
    public string? Publisher { get; set; }
    public string? Description { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public required string CreatedBy { get; set; }
    public DateTimeOffset? ArchivedAt { get; set; }
    public string? ArchivedBy { get; set; }
    /// <summary>Licences owned. Null means licences are not counted (free applications).</summary>
    public int? LicenseSeats { get; set; }
}

/// <summary>
/// Lifecycle of one installable version: Draft → SecurityReviewed → ReadyForTesting → Tested → Approved,
/// with Revoked (terminal, after approval) and Archived (terminal). The upload states (Uploaded, Quarantined,
/// Analyzed) belong to the underlying <see cref="CatalogArtifact"/>.
/// </summary>
public static class VersionStates
{
    public const string Draft = "Draft";
    public const string SecurityReviewed = "SecurityReviewed";
    public const string ReadyForTesting = "ReadyForTesting";
    public const string Tested = "Tested";
    public const string Approved = "Approved";
    public const string Revoked = "Revoked";
    public const string Archived = "Archived";
}

public sealed class PackageVersion
{
    public Guid Id { get; set; }
    public Guid PackageId { get; set; }
    public Guid ArtifactId { get; set; }
    public required string Version { get; set; }
    public string State { get; set; } = VersionStates.Draft;
    public DateTimeOffset CreatedAt { get; set; }
    public required string CreatedBy { get; set; }

    // Installation profile (validated by PackageLifecycle.ValidateProfile). Executed without a shell.
    public List<string> InstallArguments { get; set; } = [];
    public List<int> SuccessExitCodes { get; set; } = [0];
    public List<int> RebootExitCodes { get; set; } = [];
    public int TimeoutMinutes { get; set; } = 30;
    public int MinFreeDiskMb { get; set; } = 1024;
    /// <summary>Uninstall registry DisplayName to verify; a trailing * matches a prefix.</summary>
    public string? DetectionDisplayName { get; set; }
    /// <summary>Expected DisplayVersion after installation.</summary>
    public string? DetectionVersion { get; set; }
    /// <summary>Exact or AtLeast.</summary>
    public string DetectionVersionMatch { get; set; } = "Exact";
    /// <summary>Arguments for the application's registered uninstaller, or null when uninstall is not supported.</summary>
    public List<string>? UninstallArguments { get; set; }
    /// <summary>Optional. Free applications leave this off and need nothing else.</summary>
    public bool RequiresLicense { get; set; }
    public string? LicenseNote { get; set; }

    /// <summary>SHA-256 over the artifact hash and every execution setting; any change produces a new hash.</summary>
    public string? ExecutionHash { get; set; }

    public DateTimeOffset? SecurityReviewedAt { get; set; }
    public string? SecurityReviewedBy { get; set; }
    public string? ReviewedSignatureStatus { get; set; }
    public string? ReviewedMalwareStatus { get; set; }
    /// <summary>Recorded justification when the signature is not Valid (Unsigned, Untrusted or Unsupported only).</summary>
    public string? SignatureExceptionReason { get; set; }

    public DateTimeOffset? TestedAt { get; set; }
    public string? TestedBy { get; set; }
    public string? TestEvidence { get; set; }
    public Guid? TestDeviceId { get; set; }
    public string? TestedExecutionHash { get; set; }
    public string? LastTestResult { get; set; }

    public DateTimeOffset? ApprovedAt { get; set; }
    public string? ApprovedBy { get; set; }
    public string? ApprovedExecutionHash { get; set; }
    public string? ApprovedSha256 { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }
    public string? RevokedBy { get; set; }
    public string? RevokedReason { get; set; }
}
