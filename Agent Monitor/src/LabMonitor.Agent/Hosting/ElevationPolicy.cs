using LabMonitor.Agent.CommandLine;

namespace LabMonitor.Agent.Hosting;

/// <summary>
/// Production runs on Windows require administrator rights, so a standard user cannot start
/// the agent and create the machine-wide data folder with permissions they control. The
/// service itself is exempt: SCM starts it as LocalSystem or its virtual service account.
/// </summary>
internal static class ElevationPolicy
{
    public const string Message = """
        LabMonitor Agent must be run as Administrator.

          To test the collectors, double-click Start-LabMonitor-Test and click Yes,
          or run this in PowerShell opened with "Run as administrator":
            .\LabMonitor.Agent.exe --collect --output C:\Temp\labmonitor-inventory.json

          In normal operation the agent runs as the Windows service "LabMonitorAgent",
          installed with install-service.ps1.
        """;

    public static bool IsAllowed(
        AgentCommand command,
        bool isWindows,
        bool isWindowsService,
        bool isDevelopment,
        Func<bool> isElevated)
    {
        if (command is AgentCommand.Help or AgentCommand.Version || !isWindows || isWindowsService || isDevelopment)
        {
            return true;
        }

        return isElevated();
    }
}
