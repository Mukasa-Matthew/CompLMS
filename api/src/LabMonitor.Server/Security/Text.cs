using System.Text;

namespace LabMonitor.Server.Security;

/// <summary>Sanitizes untrusted strings from agents and the dashboard before storing them.</summary>
public static class Text
{
    /// <returns>Trimmed text without control characters, at most <paramref name="maxLength"/> long; null when empty.</returns>
    public static string? Clean(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var builder = new StringBuilder(Math.Min(value.Length, maxLength));
        foreach (var c in value)
        {
            builder.Append(char.IsControl(c) ? ' ' : c);
        }

        var cleaned = builder.ToString().Trim();
        if (cleaned.Length > maxLength)
        {
            cleaned = cleaned[..maxLength].TrimEnd();
        }

        return cleaned.Length == 0 ? null : cleaned;
    }

    public static double? Percent(double? value) =>
        value is { } v && double.IsFinite(v) ? Math.Round(Math.Clamp(v, 0, 100), 1) : null;

    public static long? ToInt64(ulong? value) => value is { } v ? (long)Math.Min(v, long.MaxValue) : null;
}
