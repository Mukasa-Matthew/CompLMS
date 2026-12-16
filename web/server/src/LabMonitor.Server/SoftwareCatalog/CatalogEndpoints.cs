using System.Security.Cryptography;
using LabMonitor.Server.Dashboard;
using LabMonitor.Server.Data;
using LabMonitor.Server.Management;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LabMonitor.Server.SoftwareCatalog;

public static class CatalogEndpoints
{
    public static void MapCatalogEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/catalog/artifacts", async (ServerDbContext db, int? offset, int? limit, CancellationToken ct) =>
        {
            var query = db.CatalogArtifacts.AsNoTracking().OrderByDescending(a => a.UploadedAt).ThenBy(a => a.Id);
            var items = await query.Skip(Math.Max(0, offset ?? 0)).Take(Math.Clamp(limit ?? 25, 1, 100))
                .Select(a => new
                {
                    a.Id, a.FileName, a.ContainerType, a.Size, a.Sha256, a.State, a.UploadedAt, a.UploadedBy, a.AnalysisState,
                    a.Architecture, a.ArchitectureSource, a.SignatureStatus, a.MalwareStatus, a.MetadataStatus,
                    a.InstallerTechnology, a.ExtractedMetadata, HasIcon = a.Icon != null,
                }).ToListAsync(ct);
            return Results.Ok(new
            {
                total = await query.CountAsync(ct),
                items = items.Select(a => new
                {
                    a.Id, a.FileName, a.ContainerType, a.Size, a.Sha256, a.State, a.UploadedAt, a.UploadedBy, a.AnalysisState,
                    a.Architecture, a.ArchitectureSource, a.SignatureStatus, a.MalwareStatus, a.MetadataStatus,
                    a.InstallerTechnology, a.HasIcon, Extracted = ParseJson(a.ExtractedMetadata),
                }),
            });
        }).RequireAuthorization(ManagementPermissions.View);

        api.MapGet("/catalog/artifacts/{id:guid}", async (Guid id, ServerDbContext db, CancellationToken ct) =>
        {
            var a = await db.CatalogArtifacts.AsNoTracking().Where(x => x.Id == id).Select(x => new
            {
                x.Id, x.FileName, x.ContainerType, x.Size, x.Sha256, x.State, x.UploadedAt, x.UploadedBy, x.AnalysisState, x.AnalyzedAt,
                x.Architecture, x.ArchitectureSource, x.SignatureStatus, x.MalwareStatus, x.MetadataStatus, x.InstallerTechnology,
                x.InstallerTechnologyEvidence, x.IconSource, HasIcon = x.Icon != null, x.ExtractedMetadata, x.Suggestions,
                x.SignatureDetails, x.SignatureCheckedAt, x.MalwareDetails, x.MalwareScannedAt,
            }).SingleOrDefaultAsync(ct);
            if (a is null) return Results.NotFound();
            return Results.Ok(new
            {
                a.Id, a.FileName, a.ContainerType, a.Size, a.Sha256, a.State, a.UploadedAt, a.UploadedBy, a.AnalysisState, a.AnalyzedAt,
                a.Architecture, a.ArchitectureSource, a.SignatureStatus, a.MalwareStatus, a.MetadataStatus, a.InstallerTechnology,
                a.InstallerTechnologyEvidence, a.IconSource, a.HasIcon, Extracted = ParseJson(a.ExtractedMetadata), Suggestions = ParseJson(a.Suggestions),
                Signature = ParseJson(a.SignatureDetails), a.SignatureCheckedAt, Malware = ParseJson(a.MalwareDetails), a.MalwareScannedAt,
                // Facts LabMonitor itself established, as opposed to values the file reports about itself.
                Verified = new
                {
                    Sha256 = a.AnalysisState is "NeedsReview" ? "Recomputed from stored file and matches upload" : "Not yet rechecked",
                    Installation = "Not tested: no installation has been performed",
                },
            });
        }).RequireAuthorization(ManagementPermissions.View);

        // Image bytes come from an untrusted file: fixed type, no sniffing, and a sandboxing CSP.
        api.MapGet("/catalog/artifacts/{id:guid}/icon", async (Guid id, ServerDbContext db, HttpContext http, CancellationToken ct) =>
        {
            var icon = await db.CatalogArtifacts.AsNoTracking().Where(a => a.Id == id && a.Icon != null)
                .Select(a => new { a.Icon, a.IconContentType }).SingleOrDefaultAsync(ct);
            if (icon?.Icon is null || icon.IconContentType is not ("image/png" or "image/x-icon")) return Results.NotFound();
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
            http.Response.Headers.CacheControl = "private, max-age=300";
            return Results.Bytes(icon.Icon, icon.IconContentType);
        }).RequireAuthorization(ManagementPermissions.View);

        // Local scanner and code-signing readiness. Nothing is sent outside this server.
        api.MapGet("/catalog/security", async (InstallerSecurity security, CancellationToken ct) =>
            Results.Ok(new { Scanner = await security.ScannerHealthAsync(ct), CodeSigning = security.CodeSigningHealth() }))
            .RequireAuthorization(ManagementPermissions.View);

        // Re-runs analysis, signature verification and the malware scan (for example after freshclam).
        // A rejected artifact stays rejected: a later clean scan does not undo a malware match.
        api.MapPost("/catalog/artifacts/{id:guid}/recheck", async (Guid id, ServerDbContext db, HttpContext http, TimeProvider clock, CancellationToken ct) =>
        {
            var artifact = await db.CatalogArtifacts.SingleOrDefaultAsync(a => a.Id == id, ct);
            if (artifact is null) return Results.NotFound();
            if (artifact.State == ArtifactStates.Rejected) return Results.Conflict(new { error = "Malware was detected in this installer; it cannot be rechecked or released." });
            if (artifact.AnalysisState is "Queued" or "Analyzing") return Results.Accepted();
            artifact.AnalysisState = "Queued";
            artifact.AnalysisStartedAt = null;
            db.Audit(clock.GetUtcNow(), http.User.CurrentUsername(), "catalog.artifact.recheck_requested", id.ToString(), artifact.Sha256);
            await db.SaveChangesAsync(ct);
            return Results.Accepted();
        }).RequireAuthorization(ManagementPermissions.UploadPackage);

        api.MapPost("/catalog/artifacts", UploadAsync).RequireAuthorization(ManagementPermissions.UploadPackage)
            .WithMetadata(new Microsoft.AspNetCore.Mvc.DisableRequestSizeLimitAttribute());
    }

    private static async Task<IResult> UploadAsync(HttpContext http, ServerDbContext db, IOptions<ServerOptions> options, IWebHostEnvironment env, TimeProvider clock)
    {
        var settings = options.Value;
        var ct = http.RequestAborted;
        string name;
        try { name = Uri.UnescapeDataString(http.Request.Headers["X-Installer-Name"].ToString()); }
        catch (UriFormatException) { return Results.BadRequest(); }
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200 || name.Contains('/') || name.Contains('\\') || name.Any(char.IsControl)) return Results.BadRequest();
        var extension = Path.GetExtension(name).ToLowerInvariant();
        if (extension is not (".exe" or ".msi" or ".msix")) return Results.BadRequest(new { error = "Only EXE, MSI and MSIX files are accepted." });
        if (settings.CatalogDirectory is null || !Path.IsPathFullyQualified(settings.CatalogDirectory) || OperatingSystem.IsWindows()) return Results.Problem("Secure catalog storage is not configured.", statusCode: 503);
        var directory = Path.GetFullPath(settings.CatalogDirectory);
        var wwwroot = Path.GetFullPath(env.WebRootPath ?? Path.Combine(env.ContentRootPath, "wwwroot"));
        for (var path = new DirectoryInfo(wwwroot); path is not null; path = path.Parent)
            if (path.Exists && path.LinkTarget is not null) return Results.Problem("The web root cannot use symlinks when catalog storage is enabled.", statusCode: 503);
        if (directory == wwwroot || directory.StartsWith(wwwroot + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return Results.Problem("Catalog storage cannot be in the web root.", statusCode: 503);
        if (settings.CatalogMaxFileBytes <= 0 || settings.CatalogQuotaBytes < settings.CatalogMaxFileBytes || http.Request.ContentLength is null ||
            http.Request.ContentLength <= 0 || http.Request.ContentLength > settings.CatalogMaxFileBytes) return Results.BadRequest(new { error = "Invalid upload size." });

        // A configured storage path must not traverse a symlink. File names are generated server-side.
        for (var path = new DirectoryInfo(directory); path is not null; path = path.Parent)
            if (path.Exists && path.LinkTarget is not null) return Results.Problem("Catalog storage cannot use symlinks.", statusCode: 503);
        Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var unsafeAccess = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
                           UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
        if ((File.GetUnixFileMode(directory) & unsafeAccess) != 0)
            return Results.Problem("Catalog storage must be private to the server account.", statusCode: 503);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(58219241530871632)", ct);
        var used = Directory.EnumerateFiles(directory).Sum(path => new FileInfo(path).Length);
        if (used > settings.CatalogQuotaBytes - http.Request.ContentLength.Value) return Results.Problem("Catalog storage quota exceeded.", statusCode: 507);
        var id = Guid.NewGuid();
        var target = Path.Combine(directory, id.ToString("N") + ".quarantine");
        var keep = false;
        try
        {
            var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using (hash)
            {
                await using var stream = new FileStream(target, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.Asynchronous | FileOptions.WriteThrough, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite });
                var buffer = new byte[64 * 1024];
                var prefix = new byte[8];
                long size = 0;
                int read;
                while ((read = await http.Request.Body.ReadAsync(buffer, ct)) != 0)
                {
                    if (size + read > settings.CatalogMaxFileBytes || size + read > http.Request.ContentLength.Value) return Results.BadRequest(new { error = "Upload exceeds its declared size." });
                    if (size < prefix.Length) Array.Copy(buffer, 0, prefix, (int)size, (int)Math.Min(read, prefix.Length - size));
                    hash.AppendData(buffer, 0, read);
                    await stream.WriteAsync(buffer.AsMemory(0, read), ct);
                    size += read;
                }
                if (size != http.Request.ContentLength.Value || size < 8 || !Matches(extension, prefix)) return Results.BadRequest(new { error = "File content does not match its extension." });
                await stream.FlushAsync(ct);
                stream.Flush(true);
                var sha256 = Convert.ToHexString(hash.GetHashAndReset());
                // Uploads are serialized by the advisory lock above, so this check cannot race.
                // A second copy would only consume quarantine quota and split review history.
                var existingId = await db.CatalogArtifacts.Where(a => a.Sha256 == sha256).Select(a => (Guid?)a.Id).FirstOrDefaultAsync(ct);
                if (existingId is not null)
                    return Results.Conflict(new { error = "This installer is already in the catalog.", existingId });
                var artifact = new CatalogArtifact { Id = id, FileName = name, ContainerType = extension switch { ".exe" => "PE candidate", ".msi" => "Compound document candidate", _ => "ZIP candidate" }, Sha256 = sha256, Size = size, UploadedAt = clock.GetUtcNow(), UploadedBy = http.User.CurrentUsername() };
                db.CatalogArtifacts.Add(artifact);
                db.Audit(artifact.UploadedAt, artifact.UploadedBy, "catalog.artifact.uploaded", id.ToString(), artifact.Sha256);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                keep = true;
                return Results.Ok(new { artifact.Id, artifact.FileName, artifact.Size, artifact.Sha256, artifact.State, artifact.ContainerType });
            }
        }
        finally { if (!keep && File.Exists(target)) File.Delete(target); }
    }

    private static System.Text.Json.JsonElement? ParseJson(string? json)
    {
        if (json is null) return null;
        using var document = System.Text.Json.JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static bool Matches(string extension, byte[] p) => extension switch
    {
        ".exe" => p[0] == 'M' && p[1] == 'Z',
        ".msi" => p.AsSpan().SequenceEqual(new byte[] { 0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1 }),
        ".msix" => p[0] == 'P' && p[1] == 'K' && p[2] == 3 && p[3] == 4,
        _ => false
    };
}
