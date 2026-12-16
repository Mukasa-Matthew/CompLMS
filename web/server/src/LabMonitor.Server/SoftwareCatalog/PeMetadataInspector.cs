namespace LabMonitor.Server.SoftwareCatalog;

/// <summary>Parses the version resource section of 7-Zip's <c>l -slt -tPE</c> output.</summary>
public static class PeMetadataInspector
{
    private static readonly HashSet<string> Fields = new(StringComparer.OrdinalIgnoreCase)
    {
        "ProductName", "ProductVersion", "FileVersion", "CompanyName", "FileDescription",
        "OriginalFileName", "InternalName", "LegalCopyright", "Comments"
    };

    /// <summary>
    /// Returns raw fields. 7-Zip prints the numeric VS_FIXEDFILEINFO versions before the string
    /// table; the first ProductVersion/FileVersion is kept as "...Fixed". A string-table field
    /// with conflicting values in several languages is dropped rather than silently chosen.
    /// </summary>
    public static Dictionary<string, string> ParseVersionResources(string output)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var conflicts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var versionCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var inComment = false;
        foreach (var line in output.Split('\n'))
        {
            if (line.Trim() == "Comment =") { inComment = true; continue; }
            if (!inComment) continue;
            if (line.StartsWith("Data Directories:", StringComparison.Ordinal) || line.StartsWith("----------", StringComparison.Ordinal)) break;
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var name = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            if (!Fields.Contains(name) || !InstallerInspector.IsSafeValue(value)) continue;
            if (name.Equals("ProductVersion", StringComparison.OrdinalIgnoreCase) || name.Equals("FileVersion", StringComparison.OrdinalIgnoreCase))
            {
                versionCount.TryGetValue(name, out var seen);
                versionCount[name] = seen + 1;
                if (seen == 0) { fields[name + "Fixed"] = value; continue; }
            }
            if (fields.TryGetValue(name, out var old) && old != value) conflicts.Add(name);
            else fields[name] = value;
        }
        foreach (var name in conflicts) fields.Remove(name);
        return fields;
    }
}
