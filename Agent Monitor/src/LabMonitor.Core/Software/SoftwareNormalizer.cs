using System.Globalization;
using System.Text.RegularExpressions;
using LabMonitor.Core.Models;
using LabMonitor.Core.Normalization;

namespace LabMonitor.Core.Software;

/// <summary>One raw Uninstall registry key, exactly as read.</summary>
public sealed record RawUninstallEntry(
    string KeyName,
    InstallScope Scope,
    SoftwareArchitecture? Architecture,
    IReadOnlyDictionary<string, object?> Values);

/// <summary>
/// Converts raw Uninstall entries into the "Programs and Features" view: hides system
/// components, patches and updates, cleans malformed values and removes duplicates.
/// </summary>
public static partial class SoftwareNormalizer
{
    public const int MaxApplications = 5000;

    /// <summary>Registry values the collector must read for each key.</summary>
    public static readonly IReadOnlyCollection<string> ValueNames =
    [
        "DisplayName", "DisplayVersion", "Publisher", "InstallDate", "InstallLocation",
        "SystemComponent", "ParentKeyName", "ReleaseType", "EstimatedSize",
    ];

    private static readonly HashSet<string> HiddenReleaseTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Update", "Hotfix", "Security Update", "Update Rollup", "Service Pack",
    };

    public static IReadOnlyList<InstalledApplication> Normalize(IEnumerable<RawUninstallEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var merged = new Dictionary<string, InstalledApplication>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var app = TryConvert(entry);
            if (app is null)
            {
                continue;
            }

            var key = DeduplicationKey(app);
            merged[key] = merged.TryGetValue(key, out var existing) ? Merge(existing, app) : app;
            if (merged.Count >= MaxApplications)
            {
                break;
            }
        }

        return merged.Values
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(a => a.Version, StringComparer.OrdinalIgnoreCase)
            .ThenBy(a => a.Scope)
            .ToArray();
    }

    /// <summary>Same product, version and publisher are one application regardless of registry view/scope.</summary>
    public static string DeduplicationKey(InstalledApplication app) =>
        $"{TextNormalizer.Key(app.Name)}|{TextNormalizer.Key(app.Version)}|{TextNormalizer.Key(app.Publisher)}";

    internal static InstalledApplication? TryConvert(RawUninstallEntry entry)
    {
        var values = entry.Values;
        var name = TextNormalizer.Clean(Get(values, "DisplayName"));
        if (name is null)
        {
            return null;
        }

        if (AsInt(Get(values, "SystemComponent")) == 1
            || TextNormalizer.Clean(Get(values, "ParentKeyName")) is not null
            || (TextNormalizer.Clean(Get(values, "ReleaseType")) is { } releaseType && HiddenReleaseTypes.Contains(releaseType))
            || HotfixName().IsMatch(name))
        {
            return null;
        }

        var sizeKb = AsInt(Get(values, "EstimatedSize"));
        return new InstalledApplication
        {
            Name = name,
            Version = TextNormalizer.Clean(Get(values, "DisplayVersion"), 128),
            Publisher = TextNormalizer.Clean(Get(values, "Publisher")),
            InstallDate = ParseInstallDate(Get(values, "InstallDate")),
            InstallLocation = CleanPath(Get(values, "InstallLocation")),
            UninstallKey = TextNormalizer.Clean(entry.KeyName, 260) ?? "(unnamed)",
            Scope = entry.Scope,
            Architecture = entry.Architecture,
            EstimatedSizeBytes = sizeKb is > 0 ? (ulong)sizeKb.Value * 1024 : null,
        };
    }

    /// <summary>
    /// Keeps the higher-priority entry (machine before user, 64-bit before 32-bit) and fills
    /// its missing fields from the other.
    /// </summary>
    internal static InstalledApplication Merge(InstalledApplication a, InstalledApplication b)
    {
        var (primary, secondary) = Priority(a) <= Priority(b) ? (a, b) : (b, a);
        return primary with
        {
            Publisher = primary.Publisher ?? secondary.Publisher,
            InstallDate = primary.InstallDate ?? secondary.InstallDate,
            InstallLocation = primary.InstallLocation ?? secondary.InstallLocation,
            EstimatedSizeBytes = primary.EstimatedSizeBytes ?? secondary.EstimatedSizeBytes,
        };
    }

    public static DateOnly? ParseInstallDate(object? value)
    {
        var text = TextNormalizer.Clean(value, 32);
        if (text is null)
        {
            return null;
        }

        string[] formats = ["yyyyMMdd", "yyyy-MM-dd", "yyyy/MM/dd", "yyyy.MM.dd"];
        if (!DateOnly.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return null; // Ambiguous locale formats (e.g. 03/04/2024) are not guessed.
        }

        return date.Year is >= 1990 and <= 2100 ? date : null;
    }

    private static int Priority(InstalledApplication app) =>
        (app.Scope == InstallScope.Machine ? 0 : 10) + (app.Architecture == SoftwareArchitecture.X86 ? 1 : 0);

    private static string? CleanPath(object? value)
    {
        var text = TextNormalizer.Clean(value, 1024)?.Trim('"', ' ');
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private static object? Get(IReadOnlyDictionary<string, object?> values, string name) =>
        values.TryGetValue(name, out var value) ? value : null;

    private static int? AsInt(object? value) => value switch
    {
        int i => i,
        long l when l is >= int.MinValue and <= int.MaxValue => (int)l,
        string s when int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
        _ => null,
    };

    [GeneratedRegex(@"\(KB\d{6,8}\)\s*$|^(Security )?Update for .+ KB\d{6,8}|^Hotfix for ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HotfixName();
}
