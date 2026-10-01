using LabMonitor.Agent.CommandLine;
using LabMonitor.Agent.Hosting;

namespace LabMonitor.Tests.Agent;

public class ElevationPolicyTests
{
    [Theory]
    [InlineData(nameof(AgentCommand.Run))]
    [InlineData(nameof(AgentCommand.Collect))]
    public void Production_runs_on_windows_require_administrator(string commandName)
    {
        var command = Enum.Parse<AgentCommand>(commandName);

        Assert.False(ElevationPolicy.IsAllowed(command, isWindows: true, isWindowsService: false, isDevelopment: false, () => false));
        Assert.True(ElevationPolicy.IsAllowed(command, isWindows: true, isWindowsService: false, isDevelopment: false, () => true));
    }

    [Theory]
    [InlineData(nameof(AgentCommand.Version))]
    [InlineData(nameof(AgentCommand.Help))]
    public void Version_and_help_never_require_administrator(string commandName) =>
        Assert.True(ElevationPolicy.IsAllowed(
            Enum.Parse<AgentCommand>(commandName), isWindows: true, isWindowsService: false, isDevelopment: false, () => false));

    [Fact]
    public void Service_is_allowed_under_any_account_without_checking_elevation() =>
        Assert.True(ElevationPolicy.IsAllowed(AgentCommand.Run, isWindows: true, isWindowsService: true, isDevelopment: false,
            () => throw new InvalidOperationException("must not be evaluated")));

    [Fact]
    public void Development_and_non_windows_runs_are_allowed()
    {
        Assert.True(ElevationPolicy.IsAllowed(AgentCommand.Run, isWindows: true, isWindowsService: false, isDevelopment: true, () => false));
        Assert.True(ElevationPolicy.IsAllowed(AgentCommand.Collect, isWindows: false, isWindowsService: false, isDevelopment: false, () => false));
    }
}
