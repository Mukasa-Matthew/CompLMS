using LabMonitor.Core.Configuration;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Compact;

namespace LabMonitor.Agent.Hosting;

internal static class LoggingSetup
{
    private const string TextTemplate =
        "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj} {Properties:j}{NewLine}{Exception}";

    private const string ConsoleTemplate =
        "[{Timestamp:HH:mm:ss} {Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}";

    /// <summary>
    /// Logger used before configuration is loaded. Writes to the console when
    /// interactive; start-up failures are re-logged by the full logger when possible.
    /// </summary>
    public static Logger CreateBootstrapLogger(bool interactive)
    {
        var config = new LoggerConfiguration().MinimumLevel.Information();
        if (interactive)
        {
            config.WriteTo.Console(outputTemplate: ConsoleTemplate);
        }

        return config.CreateLogger();
    }

    /// <param name="consoleToStdErr">
    /// Send console output to stderr so stdout carries only the JSON of <c>--collect</c>.
    /// </param>
    public static Logger CreateLogger(
        AgentOptions options, AgentPaths paths, bool interactive, string agentVersion, bool consoleToStdErr)
    {
        var logOptions = options.Logging ?? new LogOptions();

        // Values are clamped here because logging is configured before options validation runs.
        var retained = Math.Clamp(logOptions.RetainedFileCount, 1, 365);
        var sizeLimit = Math.Clamp(logOptions.FileSizeLimitBytes, 1L * 1024 * 1024, 1024L * 1024 * 1024);

        var config = CreateBaseConfiguration(logOptions, agentVersion);

        var logFile = Path.Combine(paths.LogsDirectory, "agent-.log");
        if (string.Equals(logOptions.Format, "Json", StringComparison.OrdinalIgnoreCase))
        {
            config.WriteTo.File(
                new CompactJsonFormatter(),
                logFile,
                fileSizeLimitBytes: sizeLimit,
                rollOnFileSizeLimit: true,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: retained);
        }
        else
        {
            config.WriteTo.File(
                logFile,
                outputTemplate: TextTemplate,
                fileSizeLimitBytes: sizeLimit,
                rollOnFileSizeLimit: true,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: retained);
        }

        if (interactive)
        {
            WriteToConsole(config, consoleToStdErr);
        }

        return config.CreateLogger();
    }

    /// <summary>Used by diagnostic runs that cannot write to the data directory.</summary>
    public static Logger CreateConsoleOnlyLogger(AgentOptions options, string agentVersion)
    {
        var config = CreateBaseConfiguration(options.Logging ?? new LogOptions(), agentVersion);
        WriteToConsole(config, toStdErr: true);
        return config.CreateLogger();
    }

    private static LoggerConfiguration CreateBaseConfiguration(LogOptions logOptions, string agentVersion)
    {
        var level = Enum.TryParse<LogEventLevel>(logOptions.MinimumLevel, ignoreCase: true, out var parsed)
            ? parsed
            : LogEventLevel.Information;

        return new LoggerConfiguration()
            .MinimumLevel.Is(level)
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.Hosting.Lifetime", LogEventLevel.Information)
            .MinimumLevel.Override("System.Net.Http.HttpClient", LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .Enrich.WithProperty("AgentVersion", agentVersion);
    }

    private static void WriteToConsole(LoggerConfiguration config, bool toStdErr) =>
        config.WriteTo.Console(
            outputTemplate: ConsoleTemplate,
            standardErrorFromLevel: toStdErr ? LogEventLevel.Verbose : null);
}
