using LabMonitor.Core.Models;
using LabMonitor.Core.Normalization;

namespace LabMonitor.Core.Inventory;

/// <summary>
/// Compares two profiles and describes the differences in plain language, e.g.
/// "Visual Studio Code installed" or "RAM changed from 16 GB to 8 GB". Sections that are
/// unknown on either side are not compared. String comparisons ignore case.
/// </summary>
public static class InventoryDiffer
{
    /// <summary>Upper bound per report (a reimaged PC can produce thousands of software changes).</summary>
    public const int MaxChanges = 1000;

    private static readonly StringComparer Text = StringComparer.OrdinalIgnoreCase;

    public static IReadOnlyList<InventoryChange> Compare(HardwareProfile? previous, HardwareProfile current)
    {
        ArgumentNullException.ThrowIfNull(current);
        var changes = new List<InventoryChange>();
        if (previous is null)
        {
            return changes;
        }

        if (previous.Computer is { } pc && current.Computer is { } cc)
        {
            Field(changes, ChangeCategory.Computer, "Hostname", pc.Hostname, cc.Hostname);
            Field(changes, ChangeCategory.Computer, "Domain or workgroup", pc.DomainOrWorkgroup, cc.DomainOrWorkgroup);
            Field(changes, ChangeCategory.Computer, "System model", Join(pc.Manufacturer, pc.Model), Join(cc.Manufacturer, cc.Model));
            Field(changes, ChangeCategory.Computer, "System serial number", pc.SerialNumber, cc.SerialNumber);
            Field(changes, ChangeCategory.Computer, "System UUID", pc.SystemUuid, cc.SystemUuid);
            Field(changes, ChangeCategory.Computer, "BIOS version", pc.BiosVersion, cc.BiosVersion);
        }

        if (previous.OperatingSystem is { } pos && current.OperatingSystem is { } cos)
        {
            Field(changes, ChangeCategory.OperatingSystem, "Operating system", pos.Name, cos.Name);
            Field(changes, ChangeCategory.OperatingSystem, "Windows edition", pos.Edition, cos.Edition);
            Field(changes, ChangeCategory.OperatingSystem, "Windows version", OsVersion(pos), OsVersion(cos));
            if (pos.InstallDateUtc is { } before && cos.InstallDateUtc is { } after && before != after)
            {
                Add(changes, ChangeCategory.OperatingSystem, ChangeType.Changed, "Windows installation date", Date(before), Date(after),
                    $"Windows was reinstalled or upgraded (installation date changed from {Date(before)} to {Date(after)})");
            }
        }

        if (previous.Processor is { } pcpu && current.Processor is { } ccpu)
        {
            Field(changes, ChangeCategory.Processor, "Processor", pcpu.Name, ccpu.Name);
            Field(changes, ChangeCategory.Processor, "Logical processor count", Num(pcpu.LogicalProcessors), Num(ccpu.LogicalProcessors));
        }

        if (previous.Memory is { } pm && current.Memory is { } cm)
        {
            if (pm.InstalledBytes != cm.InstalledBytes)
            {
                var (from, to) = (ByteSize.Format(pm.InstalledBytes), ByteSize.Format(cm.InstalledBytes));
                Add(changes, ChangeCategory.Memory, ChangeType.Changed, "Installed memory", from, to, $"RAM changed from {from} to {to}");
            }

            Keyed(
                changes,
                ChangeCategory.Memory,
                pm.Modules,
                cm.Modules,
                m => m.Slot ?? $"{m.PartNumber}|{m.SerialNumber}|{m.CapacityBytes}",
                Describe,
                "Memory module",
                (p, c) => p.CapacityBytes == c.CapacityBytes && Text.Equals(p.SerialNumber, c.SerialNumber) && Text.Equals(p.PartNumber, c.PartNumber),
                (p, c) => $"Memory module in {c.Slot ?? "unknown slot"} replaced: {Describe(p)} -> {Describe(c)}");
        }

        if (previous.Disks is { } pd && current.Disks is { } cd)
        {
            Keyed(
                changes,
                ChangeCategory.Storage,
                pd,
                cd,
                d => d.SerialNumber ?? $"{d.Model}|{d.SizeBytes}",
                Describe,
                "Disk",
                (p, c) => Text.Equals(p.HealthStatus, c.HealthStatus) || p.HealthStatus is null || c.HealthStatus is null,
                (p, c) => $"Disk {c.Model ?? c.SerialNumber ?? "(unknown)"} health changed from {p.HealthStatus} to {c.HealthStatus}",
                (p, c) => (p.HealthStatus, c.HealthStatus));
        }

        if (previous.Volumes is { } pv && current.Volumes is { } cv)
        {
            Keyed(
                changes,
                ChangeCategory.Storage,
                pv,
                cv,
                v => v.Name,
                v => $"{v.Name} ({v.FileSystem ?? "unknown file system"}, {ByteSize.Format(v.TotalBytes)})",
                "Volume",
                (p, c) => p.TotalBytes == c.TotalBytes && Text.Equals(p.FileSystem, c.FileSystem),
                (p, c) => p.TotalBytes != c.TotalBytes
                    ? $"Volume {c.Name} size changed from {ByteSize.Format(p.TotalBytes)} to {ByteSize.Format(c.TotalBytes)}"
                    : $"Volume {c.Name} file system changed from {p.FileSystem} to {c.FileSystem}",
                (p, c) => (ByteSize.Format(p.TotalBytes) + " " + p.FileSystem, ByteSize.Format(c.TotalBytes) + " " + c.FileSystem));
        }

        if (previous.NetworkAdapters is { } pa && current.NetworkAdapters is { } ca)
        {
            Keyed(
                changes,
                ChangeCategory.Network,
                pa,
                ca,
                a => a.MacAddress ?? a.Name,
                a => a.MacAddress is null ? a.Description ?? a.Name : $"{a.Description ?? a.Name} ({a.MacAddress})",
                "Network adapter",
                (_, _) => true,
                (_, _) => "");
        }

        return Cap(changes);
    }

    public static IReadOnlyList<InventoryChange> Compare(SoftwareProfile? previous, SoftwareProfile current)
    {
        ArgumentNullException.ThrowIfNull(current);
        var changes = new List<InventoryChange>();
        if (previous is null)
        {
            return changes;
        }

        // Match by name + architecture so an update reads as one "version changed" entry.
        // Side-by-side versions of the same product are compared as sets of versions.
        var before = previous.Applications.ToLookup(SoftwareKey);
        var after = current.Applications.ToLookup(SoftwareKey);
        var keys = before.Select(g => g.Key).Union(after.Select(g => g.Key)).Order(StringComparer.Ordinal);

        foreach (var key in keys)
        {
            var p = before[key].ToList();
            var c = after[key].ToList();
            if (p.Count == 1 && c.Count == 1)
            {
                if (!Text.Equals(p[0].Version, c[0].Version))
                {
                    Add(changes, ChangeCategory.Software, ChangeType.Changed, c[0].Name, p[0].Version, c[0].Version,
                        $"{c[0].Name} version changed from {p[0].Version ?? "unknown"} to {c[0].Version ?? "unknown"}");
                }

                continue;
            }

            foreach (var removed in p.Where(x => !c.Any(y => Text.Equals(x.Version, y.Version))))
            {
                Add(changes, ChangeCategory.Software, ChangeType.Removed, removed.Name, removed.Version, null, $"{removed.Name} removed");
            }

            foreach (var added in c.Where(y => !p.Any(x => Text.Equals(x.Version, y.Version))))
            {
                Add(changes, ChangeCategory.Software, ChangeType.Added, added.Name, null, added.Version, $"{added.Name} installed");
            }
        }

        return Cap(changes);
    }

    private static string SoftwareKey(SoftwareProfileEntry entry) => TextNormalizer.Key(entry.Name) + "|" + entry.Architecture;

    private static void Keyed<T>(
        List<InventoryChange> changes,
        ChangeCategory category,
        IReadOnlyList<T> previous,
        IReadOnlyList<T> current,
        Func<T, string> key,
        Func<T, string> describe,
        string noun,
        Func<T, T, bool> same,
        Func<T, T, string> changedSummary,
        Func<T, T, (string? From, string? To)>? changedValues = null)
    {
        var before = UniqueKeys(previous, key);
        var after = UniqueKeys(current, key);

        foreach (var item in before.Where(kv => !after.ContainsKey(kv.Key)).Select(kv => kv.Value))
        {
            Add(changes, category, ChangeType.Removed, describe(item), describe(item), null, $"{noun} removed: {describe(item)}");
        }

        foreach (var (k, item) in after)
        {
            if (!before.TryGetValue(k, out var old))
            {
                Add(changes, category, ChangeType.Added, describe(item), null, describe(item), $"{noun} added: {describe(item)}");
            }
            else if (!same(old, item))
            {
                var (from, to) = changedValues?.Invoke(old, item) ?? (describe(old), describe(item));
                Add(changes, category, ChangeType.Changed, describe(item), from, to, changedSummary(old, item));
            }
        }
    }

    /// <summary>Keys items case-insensitively; duplicates (e.g. two identical disks without serials) get "#2", "#3".</summary>
    private static Dictionary<string, T> UniqueKeys<T>(IEnumerable<T> items, Func<T, string> key)
    {
        var result = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            var baseKey = key(item);
            var candidate = baseKey;
            for (var n = 2; result.ContainsKey(candidate); n++)
            {
                candidate = $"{baseKey}#{n}";
            }

            result[candidate] = item;
        }

        return result;
    }

    private static void Field(List<InventoryChange> changes, ChangeCategory category, string subject, string? previous, string? current)
    {
        if (Text.Equals(previous, current) || previous is null || current is null)
        {
            // A value that became unavailable is a collection gap, not a hardware change.
            return;
        }

        Add(changes, category, ChangeType.Changed, subject, previous, current, $"{subject} changed from {previous} to {current}");
    }

    private static void Add(List<InventoryChange> changes, ChangeCategory category, ChangeType type, string subject, string? previous, string? current, string summary) =>
        changes.Add(new InventoryChange
        {
            Category = category,
            ChangeType = type,
            Subject = subject,
            PreviousValue = previous,
            CurrentValue = current,
            Summary = summary,
        });

    private static List<InventoryChange> Cap(List<InventoryChange> changes) =>
        changes.Count <= MaxChanges ? changes : changes[..MaxChanges];

    private static string Describe(MemoryModuleProfile m) =>
        string.Join(' ', new[] { ByteSize.Format(m.CapacityBytes), m.Manufacturer, m.PartNumber }.Where(s => !string.IsNullOrEmpty(s)))
        + (m.Slot is null ? "" : $" in {m.Slot}");

    private static string Describe(DiskProfile d) =>
        $"{d.Model ?? "Unknown disk"} {ByteSize.Format(d.SizeBytes)}" + (d.MediaType is null ? "" : $" ({d.MediaType})");

    private static string? OsVersion(OperatingSystemProfile os)
    {
        if (os.BuildNumber is null)
        {
            return os.DisplayVersion;
        }

        var build = os.UpdateBuildRevision is { } ubr ? $"{os.BuildNumber}.{ubr}" : os.BuildNumber;
        return os.DisplayVersion is null ? $"build {build}" : $"{os.DisplayVersion} (build {build})";
    }

    private static string? Join(string? a, string? b) =>
        a is null && b is null ? null : string.Join(' ', new[] { a, b }.Where(s => !string.IsNullOrEmpty(s)));

    private static string Num(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string Date(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
}
