namespace LabMonitor.Core.Models;

public enum ChangeCategory
{
    Computer,
    OperatingSystem,
    Processor,
    Memory,
    Storage,
    Network,
    Software,
}

public enum ChangeType
{
    Added,
    Removed,
    Changed,
}

/// <summary>A detected inventory difference, e.g. "Visual Studio Code installed".</summary>
public sealed record InventoryChange
{
    public required ChangeCategory Category { get; init; }

    public required ChangeType ChangeType { get; init; }

    /// <summary>What changed, e.g. the application name, disk model or "Installed memory".</summary>
    public required string Subject { get; init; }

    public string? PreviousValue { get; init; }

    public string? CurrentValue { get; init; }

    /// <summary>Human-readable sentence for dashboards and event logs.</summary>
    public required string Summary { get; init; }
}
