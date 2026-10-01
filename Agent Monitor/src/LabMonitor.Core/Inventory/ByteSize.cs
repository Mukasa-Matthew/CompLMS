using System.Globalization;

namespace LabMonitor.Core.Inventory;

/// <summary>Formats sizes the way Windows displays them (1 GB = 1024³ bytes).</summary>
public static class ByteSize
{
    private const double KiB = 1024;
    private const double MiB = KiB * 1024;
    private const double GiB = MiB * 1024;
    private const double TiB = GiB * 1024;

    public static string Format(ulong? bytes)
    {
        if (bytes is not { } value)
        {
            return "unknown";
        }

        return value switch
        {
            >= (ulong)TiB => Scale(value / TiB, "TB"),
            >= (ulong)GiB => Scale(value / GiB, "GB"),
            >= (ulong)MiB => Scale(value / MiB, "MB"),
            >= (ulong)KiB => Scale(value / KiB, "KB"),
            _ => value.ToString(CultureInfo.InvariantCulture) + " B",
        };
    }

    private static string Scale(double value, string unit) =>
        Math.Round(value, 1).ToString("0.#", CultureInfo.InvariantCulture) + " " + unit;
}
