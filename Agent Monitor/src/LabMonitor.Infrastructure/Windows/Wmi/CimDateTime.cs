using System.Globalization;

namespace LabMonitor.Infrastructure.Windows.Wmi;

/// <summary>
/// Parses CIM DATETIME strings (<c>yyyyMMddHHmmss.ffffff+UUU</c>, UUU = UTC offset in minutes).
/// Implemented here because System.Management's converter is unavailable off Windows.
/// </summary>
public static class CimDateTime
{
    public static DateTimeOffset? TryParse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length < 25)
        {
            return null;
        }

        var span = value.AsSpan().Trim();
        if (!DateTime.TryParseExact(
                span[..14],
                "yyyyMMddHHmmss",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var local))
        {
            return null;
        }

        var fraction = 0;
        if (span[14] == '.' && int.TryParse(span[15..21], NumberStyles.None, CultureInfo.InvariantCulture, out var micro))
        {
            fraction = micro;
        }

        var sign = span[21];
        if ((sign != '+' && sign != '-')
            || !int.TryParse(span[22..25], NumberStyles.None, CultureInfo.InvariantCulture, out var offsetMinutes)
            || offsetMinutes > 14 * 60)
        {
            return null;
        }

        var offset = TimeSpan.FromMinutes(sign == '-' ? -offsetMinutes : offsetMinutes);
        try
        {
            return new DateTimeOffset(local.AddTicks(fraction * 10L), offset).ToUniversalTime();
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}
