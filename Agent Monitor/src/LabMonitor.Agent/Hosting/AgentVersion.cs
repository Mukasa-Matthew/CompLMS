using System.Reflection;

namespace LabMonitor.Agent.Hosting;

internal static class AgentVersion
{
    /// <summary>Semantic version from Directory.Build.props, without build metadata.</summary>
    public static string Current { get; } = Resolve();

    private static string Resolve()
    {
        var informational = typeof(AgentVersion).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

        if (string.IsNullOrWhiteSpace(informational))
        {
            return typeof(AgentVersion).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        }

        var plus = informational.IndexOf('+', StringComparison.Ordinal);
        return plus >= 0 ? informational[..plus] : informational;
    }
}
