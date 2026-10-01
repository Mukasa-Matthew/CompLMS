namespace LabMonitor.Core.Collectors;

/// <summary>
/// Translations of numeric codes returned by Windows storage/memory providers.
/// Unknown codes map to null rather than to a guessed value.
/// </summary>
public static class HardwareMappings
{
    /// <summary>MSFT_PhysicalDisk.MediaType.</summary>
    public static string? DiskMediaType(ulong? code) => code switch
    {
        3 => "HDD",
        4 => "SSD",
        5 => "SCM",
        _ => null, // 0 = Unspecified
    };

    /// <summary>MSFT_PhysicalDisk.BusType.</summary>
    public static string? DiskBusType(ulong? code) => code switch
    {
        1 => "SCSI",
        2 => "ATAPI",
        3 => "ATA",
        4 => "IEEE1394",
        5 => "SSA",
        6 => "FibreChannel",
        7 => "USB",
        8 => "RAID",
        9 => "iSCSI",
        10 => "SAS",
        11 => "SATA",
        12 => "SD",
        13 => "MMC",
        14 => "Virtual",
        15 => "FileBackedVirtual",
        16 => "StorageSpaces",
        17 => "NVMe",
        18 => "SCM",
        19 => "UFS",
        _ => null,
    };

    /// <summary>Removable/virtual buses that are not part of the machine's fixed inventory.</summary>
    public static bool IsExcludedBus(string? busType) =>
        busType is "USB" or "FileBackedVirtual" or "SD" or "MMC";

    /// <summary>MSFT_PhysicalDisk.HealthStatus.</summary>
    public static string? DiskHealth(ulong? code) => code switch
    {
        0 => "Healthy",
        1 => "Warning",
        2 => "Unhealthy",
        _ => null, // 5 = Unknown
    };

    /// <summary>MSFT_PhysicalDisk.OperationalStatus (array; first meaningful value wins).</summary>
    public static string? DiskOperationalStatus(IReadOnlyList<ulong> codes)
    {
        foreach (var code in codes)
        {
            var text = code switch
            {
                2 => "OK",
                3 => "Degraded",
                4 => "Stressed",
                5 => "PredictiveFailure",
                6 => "Error",
                7 => "NonRecoverableError",
                10 => "Stopped",
                11 => "InService",
                13 => "LostCommunication",
                0xD010 => "Online",
                0xD012 => "NotUsable",
                0xD013 => "TransientError",
                0xD014 => "FailedMedia",
                _ => null,
            };
            if (text is not null)
            {
                return text;
            }
        }

        return null;
    }

    /// <summary>Win32_DiskDrive.Status fallback; "Pred Fail" means SMART predicts failure.</summary>
    public static string? LegacyDiskHealth(string? status) => status?.Trim().ToUpperInvariant() switch
    {
        "OK" => "Healthy",
        "PRED FAIL" => "Warning",
        "ERROR" or "DEGRADED" or "NONRECOVER" => "Unhealthy",
        _ => null,
    };

    /// <summary>Win32_PhysicalMemory.SMBIOSMemoryType.</summary>
    public static string? MemoryType(ulong? code) => code switch
    {
        20 => "DDR",
        21 => "DDR2",
        24 => "DDR3",
        26 => "DDR4",
        27 => "LPDDR",
        28 => "LPDDR2",
        29 => "LPDDR3",
        30 => "LPDDR4",
        34 => "DDR5",
        35 => "LPDDR5",
        _ => null,
    };

    private static readonly Dictionary<string, string> JedecVendors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["80CE"] = "Samsung",
        ["CE00"] = "Samsung",
        ["80AD"] = "SK hynix",
        ["AD00"] = "SK hynix",
        ["802C"] = "Micron",
        ["2C00"] = "Micron",
        ["859B"] = "Crucial",
        ["9801"] = "Kingston",
        ["0198"] = "Kingston",
        ["04CB"] = "A-DATA",
        ["CB04"] = "A-DATA",
        ["04CD"] = "G.Skill",
        ["029E"] = "Corsair",
        ["8551"] = "Qimonda",
        ["0443"] = "Ramaxel",
        ["4304"] = "Ramaxel",
    };

    /// <summary>Some firmware reports memory vendors as raw JEDEC IDs ("80CE"); translate the common ones.</summary>
    public static string? MemoryManufacturer(string? value)
    {
        if (value is null)
        {
            return null;
        }

        // Seen formats: "80CE", "80CE0000", "80CE000080CE".
        var key = value.Replace("0x", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
        if (key.Length is >= 4 and <= 16 && key.All(char.IsAsciiHexDigit) && JedecVendors.TryGetValue(key[..4], out var vendor))
        {
            return vendor;
        }

        return value;
    }
}
