namespace LabMonitor.Core.Normalization;

/// <summary>
/// Turns firmware/OEM placeholder strings ("To Be Filled By O.E.M.", "Default string",
/// all-F UUIDs, ...) into null so they are reported as unavailable instead of as data.
/// </summary>
public static class HardwareValueSanitizer
{
    private static readonly HashSet<string> Placeholders = new(StringComparer.OrdinalIgnoreCase)
    {
        "to be filled by o.e.m.",
        "to be filled by oem",
        "default string",
        "system serial number",
        "system product name",
        "system manufacturer",
        "system version",
        "base board serial number",
        "chassis serial number",
        "not specified",
        "not applicable",
        "not available",
        "none",
        "n/a",
        "na",
        "oem",
        "o.e.m.",
        "invalid",
        "unknown",
        "123456789",
        "0123456789",
        "serial",
        "empty",
        "null",
    };

    public static string? Clean(string? value, int maxLength = TextNormalizer.DefaultMaxLength)
    {
        var text = TextNormalizer.Clean(value, maxLength);
        if (text is null || Placeholders.Contains(text) || IsRepeatedCharacter(text))
        {
            return null;
        }

        return text;
    }

    /// <summary>
    /// Cleans a physical disk serial. Windows appends a trailing '.' to NVMe serials
    /// (e.g. "0719_770B_..._4551."), which is not part of the serial.
    /// </summary>
    public static string? CleanDiskSerial(string? value) =>
        Clean(TextNormalizer.Clean(value)?.TrimEnd('.'));

    /// <summary>Cleans an SMBIOS UUID; all-zero and all-F UUIDs are placeholders.</summary>
    public static string? CleanUuid(string? value)
    {
        var text = TextNormalizer.Clean(value, 64);
        if (text is null || !Guid.TryParse(text, out var guid))
        {
            return null;
        }

        var normalized = guid.ToString("D").ToUpperInvariant();
        return normalized is "00000000-0000-0000-0000-000000000000" or "FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF"
            ? null
            : normalized;
    }

    private static bool IsRepeatedCharacter(string text)
    {
        // "0000000", "FFFFFFFF", "........" etc.
        if (text.Length < 3)
        {
            return text is "0" or "00" or "-" or ".";
        }

        var first = text[0];
        foreach (var c in text)
        {
            if (c != first)
            {
                return false;
            }
        }

        return true;
    }
}
