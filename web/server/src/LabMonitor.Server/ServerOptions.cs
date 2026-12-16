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
    public string? CatalogDirectory { get; set; }

    /// <summary>Private directory (0700, outside the web root) holding task signing private keys.</summary>
    public string? ManagementKeyDirectory { get; set; }

    /// <summary>
    /// Privileged task types (RestartDevice, ShutdownDevice, SleepDevice, LockWorkstation, WakeOnLanRelay) that
    /// have passed verification on Windows (docs/windows-test-guide.md). Empty by default: none can be created.
    /// </summary>
    public List<string> WindowsVerifiedTaskTypes { get; set; } = [];

    /// <summary>Master switch for leasing management tasks to agents. Off by default.</summary>
    public bool ManagementDispatchEnabled { get; set; }

    /// <summary>Independent recovery anchor URL and bearer token. HTTPS is required outside loopback development.</summary>
    public string? RecoveryAnchorUrl { get; set; }
    public string? RecoveryAnchorToken { get; set; }
    public Guid RecoveryInstallationId { get; set; }
    public long CatalogMaxFileBytes { get; set; } = 256L * 1024 * 1024;
    public long CatalogQuotaBytes { get; set; } = 4L * 1024 * 1024 * 1024;

    /// <summary>Path of the local clamd Unix socket. Installers are never sent to external scanners.</summary>
    public string? ClamAvSocket { get; set; }

    /// <summary>Loopback clamd TCP endpoint (host:port); only 127.0.0.1, ::1 or localhost are accepted.</summary>
    public string? ClamAvTcp { get; set; }

    /// <summary>Signature databases older than this make the scanner "outdated" and scans fail closed.</summary>
    public TimeSpan ClamAvMaxSignatureAge { get; set; } = TimeSpan.FromDays(3);
    public TimeSpan ClamAvScanTimeout { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Directory of operator-verified root certificates (PEM/CER) trusted for code signing.
    /// When set, only these roots are trusted (the system store is not used).</summary>
    public string? CodeSigningRootsDirectory { get; set; }

    /// <summary>Check certificate revocation online (CRL/OCSP). Off by default: offline servers would
    /// otherwise report every package as unverifiable.</summary>
    public bool CodeSigningOnlineRevocation { get; set; }

    /// <summary>Separation of duties: the approver must differ from the person who recorded the test result.</summary>
    public bool PackageApprovalRequiresSecondPerson { get; set; }
}
