using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using LabMonitor.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LabMonitor.Server.SoftwareCatalog;

/// <summary>Bounded, read-only inspection; no installer is launched or trusted.</summary>
public sealed class CatalogAnalysisService(IServiceScopeFactory scopes, IOptions<ServerOptions> options, TimeProvider time, ILogger<CatalogAnalysisService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        do
        {
            try { await ProcessOneAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogWarning(ex, "Catalog analysis cycle failed"); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task ProcessOneAsync(CancellationToken ct)
    {
        // Keep work queued while storage is not configured; an operator can configure it later.
        if (string.IsNullOrWhiteSpace(options.Value.CatalogDirectory)) return;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ServerDbContext>();
        var now = time.GetUtcNow();
        // A crashed worker leaves no side effect on the artifact; stale claims may be inspected again.
        await db.CatalogArtifacts.Where(a => a.AnalysisState == "Analyzing" && a.AnalysisStartedAt < now.AddMinutes(-10))
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.AnalysisState, "Queued").SetProperty(a => a.AnalysisStartedAt, (DateTimeOffset?)null), ct);
        var id = await db.CatalogArtifacts.Where(a => a.AnalysisState == "Queued").OrderBy(a => a.UploadedAt)
            .Select(a => (Guid?)a.Id).FirstOrDefaultAsync(ct);
        if (id is null || await db.CatalogArtifacts.Where(a => a.Id == id && a.AnalysisState == "Queued")
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.AnalysisState, "Analyzing").SetProperty(a => a.AnalysisStartedAt, now), ct) != 1) return;
        var artifact = await db.CatalogArtifacts.SingleAsync(a => a.Id == id, ct);
        Reset(artifact);
        try
        {
            var directory = options.Value.CatalogDirectory;
            if (directory is null || !Path.IsPathFullyQualified(directory) || OperatingSystem.IsWindows()) throw new IOException("Catalog storage unavailable.");
            var path = Path.Combine(directory, artifact.Id.ToString("N") + ".quarantine");
            var file = new FileInfo(path);
            if (!file.Exists || file.LinkTarget is not null || file.Length != artifact.Size || file.Length > options.Value.CatalogMaxFileBytes) throw new IOException("Artifact unavailable or changed.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(120));
            var extension = Path.GetExtension(artifact.FileName).ToLowerInvariant();
            await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var digest = await SHA256.HashDataAsync(stream, timeout.Token);
                if (!CryptographicOperations.FixedTimeEquals(digest, Convert.FromHexString(artifact.Sha256))) throw new IOException("Artifact checksum mismatch.");
                if (extension == ".exe")
                {
                    artifact.Architecture = await ReadPeArchitectureAsync(stream, timeout.Token);
                    artifact.ArchitectureSource = artifact.Architecture is null ? null : "PE COFF machine";
                }
            }
            // A file that is not even a PE image gets no further parsing.
            if (extension != ".exe" || artifact.Architecture is not null)
                Apply(artifact, await InstallerInspector.InspectAsync(path, extension, timeout.Token));
            await CheckSecurityAsync(scope.ServiceProvider.GetRequiredService<InstallerSecurity>(), db, artifact, path, extension, ct);
            artifact.AnalysisState = "NeedsReview";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { Reset(artifact); artifact.MetadataStatus = MetadataStatuses.Failed; artifact.AnalysisState = "AnalysisFailed"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            logger.LogWarning("Catalog artifact {Id} could not be analyzed: {Reason}", artifact.Id, ex.GetType().Name);
            Reset(artifact);
            artifact.MetadataStatus = MetadataStatuses.Failed;
            artifact.AnalysisState = "AnalysisFailed";
        }
        artifact.AnalyzedAt = time.GetUtcNow();
        // Reviewed package versions depend on this evidence; withdraw them if it no longer holds.
        await PackageLifecycle.InvalidateForArtifactAsync(db, artifact, artifact.AnalyzedAt.Value, ct);
        db.Audit(artifact.AnalyzedAt.Value, "catalog-analysis", "catalog.artifact.analyzed", artifact.Id.ToString(),
            $"{artifact.AnalysisState}; metadata {artifact.MetadataStatus}; technology {artifact.InstallerTechnology ?? "unknown"}");
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Signature verification and a local malware scan. Results are stored as found; nothing here can
    /// approve a package. A malware match rejects the artifact permanently and it stays quarantined.
    /// </summary>
    internal async Task CheckSecurityAsync(InstallerSecurity security, ServerDbContext db, CatalogArtifact artifact, string path, string extension, CancellationToken ct)
    {
        var signature = artifact.Architecture is null && extension == ".exe"
            ? new SignatureReport(SignatureStatuses.Invalid, "Not a well-formed PE image.")
            : security.VerifySignature(path, extension);
        artifact.SignatureStatus = signature.Status;
        artifact.SignatureDetails = JsonSerializer.Serialize(signature, Json);
        artifact.SignatureCheckedAt = time.GetUtcNow();

        var scan = await security.ScanAsync(path, ct);
        artifact.MalwareStatus = scan.Status;
        artifact.MalwareDetails = JsonSerializer.Serialize(scan, Json);
        artifact.MalwareScannedAt = time.GetUtcNow();
        if (scan.Status == MalwareStatuses.Infected && artifact.State != ArtifactStates.Rejected)
        {
            artifact.State = ArtifactStates.Rejected;
            db.Audit(artifact.MalwareScannedAt.Value, "catalog-analysis", "catalog.artifact.malware_detected", artifact.Id.ToString(), scan.Signature ?? "unknown signature");
        }
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static void Reset(CatalogArtifact artifact)
    {
        artifact.Architecture = null;
        artifact.ArchitectureSource = null;
        artifact.ExtractedMetadata = null;
        artifact.MetadataStatus = MetadataStatuses.Pending;
        artifact.InstallerTechnology = null;
        artifact.InstallerTechnologyEvidence = null;
        artifact.Suggestions = null;
        artifact.Icon = null;
        artifact.IconContentType = null;
        artifact.IconSource = null;
        artifact.SignatureStatus = SignatureStatuses.VerificationUnavailable;
        artifact.SignatureDetails = null;
        artifact.SignatureCheckedAt = null;
        artifact.MalwareStatus = MalwareStatuses.Pending;
        artifact.MalwareDetails = null;
        artifact.MalwareScannedAt = null;
    }

    internal static void Apply(CatalogArtifact artifact, InstallerReport report)
    {
        artifact.MetadataStatus = report.MetadataStatus;
        artifact.ExtractedMetadata = report.Fields.Count == 0 ? null : JsonSerializer.Serialize(report.Fields, Json);
        artifact.Suggestions = report.Suggestions.Count == 0 ? null : JsonSerializer.Serialize(report.Suggestions, Json);
        artifact.InstallerTechnology = report.Technology;
        artifact.InstallerTechnologyEvidence = report.TechnologyEvidence;
        if (report.Architecture is not null && artifact.Architecture is null)
        {
            artifact.Architecture = report.Architecture;
            artifact.ArchitectureSource = report.ArchitectureSource;
        }
        artifact.Icon = report.Icon?.Data;
        artifact.IconContentType = report.Icon?.ContentType;
        artifact.IconSource = report.IconSource;
    }

    internal static async Task<string?> ReadPeArchitectureAsync(Stream stream, CancellationToken ct)
    {
        if (!stream.CanSeek || stream.Length < 64) return null;
        var header = new byte[64];
        stream.Position = 0;
        if (await stream.ReadAtLeastAsync(header, header.Length, false, ct) != header.Length || header[0] != 'M' || header[1] != 'Z') return null;
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(60));
        if (offset < 64 || offset > stream.Length - 6) return null;
        stream.Position = offset;
        var pe = new byte[6];
        if (await stream.ReadAtLeastAsync(pe, pe.Length, false, ct) != pe.Length || !pe.AsSpan(0, 4).SequenceEqual("PE\0\0"u8)) return null;
        return BinaryPrimitives.ReadUInt16LittleEndian(pe.AsSpan(4)) switch { 0x014c => "x86", 0x8664 => "x64", 0xaa64 => "ARM64", _ => null };
    }
}
