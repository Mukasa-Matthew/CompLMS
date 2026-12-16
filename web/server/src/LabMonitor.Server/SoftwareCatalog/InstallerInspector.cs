using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace LabMonitor.Server.SoftwareCatalog;

/// <summary>A value read from the file, and where it was read from. Never proof of behaviour.</summary>
public sealed record ExtractedValue(string Value, string Source);

/// <summary>A recommendation derived from extracted facts. Must be reviewed and tested before use.</summary>
public sealed record InstallerSuggestion(string Kind, string Value, string Basis);

public static class MetadataStatuses
{
    public const string Pending = "Pending";
    public const string Extracted = "ExtractedUnverified";
    public const string NotFound = "NotFound";
    public const string SandboxUnavailable = "SandboxUnavailable";
    public const string Failed = "Failed";
}

public sealed class InstallerReport
{
    public string MetadataStatus { get; set; } = MetadataStatuses.NotFound;
    public Dictionary<string, ExtractedValue> Fields { get; } = new(StringComparer.Ordinal);
    public string? Architecture { get; set; }
    public string? ArchitectureSource { get; set; }
    public string? Technology { get; set; }
    public string? TechnologyEvidence { get; set; }
    public ExtractedIcon? Icon { get; set; }
    public string? IconSource { get; set; }
    public List<InstallerSuggestion> Suggestions { get; } = [];

    internal void Set(string key, string? value, string source)
    {
        if (value is not null && InstallerInspector.IsSafeValue(value.Trim())) Fields.TryAdd(key, new(value.Trim(), source));
    }
}

/// <summary>
/// Reads metadata from a quarantined installer without executing it. Container parsing happens
/// in <see cref="InstallerSandbox"/>; only bounded, validated results leave the sandbox.
/// Suggested switches are emitted only for installer technologies with documented switches.
/// </summary>
public static partial class InstallerInspector
{
    private const string PeSource = "PE version resource (sandboxed 7-Zip)";
    private const string MsiPropertySource = "MSI Property table (sandboxed 7-Zip)";
    private const string MsiSummarySource = "MSI Summary Information (sandboxed 7-Zip)";
    private const string MsixSource = "MSIX AppxManifest.xml (sandboxed 7-Zip)";
    private static readonly byte[] InnoOffsetTable = [(byte)'r', (byte)'D', (byte)'l', (byte)'P', (byte)'t', (byte)'S', 0xCD, 0xE6, 0xD7, 0x7B, 0x0B, 0x2A];
    private static readonly byte[] NsisMarker = [0xEF, 0xBE, 0xAD, 0xDE, .. "NullsoftInst"u8];
    private static readonly byte[] InnoDataMarker = "Inno Setup Setup Data ("u8.ToArray();

    public static bool IsSafeValue(string value) => value.Length is > 0 and <= 256 && !value.Any(char.IsControl);

    public static async Task<InstallerReport> InspectAsync(string path, string extension, CancellationToken ct)
    {
        var report = new InstallerReport();
        if (!await InstallerSandbox.IsAvailableAsync(ct))
        {
            report.MetadataStatus = MetadataStatuses.SandboxUnavailable;
            return report;
        }
        try
        {
            switch (extension)
            {
                case ".exe": await InspectExeAsync(path, report, ct); break;
                case ".msi": await InspectMsiAsync(path, report, ct); break;
                case ".msix": await InspectMsixAsync(path, report, ct); break;
            }
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or XmlException or InvalidOperationException)
        {
            report.MetadataStatus = MetadataStatuses.Failed;
            report.Fields.Clear();
            report.Suggestions.Clear();
            report.Icon = null;
            return report;
        }
        if (report.MetadataStatus != MetadataStatuses.Failed && report.MetadataStatus != MetadataStatuses.SandboxUnavailable)
            report.MetadataStatus = report.Fields.Count > 0 ? MetadataStatuses.Extracted : MetadataStatuses.NotFound;
        AddSuggestions(report);
        return report;
    }

    // ---------- PE / EXE ----------

    private static async Task InspectExeAsync(string path, InstallerReport report, CancellationToken ct)
    {
        var listing = await InstallerSandbox.RunSevenZipAsync(path, InstallerSandbox.SevenZipCommand("l", "PE"), 1024 * 1024, ct);
        if (listing.Status == SandboxRunStatus.Unavailable) { report.MetadataStatus = MetadataStatuses.SandboxUnavailable; return; }
        var text = listing.Succeeded ? Encoding.UTF8.GetString(listing.Output) : "";
        var raw = PeMetadataInspector.ParseVersionResources(text);
        report.Set("ProductName", raw.GetValueOrDefault("ProductName"), PeSource);
        report.Set("ProductVersion", raw.GetValueOrDefault("ProductVersion") ?? raw.GetValueOrDefault("ProductVersionFixed"), PeSource);
        report.Set("FileVersion", raw.GetValueOrDefault("FileVersion") ?? raw.GetValueOrDefault("FileVersionFixed"), PeSource);
        report.Set("ProductVersionFixed", raw.GetValueOrDefault("ProductVersionFixed"), "PE VS_FIXEDFILEINFO (sandboxed 7-Zip)");
        report.Set("Publisher", raw.GetValueOrDefault("CompanyName"), PeSource);
        report.Set("Description", raw.GetValueOrDefault("FileDescription"), PeSource);
        report.Set("OriginalFileName", raw.GetValueOrDefault("OriginalFileName"), PeSource);
        report.Set("Copyright", raw.GetValueOrDefault("LegalCopyright"), PeSource);

        var paths = ParsePaths(text);
        await ReadPeIconAsync(path, paths, report, ct);

        // Technology markers, strongest evidence first.
        var inno = paths.FirstOrDefault(p => InnoTablePath().IsMatch(p));
        if (inno is not null)
        {
            var table = await InstallerSandbox.RunSevenZipAsync(path, InstallerSandbox.SevenZipCommand("e", "PE", inno), 4096, ct);
            if (table.Succeeded && table.Output.AsSpan().StartsWith(InnoOffsetTable))
            {
                var version = await FindInnoVersionAsync(path, ct);
                report.Technology = "Inno Setup";
                report.TechnologyEvidence = "Inno Setup loader offset table in RCDATA resource 11111" + (version is null ? "" : $"; setup data marker {version}");
                return;
            }
        }
        if (paths.Contains(".wixburn"))
        {
            report.Technology = "WiX Burn bundle";
            report.TechnologyEvidence = "PE section .wixburn";
            return;
        }
        if (await ContainsAsync(path, NsisMarker, ct))
        {
            report.Technology = "NSIS";
            report.TechnologyEvidence = "Nullsoft installer header signature";
        }
    }

    private static async Task ReadPeIconAsync(string path, IReadOnlyList<string> paths, InstallerReport report, CancellationToken ct)
    {
        var group = paths.FirstOrDefault(p => GroupIconPath().IsMatch(p));
        if (group is null) return;
        var groupData = await InstallerSandbox.RunSevenZipAsync(path, InstallerSandbox.SevenZipCommand("e", "PE", group), 16 * 1024, ct);
        if (!groupData.Succeeded) return;
        var best = IconReader.ChooseBest(IconReader.ParseGroup(groupData.Output));
        if (best is null) return;
        var language = GroupIconPath().Match(group).Groups["lang"].Value;
        var candidates = paths.Where(p => IconPath().Match(p) is { Success: true } m && m.Groups["id"].Value == best.Id.ToString())
            .OrderByDescending(p => IconPath().Match(p).Groups["lang"].Value == language).ToList();
        if (candidates.Count == 0) return;
        var icon = await InstallerSandbox.RunSevenZipAsync(path, InstallerSandbox.SevenZipCommand("e", "PE", candidates[0]), IconReader.MaxIconBytes, ct);
        if (icon.Succeeded && IconReader.Normalize(icon.Output) is { } normalized)
        {
            report.Icon = normalized;
            report.IconSource = $"PE icon resource {best.Id} ({normalized.Width}x{normalized.Height})";
        }
    }

    internal static List<string> ParsePaths(string listing) =>
        listing.Split('\n').Where(l => l.StartsWith("Path = ", StringComparison.Ordinal)).Select(l => l[7..].Trim())
            .Where(p => p.Length is > 0 and <= 200 && !p.Any(char.IsControl)).Take(10_000).ToList();

    private static async Task<string?> FindInnoVersionAsync(string path, CancellationToken ct)
    {
        string? version = null;
        await ScanAsync(path, InnoDataMarker, 24, tail =>
        {
            var end = Array.IndexOf(tail, (byte)')');
            var candidate = end > 0 ? Encoding.ASCII.GetString(tail, 0, end) : null;
            if (candidate is not null && InnoVersion().IsMatch(candidate)) version = candidate;
            return false;
        }, ct);
        return version;
    }

    private static async Task<bool> ContainsAsync(string path, byte[] marker, CancellationToken ct)
    {
        var found = false;
        await ScanAsync(path, marker, 0, _ => found = true, ct);
        return found;
    }

    /// <summary>Streams the file once; <paramref name="onMatch"/> returns true to stop.</summary>
    private static async Task ScanAsync(string path, byte[] marker, int tailLength, Func<byte[], bool> onMatch, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var keep = marker.Length + tailLength;
        var buffer = new byte[(1 << 20) + keep];
        var filled = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(filled, buffer.Length - filled), ct)) > 0)
        {
            filled += read;
            var start = 0;
            while (FindFrom(buffer, filled, marker, start) is var at && at >= 0)
            {
                if (at + keep > filled) break; // The tail is incomplete: keep it for the next read.
                if (onMatch(buffer.AsSpan(at + marker.Length, tailLength).ToArray())) return;
                start = at + 1;
            }
            // Keep enough bytes to recognise a marker split across reads, never revisiting a match.
            var keepFrom = Math.Max(start, Math.Max(0, filled - (keep - 1)));
            Array.Copy(buffer, keepFrom, buffer, 0, filled - keepFrom);
            filled -= keepFrom;
        }
        for (var at = FindFrom(buffer, filled, marker, 0); at >= 0; at = FindFrom(buffer, filled, marker, at + 1))
        {
            var tail = new byte[tailLength];
            buffer.AsSpan(at + marker.Length, Math.Min(tailLength, filled - at - marker.Length)).CopyTo(tail);
            if (onMatch(tail)) return;
        }

        static int FindFrom(byte[] buffer, int filled, byte[] marker, int start)
        {
            if (start >= filled) return -1;
            var index = buffer.AsSpan(start, filled - start).IndexOf(marker);
            return index < 0 ? -1 : start + index;
        }
    }

    // ---------- MSI ----------

    private static async Task InspectMsiAsync(string path, InstallerReport report, CancellationToken ct)
    {
        async Task<byte[]?> Stream(string name, int max)
        {
            var result = await InstallerSandbox.RunSevenZipAsync(path, InstallerSandbox.SevenZipCommand("e", "Compound", name), max, ct);
            if (result.Status == SandboxRunStatus.Unavailable) report.MetadataStatus = MetadataStatuses.SandboxUnavailable;
            return result.Succeeded ? result.Output : null;
        }

        var summaryBytes = await Stream("[5]SummaryInformation", 64 * 1024);
        if (report.MetadataStatus == MetadataStatuses.SandboxUnavailable) return;
        var summary = summaryBytes is null ? [] : MsiReader.ReadSummary(summaryBytes);
        var pool = await Stream("!_StringPool", 4 * 1024 * 1024);
        var data = await Stream("!_StringData", 16 * 1024 * 1024);
        var table = await Stream("!Property", 1024 * 1024);
        var properties = new Dictionary<string, string>();
        if (pool is not null && data is not null && table is not null && MsiReader.ReadStrings(pool, data) is { } strings)
            properties = MsiReader.ReadProperties(table, strings.Strings, strings.ReferenceBytes);

        report.Set("ProductName", properties.GetValueOrDefault("ProductName"), MsiPropertySource);
        report.Set("ProductVersion", properties.GetValueOrDefault("ProductVersion"), MsiPropertySource);
        report.Set("Publisher", properties.GetValueOrDefault("Manufacturer"), MsiPropertySource);
        report.Set("ProductCode", properties.GetValueOrDefault("ProductCode"), MsiPropertySource);
        report.Set("UpgradeCode", properties.GetValueOrDefault("UpgradeCode"), MsiPropertySource);
        report.Set("ProductName", summary.GetValueOrDefault(3), MsiSummarySource);
        report.Set("Publisher", summary.GetValueOrDefault(4), MsiSummarySource);
        report.Set("PackageCode", summary.GetValueOrDefault(9), MsiSummarySource);
        report.Set("Description", summary.GetValueOrDefault(6), MsiSummarySource);
        if (MsiReader.ArchitectureFromTemplate(summary.GetValueOrDefault(7)) is { } architecture)
        {
            report.Architecture = architecture;
            report.ArchitectureSource = "MSI Template platform";
        }
        if (properties.Count > 0 || summary.Count > 0)
        {
            report.Technology = "Windows Installer (MSI)";
            report.TechnologyEvidence = properties.Count > 0 ? "Windows Installer database with Property table" : "Windows Installer Summary Information";
        }
    }

    // ---------- MSIX ----------

    private static async Task InspectMsixAsync(string path, InstallerReport report, CancellationToken ct)
    {
        var manifest = await InstallerSandbox.RunSevenZipAsync(path, InstallerSandbox.SevenZipCommand("e", "zip", "AppxManifest.xml"), 1024 * 1024, ct);
        if (manifest.Status == SandboxRunStatus.Unavailable) { report.MetadataStatus = MetadataStatuses.SandboxUnavailable; return; }
        if (!manifest.Succeeded || manifest.Output.Length == 0) return;
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 2_000_000 };
        using var reader = XmlReader.Create(new MemoryStream(manifest.Output), settings);
        var document = XDocument.Load(reader);
        var identity = document.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "Identity");
        var properties = document.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "Properties");
        string? Property(string name) => properties?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value;
        string? Resource(string? value) => value is null || value.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase) ? null : value;

        report.Set("ProductName", Resource(Property("DisplayName")), MsixSource);
        report.Set("Publisher", Resource(Property("PublisherDisplayName")), MsixSource);
        report.Set("ProductVersion", identity?.Attribute("Version")?.Value, MsixSource);
        report.Set("PackageName", identity?.Attribute("Name")?.Value, MsixSource);
        report.Set("PackagePublisher", identity?.Attribute("Publisher")?.Value, MsixSource);
        report.Set("Description", Resource(Property("Description")), MsixSource);
        var architecture = identity?.Attribute("ProcessorArchitecture")?.Value?.ToLowerInvariant() switch
        {
            "x64" => "x64", "x86" => "x86", "arm64" => "ARM64", "neutral" => "Neutral", _ => null,
        };
        if (architecture is not null) { report.Architecture = architecture; report.ArchitectureSource = "MSIX Identity ProcessorArchitecture"; }
        if (identity is not null) { report.Technology = "MSIX package"; report.TechnologyEvidence = "AppxManifest.xml Identity element"; }

        var logo = Property("Logo")?.Replace('\\', '/');
        if (logo is null || !MsixAssetPath().IsMatch(logo)) return;
        var listing = await InstallerSandbox.RunSevenZipAsync(path, InstallerSandbox.SevenZipCommand("l", "zip"), 1024 * 1024, ct);
        if (!listing.Succeeded) return;
        var stem = logo[..^4];
        var asset = ParsePaths(Encoding.UTF8.GetString(listing.Output))
            .Where(p => MsixAssetPath().IsMatch(p) && (p.Equals(logo, StringComparison.OrdinalIgnoreCase) || p.StartsWith(stem + ".scale-", StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(p => p.Equals(logo, StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
        if (asset is null) return;
        var image = await InstallerSandbox.RunSevenZipAsync(path, InstallerSandbox.SevenZipCommand("e", "zip", asset), IconReader.MaxIconBytes, ct);
        if (image.Succeeded && IconReader.Normalize(image.Output) is { ContentType: "image/png" } png)
        {
            report.Icon = png;
            report.IconSource = $"MSIX logo {asset} ({png.Width}x{png.Height})";
        }
    }

    // ---------- Suggestions ----------

    private static void AddSuggestions(InstallerReport report)
    {
        var name = report.Fields.GetValueOrDefault("ProductName")?.Value;
        var version = report.Fields.GetValueOrDefault("ProductVersion")?.Value;
        const string review = "Confirm on an isolated Windows test computer before approval.";
        switch (report.Technology)
        {
            case "Inno Setup":
                report.Suggestions.Add(new("SilentInstall", "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-", "Documented Inno Setup command-line parameters. The package author can still add prompts. " + review));
                report.Suggestions.Add(new("SilentUninstall", "<UninstallString> /VERYSILENT /SUPPRESSMSGBOXES /NORESTART", "Documented Inno Setup uninstaller parameters; the uninstaller path is read from the installed registry entry. " + review));
                break;
            case "NSIS":
                report.Suggestions.Add(new("SilentInstall", "/S", "Documented NSIS silent switch (case-sensitive). The package author can disable silent mode. " + review));
                report.Suggestions.Add(new("SilentUninstall", "<UninstallString> /S", "Documented NSIS uninstaller silent switch. " + review));
                break;
            case "WiX Burn bundle":
                report.Suggestions.Add(new("SilentInstall", "/quiet /norestart", "Documented WiX Burn bundle switches. " + review));
                report.Suggestions.Add(new("SilentUninstall", "/uninstall /quiet /norestart", "Documented WiX Burn bundle switches. " + review));
                break;
            case "Windows Installer (MSI)":
                report.Suggestions.Add(new("SilentInstall", "msiexec /i \"<package>\" /qn /norestart", "Documented Windows Installer command line. " + review));
                if (report.Fields.GetValueOrDefault("ProductCode")?.Value is { } code)
                {
                    report.Suggestions.Add(new("SilentUninstall", $"msiexec /x {code} /qn /norestart", "Windows Installer uninstall by the extracted ProductCode. " + review));
                    report.Suggestions.Add(new("Detection", $"Uninstall registry key {code} exists" + (version is null ? "" : $" with DisplayVersion {version}"), "Windows Installer registers products under their ProductCode. " + review));
                }
                break;
            case "MSIX package":
                report.Suggestions.Add(new("SilentInstall", "Add-AppxProvisionedPackage -Online -PackagePath \"<package>\" -SkipLicense", "Provisions the package for all users with the DISM PowerShell module. Dependencies may also be required. " + review));
                if (report.Fields.GetValueOrDefault("PackageName")?.Value is { } package)
                    report.Suggestions.Add(new("Detection", $"Get-AppxPackage -AllUsers -Name {package}" + (version is null ? "" : $" reports version {version} or later"), "MSIX packages are registered by identity name. " + review));
                break;
        }
        if (report.Technology is not "Windows Installer (MSI)" and not "MSIX package" && name is not null)
            report.Suggestions.Add(new("Detection", $"Installed software inventory lists \"{name}\"" + (version is null ? "" : $" version {version}"),
                "Derived from embedded metadata; the name and version Windows registers are unconfirmed until a test installation. " + review));
    }

    [GeneratedRegex(@"^\.rsrc/(?:[A-Za-z0-9_]{1,16}/)?RCDATA/11111$")] private static partial Regex InnoTablePath();
    [GeneratedRegex(@"^\.rsrc/(?:(?<lang>[A-Za-z0-9_]{1,16})/)?GROUP_ICON/[A-Za-z0-9_.\-]{1,64}$")] private static partial Regex GroupIconPath();
    [GeneratedRegex(@"^\.rsrc/(?:(?<lang>[A-Za-z0-9_]{1,16})/)?ICON/(?<id>\d{1,5})(?:\.ico)?$")] private static partial Regex IconPath();
    [GeneratedRegex(@"^[A-Za-z0-9_\-./]{1,150}\.png$")] private static partial Regex MsixAssetPath();
    [GeneratedRegex(@"^\d{1,2}\.\d{1,2}\.\d{1,2}(?:\.\d{1,3})?(?: ?\(u\))?$")] private static partial Regex InnoVersion();
}
