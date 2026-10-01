namespace LabMonitor.Core.Configuration;

/// <summary>
/// Root agent configuration, bound from the <c>Agent</c> configuration section.
/// Defaults are safe for production; see <see cref="AgentOptionsValidator"/> for allowed ranges.
/// </summary>
public sealed class AgentOptions
{
    public const string SectionName = "Agent";

    /// <summary>
    /// Hosting environment name (Production, Development, ...). Populated from the host
    /// environment, not from configuration, so there is a single source of truth.
    /// </summary>
    public string Environment { get; set; } = "Production";

    /// <summary>
    /// Base URL of the central server, e.g. <c>https://labmonitor.school.edu/</c>.
    /// When empty the agent still collects and queues data but makes no network calls.
    /// </summary>
    public string? ServerUrl { get; set; }

    /// <summary>
    /// Overrides the data directory. Empty means <c>%ProgramData%\LabMonitor</c>
    /// (Production) or a per-user folder (Development). Environment variables are expanded.
    /// </summary>
    public string? DataDirectory { get; set; }

    public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromSeconds(60);

    public TimeSpan TelemetryInterval { get; set; } = TimeSpan.FromSeconds(60);

    public TimeSpan HardwareInventoryInterval { get; set; } = TimeSpan.FromHours(6);

    public TimeSpan SoftwareInventoryInterval { get; set; } = TimeSpan.FromHours(6);

    /// <summary>
    /// An unchanged inventory section is re-sent at most this often, so the server
    /// can reconcile even if it lost data. Changed sections are always sent.
    /// </summary>
    public TimeSpan InventoryResendInterval { get; set; } = TimeSpan.FromHours(24);

    /// <summary>
    /// Maximum random delay before the first network activity after start-up. Prevents
    /// hundreds of lab PCs that power on together from hitting the server simultaneously.
    /// </summary>
    public TimeSpan StartupJitter { get; set; } = TimeSpan.FromSeconds(30);

    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(30);

    public int MaxRequestBodyBytes { get; set; } = 4 * 1024 * 1024;

    /// <summary>Gzip request bodies (Content-Encoding: gzip).</summary>
    public bool CompressRequests { get; set; } = true;

    /// <summary>Run the agent process at BelowNormal priority.</summary>
    public bool LowerProcessPriority { get; set; } = true;

    public RetryOptions Retry { get; set; } = new();

    public QueueOptions Queue { get; set; } = new();

    public LogOptions Logging { get; set; } = new();

    public SoftwareInventoryOptions Software { get; set; } = new();

    public bool IsDevelopment =>
        string.Equals(Environment, "Development", StringComparison.OrdinalIgnoreCase);
}

public sealed class RetryOptions
{
    public TimeSpan BaseDelay { get; set; } = TimeSpan.FromSeconds(5);

    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromMinutes(10);
}

public sealed class QueueOptions
{
    public int MaxItems { get; set; } = 2000;

    public long MaxTotalBytes { get; set; } = 20L * 1024 * 1024;

    /// <summary>Unsent performance samples older than this are discarded.</summary>
    public TimeSpan TelemetryRetention { get; set; } = TimeSpan.FromHours(24);

    /// <summary>Unsent inventory reports older than this are discarded.</summary>
    public TimeSpan InventoryRetention { get; set; } = TimeSpan.FromDays(14);

    /// <summary>Maximum queued telemetry reports merged into one upload after an outage.</summary>
    public int MaxTelemetryBatchSize { get; set; } = 120;
}

public sealed class LogOptions
{
    /// <summary>Verbose, Debug, Information, Warning, Error or Fatal.</summary>
    public string MinimumLevel { get; set; } = "Information";

    /// <summary>Text (human readable, with structured properties) or Json (CLEF).</summary>
    public string Format { get; set; } = "Text";

    /// <summary>Number of log files kept. Files roll daily and when they reach the size limit.</summary>
    public int RetainedFileCount { get; set; } = 14;

    public long FileSizeLimitBytes { get; set; } = 5L * 1024 * 1024;
}

public sealed class SoftwareInventoryOptions
{
    /// <summary>
    /// Include per-user installations from currently loaded user registry hives.
    /// Only application metadata is collected; the user's identity is never reported.
    /// </summary>
    public bool IncludePerUserInstalls { get; set; } = true;
}
