namespace LabMonitor.Core.Models;

public enum InstallScope
{
    /// <summary>Installed for all users (HKLM).</summary>
    Machine,

    /// <summary>Installed for one user (loaded HKEY_USERS hive). The user is never identified.</summary>
    User,
}

public enum SoftwareArchitecture
{
    X64,
    X86,
    Arm64,
}

public sealed record SoftwareInventory
{
    public IReadOnlyList<InstalledApplication> Applications { get; init; } = [];
}

public sealed record InstalledApplication
{
    public required string Name { get; init; }

    public string? Version { get; init; }

    public string? Publisher { get; init; }

    public DateOnly? InstallDate { get; init; }

    public string? InstallLocation { get; init; }

    /// <summary>Uninstall registry key name (often a product GUID). Not an executable command.</summary>
    public required string UninstallKey { get; init; }

    public InstallScope Scope { get; init; }

    /// <summary>Registry view the entry came from; null for per-user installs.</summary>
    public SoftwareArchitecture? Architecture { get; init; }

    public ulong? EstimatedSizeBytes { get; init; }
}
