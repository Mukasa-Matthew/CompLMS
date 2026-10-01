namespace LabMonitor.Core.Configuration;

/// <summary>
/// Resolved locations of all agent-owned files. Everything the agent writes lives
/// under <see cref="DataDirectory"/>; binaries stay read-only in the install folder
/// so a future updater can swap them independently of state.
/// </summary>
public sealed class AgentPaths
{
    public const string ProductFolderName = "LabMonitor";
    public const string DevelopmentFolderName = "LabMonitor-Dev";

    public AgentPaths(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        DataDirectory = Path.GetFullPath(dataDirectory);
    }

    public string DataDirectory { get; }

    public string IdentityDirectory => Path.Combine(DataDirectory, "identity");

    public string StateDirectory => Path.Combine(DataDirectory, "state");

    public string QueueDirectory => Path.Combine(DataDirectory, "queue");

    public string LogsDirectory => Path.Combine(DataDirectory, "logs");

    public string SecretsDirectory => Path.Combine(DataDirectory, "secrets");

    public string DiagnosticsDirectory => Path.Combine(DataDirectory, "diagnostics");

    /// <summary>
    /// Site-specific configuration (e.g. ServerUrl written by the MSI). Always at the
    /// machine-wide location so it survives agent upgrades and is independent of
    /// <see cref="AgentOptions.DataDirectory"/>.
    /// </summary>
    public static string MachineConfigFile =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            ProductFolderName,
            "config",
            "agent.json");

    public IEnumerable<string> AllDirectories =>
    [
        DataDirectory,
        IdentityDirectory,
        StateDirectory,
        QueueDirectory,
        LogsDirectory,
        SecretsDirectory,
        DiagnosticsDirectory,
    ];

    public static AgentPaths Resolve(string? configuredDataDirectory, bool isDevelopment)
    {
        if (!string.IsNullOrWhiteSpace(configuredDataDirectory))
        {
            var expanded = Environment.ExpandEnvironmentVariables(configuredDataDirectory.Trim());
            if (!Path.IsPathFullyQualified(expanded))
            {
                throw new ArgumentException(
                    $"Agent:DataDirectory must be an absolute path (was '{configuredDataDirectory}').",
                    nameof(configuredDataDirectory));
            }

            return new AgentPaths(expanded);
        }

        var root = isDevelopment
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), DevelopmentFolderName)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), ProductFolderName);

        return new AgentPaths(root);
    }
}
