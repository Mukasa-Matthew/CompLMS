using LabMonitor.Agent;
using LabMonitor.Agent.CommandLine;
using LabMonitor.Agent.Diagnostics;
using LabMonitor.Agent.Hosting;
using LabMonitor.Core.Configuration;
using LabMonitor.Infrastructure.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Options;
using Serilog;

var cli = AgentCommandLine.Parse(args);

if (cli.Error is not null)
{
    Console.Error.WriteLine(cli.Error);
    Console.Error.WriteLine();
    Console.Error.WriteLine(AgentCommandLine.Usage);
    return ExitCodes.InvalidArguments;
}

switch (cli.Command)
{
    case AgentCommand.Help:
        Console.WriteLine(AgentCommandLine.Usage);
        return ExitCodes.Success;
    case AgentCommand.Version:
        Console.WriteLine(AgentVersion.Current);
        return ExitCodes.Success;
}

var isWindowsService = WindowsServiceHelpers.IsWindowsService();
var isDevelopment = string.Equals(
    AgentHostFactory.ResolveEnvironmentName(cli), Environments.Development, StringComparison.OrdinalIgnoreCase);

if (!ElevationPolicy.IsAllowed(cli.Command, OperatingSystem.IsWindows(), isWindowsService, isDevelopment, IsElevated))
{
    Console.Error.WriteLine(ElevationPolicy.Message);
    PauseIfStartedFromExplorer();
    return ExitCodes.RequiresAdministrator;
}

Log.Logger = LoggingSetup.CreateBootstrapLogger(interactive: !isWindowsService);

try
{
    using var host = AgentHostFactory.Build(cli, isWindowsService);

    // Fail fast with a clean message before any hosted service reads the options.
    _ = host.Services.GetRequiredService<IOptions<AgentOptions>>().Value;

    if (cli.Command == AgentCommand.Collect)
    {
        return await CollectCommand.RunAsync(host, cli.OutputPath, CancellationToken.None);
    }

    if (cli.Command == AgentCommand.SetEnrollmentCode)
    {
        return await EnrollmentCodeCommand.RunAsync(host, Console.In, CancellationToken.None);
    }

    await host.RunAsync();

    // Workers set a non-zero exit code on fatal errors so the Service Control Manager
    // treats the stop as a failure and applies the configured recovery actions.
    return Environment.ExitCode;
}
catch (OptionsValidationException ex)
{
    Log.Fatal("Invalid configuration: {Failures}", ex.Failures);
    return ExitCodes.InvalidConfiguration;
}
catch (Exception ex)
{
    Log.Fatal(ex, "LabMonitor Agent terminated unexpectedly.");
    return ExitCodes.Fatal;
}
finally
{
    await Log.CloseAndFlushAsync();
}

static bool IsElevated() =>
    OperatingSystem.IsWindows() && WindowsPrivileges.IsSystemOrElevatedAdministrator();

// A double-clicked console window closes on exit; keep the message readable.
static void PauseIfStartedFromExplorer()
{
    if (OperatingSystem.IsWindows() && !Console.IsInputRedirected && WindowsConsole.IsOnlyProcessInConsole())
    {
        Console.Error.WriteLine();
        Console.Error.WriteLine("Press any key to close this window.");
        Console.ReadKey(intercept: true);
    }
}
