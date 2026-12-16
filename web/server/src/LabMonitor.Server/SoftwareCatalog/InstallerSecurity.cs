using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Options;

namespace LabMonitor.Server.SoftwareCatalog;

public sealed record CodeSigningHealth(string Status, string Detail, int CustomRoots, bool OnlineRevocation, IReadOnlyList<string> Formats);

/// <summary>
/// Runs the local security checks for a quarantined installer: Authenticode verification (PE only on this
/// server) and a local ClamAV scan. Neither check executes the file and neither sends it anywhere.
/// </summary>
public sealed class InstallerSecurity(ClamAvScanner scanner, IOptions<ServerOptions> options, TimeProvider time, ILogger<InstallerSecurity> logger)
{
    private const int MaxRootFiles = 32;
    private const long MaxRootFileBytes = 64 * 1024;

    public SignatureReport VerifySignature(string path, string extension)
    {
        if (extension != ".exe")
            return new(SignatureStatuses.Unsupported, extension switch
            {
                ".msi" => "MSI signatures cannot be verified on this server. Verify on Windows (Get-AuthenticodeSignature) or install osslsigncode.",
                ".msix" => "MSIX package signatures cannot be verified on this server. Verify on Windows (Get-AuthenticodeSignature).",
                _ => "Unsupported container.",
            });
        try
        {
            var roots = LoadRoots(out var problem);
            // A configured but unusable root set must not silently fall back to the system store.
            if (problem is not null) return new(SignatureStatuses.VerificationUnavailable, problem);
            try { return AuthenticodeVerifier.VerifyPe(path, time.GetUtcNow(), roots, options.Value.CodeSigningOnlineRevocation); }
            finally { foreach (var root in roots ?? []) root.Dispose(); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            logger.LogWarning("Signature verification could not run: {Reason}", ex.GetType().Name);
            return new(SignatureStatuses.VerificationUnavailable, "Signature verification could not run on this server.");
        }
    }

    public Task<MalwareScanResult> ScanAsync(string path, CancellationToken ct) => scanner.ScanAsync(path, ct);

    public Task<ScannerHealth> ScannerHealthAsync(CancellationToken ct) => scanner.CheckHealthAsync(ct);

    public CodeSigningHealth CodeSigningHealth()
    {
        X509Certificate2Collection? roots;
        string? problem;
        try { roots = LoadRoots(out problem); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            return new("Unavailable", "The configured code-signing roots could not be read.", 0, options.Value.CodeSigningOnlineRevocation, ["EXE"]);
        }

        var count = roots?.Count ?? 0;
        foreach (var root in roots ?? []) root.Dispose();
        if (problem is not null) return new("Unavailable", problem, 0, options.Value.CodeSigningOnlineRevocation, ["EXE"]);
        var detail = count > 0
            ? $"Authenticode (EXE) is verified against {count} operator-provided root certificate(s) only."
            : "Authenticode (EXE) is verified against this server's system trust store. Publishers whose roots are missing are reported as Untrusted.";
        return new("Ready", detail + " MSI and MSIX are reported as Unsupported.", count, options.Value.CodeSigningOnlineRevocation, ["EXE"]);
    }

    /// <summary>Operator-verified roots from <see cref="ServerOptions.CodeSigningRootsDirectory"/>; null when not configured.</summary>
    private X509Certificate2Collection? LoadRoots(out string? problem)
    {
        problem = null;
        var directory = options.Value.CodeSigningRootsDirectory;
        if (string.IsNullOrWhiteSpace(directory)) return null;
        if (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory))
        {
            problem = "The code-signing roots directory does not exist.";
            throw new IOException(problem);
        }

        var roots = new X509Certificate2Collection();
        foreach (var file in Directory.EnumerateFiles(directory).Order(StringComparer.Ordinal).Take(MaxRootFiles))
        {
            var info = new FileInfo(file);
            if (info.LinkTarget is not null || info.Length > MaxRootFileBytes || info.Extension.ToLowerInvariant() is not (".pem" or ".crt" or ".cer")) continue;
            var certificate = X509CertificateLoader.LoadCertificateFromFile(file);
            // Only self-signed CA certificates can act as roots.
            if (certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData) &&
                certificate.Extensions.OfType<X509BasicConstraintsExtension>().Any(b => b.CertificateAuthority))
                roots.Add(certificate);
            else certificate.Dispose();
        }

        if (roots.Count == 0) problem = "The code-signing roots directory contains no self-signed CA certificates.";
        return roots;
    }
}
