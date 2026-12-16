using LabMonitor.Agent.CommandLine;
using LabMonitor.Agent.Workers;
using LabMonitor.Core;
using LabMonitor.Core.Configuration;
using LabMonitor.Infrastructure;
using LabMonitor.Infrastructure.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Serilog;

namespace LabMonitor.Agent.Hosting;

/// <summary>Facts established while building the host, logged at start-up.</summary>
internal sealed record AgentHostContext(AgentPaths Paths, bool DataDirectoryWritable, string PermissionHardening);

internal static class AgentHostFactory
{
    public const string EnvironmentVariablePrefix = "LABMONITOR_";

    public static IHost Build(AgentCommandLine cli, bool isWindowsService)
    {
        var environmentName = ResolveEnvironmentName(cli);
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            DisableDefaults = true,
            ApplicationName = "LabMonitor.Agent",
            EnvironmentName = environmentName,
            // Services start in System32; configuration must be read from the install folder.
            ContentRootPath = AppContext.BaseDirectory,
        });

        // Precedence (lowest to highest): shipped defaults, environment file,
        // machine-wide site config, LABMONITOR_* environment variables, command line.
        builder.Configuration
            .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
            .AddJsonFile($"appsettings.{environmentName}.json", optional: true, reloadOnChange: false)
            .AddJsonFile(AgentPaths.MachineConfigFile, optional: true, reloadOnChange: false)
            .AddEnvironmentVariables(EnvironmentVariablePrefix)
            .AddCommandLine([.. cli.ConfigurationArgs]);

        var section = builder.Configuration.GetSection(AgentOptions.SectionName);
        var options = section.Get<AgentOptions>() ?? new AgentOptions();
        options.Environment = environmentName;

        // A service always uses the protected ProgramData folder, even in Development:
        // LocalSystem's per-user folder is hidden under System32\config\systemprofile.
        var perUserDevelopmentData = options.IsDevelopment && !isWindowsService;
        var paths = AgentPaths.Resolve(options.DataDirectory, perUserDevelopmentData);
        var (writable, hardening) = InitializeDataDirectory(paths, hardenPermissions: !perUserDevelopmentData, cli.Command);

        var logger = writable
            ? LoggingSetup.CreateLogger(options, paths, interactive: !isWindowsService, AgentVersion.Current, cli.Command == AgentCommand.Collect)
            : LoggingSetup.CreateConsoleOnlyLogger(options, AgentVersion.Current);
        Log.Logger = logger;
        builder.Services.AddSerilog(dispose: false);

        builder.Services
            .AddOptions<AgentOptions>()
            .Bind(section)
            .PostConfigure(o => o.Environment = environmentName)
            .ValidateOnStart();
        builder.Services.AddSingleton<IValidateOptions<AgentOptions>, AgentOptionsValidator>();
        // Remote management stays off unless the protected machine configuration enables it.
        builder.Services.AddOptions<LabMonitor.Core.Management.ManagementOptions>()
            .Bind(builder.Configuration.GetSection(LabMonitor.Core.Management.ManagementOptions.SectionName));

        builder.Services.AddSingleton(paths);
        builder.Services.AddSingleton(new AgentHostContext(paths, writable, hardening));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(new AgentRuntimeInfo(
            AgentVersion.Current,
            environmentName,
            isWindowsService,
            NoSend: cli.NoSend || cli.Command == AgentCommand.Collect,
            StartedAtUtc: DateTimeOffset.UtcNow));

        builder.Services.Configure<HostOptions>(host =>
        {
            host.ShutdownTimeout = TimeSpan.FromSeconds(15);
            host.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.StopHost;
        });

        builder.ConfigureContainer(new DefaultServiceProviderFactory(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true,
        }));

        builder.Services.AddLabMonitorCore();
        builder.Services.AddLabMonitorInfrastructure();

        if (cli.Command == AgentCommand.Run)
        {
            builder.Services.AddWindowsService(o => o.ServiceName = AgentServiceInfo.ServiceName);
            builder.Services.AddHostedService<AgentLifecycleService>();
            builder.Services.AddHostedService<IdentityInitializer>();
            builder.Services.AddHostedService<StatusFileWorker>();
            builder.Services.AddHostedService<HeartbeatWorker>();
            builder.Services.AddHostedService<TelemetryWorker>();
            builder.Services.AddHostedService<HardwareInventoryWorker>();
            builder.Services.AddHostedService<SoftwareInventoryWorker>();
            builder.Services.AddHostedService<DeliveryWorker>();
            if (!cli.NoSend)
            {
                builder.Services.AddHostedService<ManagementWorker>();
            }
        }

        return builder.Build();
    }

    public static string ResolveEnvironmentName(AgentCommandLine cli)
    {
        var name = cli.Environment
            ?? Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")
            ?? Environments.Production;
        return string.IsNullOrWhiteSpace(name) ? Environments.Production : name.Trim();
    }

    private static (bool Writable, string Hardening) InitializeDataDirectory(
        AgentPaths paths, bool hardenPermissions, AgentCommand command)
    {
        try
        {
            return (true, DataDirectoryInitializer.Initialize(paths, hardenPermissions));
        }
        catch (UnauthorizedAccessException) when (command == AgentCommand.Collect)
        {
            // A non-elevated diagnostic run may not write to the protected ProgramData folder.
            return (false, "not writable by current user (run elevated for full results)");
        }
    }
}
