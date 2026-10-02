namespace LabMonitor.Server;

public sealed class ServerOptions
{
    public const string SectionName = "LabMonitor";

    /// <summary>A device is online when its last heartbeat is more recent than this.</summary>
    public TimeSpan OnlineWindow { get; set; } = TimeSpan.FromMinutes(3);

    public int TelemetryRetentionDays { get; set; } = 30;

    public int ChangeRetentionDays { get; set; } = 365;

    public int AuditRetentionDays { get; set; } = 365;

    /// <summary>First administrator, created only while no administrator exists.</summary>
    public string BootstrapAdminUsername { get; set; } = "admin";

    public string? BootstrapAdminPassword { get; set; }

    /// <summary>Enrollment attempts allowed per client IP address and minute.</summary>
    public int EnrollPermitsPerMinute { get; set; } = 30;

    /// <summary>Dashboard sign-in attempts allowed per client IP address and minute.</summary>
    public int LoginPermitsPerMinute { get; set; } = 10;

    /// <summary>Folder for ASP.NET Core data-protection keys (sign-in cookies survive restarts).</summary>
    public string? KeysDirectory { get; set; }
}
