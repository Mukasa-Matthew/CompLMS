using System.ComponentModel;
using System.Diagnostics;
using LabMonitor.Agent.Hosting;
using LabMonitor.Core.Configuration;
using LabMonitor.Infrastructure.Security;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LabMonitor.Agent.Workers;

/// <summary>Logs start-up/shutdown and applies process-level settings.</summary>
internal sealed class AgentLifecycleService(
    AgentRuntimeInfo runtime,
    AgentHostContext context,
    IOptions<AgentOptions> options,
    ILogger<AgentLifecycleService> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var agent = options.Value;
        logger.LogInformation(
            "LabMonitor Agent {AgentVersion} starting. Environment={Environment} Mode={Mode} Pid={ProcessId} DataDirectory={DataDirectory} Permissions={Permissions}",
            runtime.AgentVersion,
            runtime.Environment,
            runtime.IsWindowsService ? "WindowsService" : "Interactive",
            Environment.ProcessId,
            context.Paths.DataDirectory,
            context.PermissionHardening);

        if (string.IsNullOrWhiteSpace(agent.ServerUrl))
        {
            logger.LogWarning(
                "No ServerUrl configured. Data will be collected and queued locally only. Configure Agent:ServerUrl in {MachineConfigFile}.",
                AgentPaths.MachineConfigFile);
        }
        else
        {
            logger.LogInformation("Central server: {ServerUrl} NoSend={NoSend}", agent.ServerUrl, runtime.NoSend);
        }

        var unsafeWriters = ConfigurationFileAudit.FindUnsafeWriters(AgentPaths.MachineConfigFile);
        if (unsafeWriters.Count > 0)
        {
            logger.LogWarning(
                "SECURITY: {ConfigFile} can be modified by {Principals}. Non-administrators could redirect this agent. Re-run the installer or restrict the file to SYSTEM and Administrators.",
                AgentPaths.MachineConfigFile,
                string.Join(", ", unsafeWriters));
        }

        if (agent.LowerProcessPriority)
        {
            LowerPriority();
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation(
            "LabMonitor Agent {AgentVersion} stopping after {Uptime}.",
            runtime.AgentVersion,
            DateTimeOffset.UtcNow - runtime.StartedAtUtc);
        return Task.CompletedTask;
    }

    private void LowerPriority()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            process.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or PlatformNotSupportedException)
        {
            logger.LogWarning("Could not lower process priority: {Reason}", ex.Message);
        }
    }
}
