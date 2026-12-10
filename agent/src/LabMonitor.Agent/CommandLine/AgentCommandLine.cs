namespace LabMonitor.Agent.CommandLine;

internal enum AgentCommand
{
    Run,
    Collect,
    SetEnrollmentCode,
    Help,
    Version,
}

/// <summary>
/// Parsed command line. Agent flags are consumed here; configuration overrides of the
/// form <c>--Section:Key=value</c> are passed through to the configuration system.
/// </summary>
internal sealed record AgentCommandLine(
    AgentCommand Command,
    bool NoSend,
    string? OutputPath,
    string? Environment,
    IReadOnlyList<string> ConfigurationArgs,
    string? Error)
{
    public const string Usage = """
        LabMonitor Agent

        Usage:
          LabMonitor.Agent.exe                       Run (as Windows Service, or interactively in a terminal)
          LabMonitor.Agent.exe --no-send             Run interactively, collect on schedule, never contact the server
          LabMonitor.Agent.exe --collect             Collect everything once, print JSON, exit (never sends)
          LabMonitor.Agent.exe --collect --output <file.json>
          LabMonitor.Agent.exe --set-enrollment-code Store the site enrollment code (read from standard input), exit
          LabMonitor.Agent.exe --version
          LabMonitor.Agent.exe --help

        Options:
          --environment <name>                       Production (default) or Development
          --Agent:<Key>=<value>                      Override any configuration value, e.g. --Agent:ServerUrl=https://host/

        On Windows, run from an elevated (Administrator) prompt; only --version and --help work without it.
        Exit codes: 0 success, 1 fatal error, 2 invalid arguments, 3 invalid configuration, 4 administrator rights required.
        """;

    public static AgentCommandLine Parse(IReadOnlyList<string> args)
    {
        var command = AgentCommand.Run;
        var noSend = false;
        string? output = null;
        string? environment = null;
        var configArgs = new List<string>();

        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            switch (arg.ToLowerInvariant())
            {
                case "--collect":
                    command = AgentCommand.Collect;
                    break;
                case "--set-enrollment-code":
                    command = AgentCommand.SetEnrollmentCode;
                    break;
                case "--no-send":
                    noSend = true;
                    break;
                case "--output":
                case "-o":
                    if (!TryTakeValue(args, ref i, out output))
                    {
                        return Failed($"{arg} requires a file path.");
                    }

                    break;
                case "--environment":
                    if (!TryTakeValue(args, ref i, out environment))
                    {
                        return Failed("--environment requires a value.");
                    }

                    break;
                case "--version":
                    return Simple(AgentCommand.Version);
                case "--help":
                case "-h":
                case "-?":
                case "/?":
                    return Simple(AgentCommand.Help);
                default:
                    if (IsConfigurationOverride(arg))
                    {
                        configArgs.Add(arg);
                        break;
                    }

                    return Failed($"Unknown argument '{arg}'.");
            }
        }

        if (output is not null && command != AgentCommand.Collect)
        {
            return Failed("--output can only be used with --collect.");
        }

        if (noSend && command == AgentCommand.SetEnrollmentCode)
        {
            return Failed("--no-send cannot be combined with --set-enrollment-code.");
        }

        return new AgentCommandLine(command, noSend, output, environment, configArgs, null);
    }

    private static bool IsConfigurationOverride(string arg) =>
        arg.StartsWith("--", StringComparison.Ordinal)
        && arg.Contains(':', StringComparison.Ordinal)
        && arg.Contains('=', StringComparison.Ordinal);

    private static bool TryTakeValue(IReadOnlyList<string> args, ref int index, out string? value)
    {
        if (index + 1 < args.Count && !args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            value = args[++index];
            return true;
        }

        value = null;
        return false;
    }

    private static AgentCommandLine Simple(AgentCommand command) => new(command, false, null, null, [], null);

    private static AgentCommandLine Failed(string error) => new(AgentCommand.Help, false, null, null, [], error);
}
