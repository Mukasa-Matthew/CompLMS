using System.Security.Cryptography;
using System.Text;
using LabMonitor.Core.Normalization;

namespace LabMonitor.Core.Identity;

/// <summary>Raw firmware identifiers read from the machine.</summary>
public sealed record HardwareIdentifiers(string? SystemUuid, string? BiosSerialNumber);

public static class HardwareBinding
{
    /// <summary>
    /// Computes a stable one-way binding, or null when the firmware exposes only
    /// placeholder values (in which case clone detection is not possible).
    /// </summary>
    public static string? Compute(HardwareIdentifiers identifiers)
    {
        ArgumentNullException.ThrowIfNull(identifiers);

        var uuid = HardwareValueSanitizer.CleanUuid(identifiers.SystemUuid);
        var serial = HardwareValueSanitizer.Clean(identifiers.BiosSerialNumber);
        if (uuid is null && serial is null)
        {
            return null;
        }

        var canonical = $"v1|uuid={uuid?.ToUpperInvariant()}|serial={serial?.ToUpperInvariant()}";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }
}
