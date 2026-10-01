using System.Globalization;
using System.Text;

namespace LabMonitor.Core.Normalization;

/// <summary>
/// Defensive cleaning of strings that come from the registry, WMI or the network:
/// removes control characters, collapses whitespace, trims and bounds length.
/// </summary>
public static class TextNormalizer
{
    public const int DefaultMaxLength = 256;

    public static string? Clean(object? value, int maxLength = DefaultMaxLength)
    {
        var raw = value switch
        {
            null => null,
            string s => s,
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString(),
        };

        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var builder = new StringBuilder(Math.Min(raw.Length, maxLength));
        var pendingSpace = false;
        foreach (var c in raw)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(c);
            if (builder.Length >= maxLength)
            {
                break;
            }
        }

        return builder.Length == 0 ? null : builder.ToString();
    }

    /// <summary>Case- and whitespace-insensitive comparison key.</summary>
    public static string Key(string? value) => Clean(value, 512)?.ToUpperInvariant() ?? string.Empty;

    /// <summary>Makes a value safe to place in a single log line (no CR/LF injection, bounded).</summary>
    public static string ForLog(string? value, int maxLength = 200) => Clean(value, maxLength) ?? string.Empty;
}
