namespace LabMonitor.Server.SoftwareCatalog;

/// <summary>Quarantined upload. States: Quarantined (default) or Rejected (malware found). A rejected
/// artifact never leaves quarantine.</summary>
public sealed class CatalogArtifact
{
    public Guid Id { get; set; }
    public required string FileName { get; set; }
    public required string ContainerType { get; set; }
    public required string Sha256 { get; set; }
    public long Size { get; set; }
    public DateTimeOffset UploadedAt { get; set; }
    public required string UploadedBy { get; set; }
    public string State { get; set; } = "Quarantined";
    public string AnalysisState { get; set; } = "Queued";
    public DateTimeOffset? AnalysisStartedAt { get; set; }
    public string? Architecture { get; set; }
    public string? ArchitectureSource { get; set; }
    public string SignatureStatus { get; set; } = "VerificationUnavailable";
    public string MalwareStatus { get; set; } = "ScannerUnavailable";
    /// <summary>JSON <see cref="SignatureReport"/>: publisher, chain, timestamp and digest evidence.</summary>
    public string? SignatureDetails { get; set; }
    public DateTimeOffset? SignatureCheckedAt { get; set; }
    /// <summary>JSON <see cref="MalwareScanResult"/>: engine, signature database version and date.</summary>
    public string? MalwareDetails { get; set; }
    public DateTimeOffset? MalwareScannedAt { get; set; }
    /// <summary>JSON object of extracted fields, each with its value and source. Unverified, self-reported data.</summary>
    public string? ExtractedMetadata { get; set; }
    public string MetadataStatus { get; set; } = "Pending";
    public string? InstallerTechnology { get; set; }
    public string? InstallerTechnologyEvidence { get; set; }
    /// <summary>JSON array of suggested switches and detection rules. Never applied automatically.</summary>
    public string? Suggestions { get; set; }
    public byte[]? Icon { get; set; }
    public string? IconContentType { get; set; }
    public string? IconSource { get; set; }
    public DateTimeOffset? AnalyzedAt { get; set; }
}

public static class ArtifactStates
{
    public const string Quarantined = "Quarantined";
    /// <summary>Malware was detected. Terminal: the file stays quarantined and cannot be released.</summary>
    public const string Rejected = "Rejected";
}
