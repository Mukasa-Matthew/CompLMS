using LabMonitor.Agent.CommandLine;

namespace LabMonitor.Tests.Agent;

public class AgentCommandLineTests
{
    [Fact]
    public void No_arguments_runs_the_agent()
    {
        var cli = AgentCommandLine.Parse([]);

        Assert.Equal(AgentCommand.Run, cli.Command);
        Assert.False(cli.NoSend);
        Assert.Null(cli.Error);
    }

    [Fact]
    public void Collect_with_output()
    {
        var cli = AgentCommandLine.Parse(["--collect", "--output", "inventory.json"]);

        Assert.Equal(AgentCommand.Collect, cli.Command);
        Assert.Equal("inventory.json", cli.OutputPath);
    }

    [Fact]
    public void Set_enrollment_code_takes_no_value_on_the_command_line()
    {
        Assert.Equal(AgentCommand.SetEnrollmentCode, AgentCommandLine.Parse(["--set-enrollment-code"]).Command);
        Assert.NotNull(AgentCommandLine.Parse(["--set-enrollment-code", "K7QM-2XRP-9TWD-HC4B"]).Error);
        Assert.NotNull(AgentCommandLine.Parse(["--set-enrollment-code", "--no-send"]).Error);
    }

    [Fact]
    public void No_send_and_environment()
    {
        var cli = AgentCommandLine.Parse(["--no-send", "--environment", "Development"]);

        Assert.True(cli.NoSend);
        Assert.Equal("Development", cli.Environment);
    }

    [Fact]
    public void Configuration_overrides_are_passed_through()
    {
        var cli = AgentCommandLine.Parse(["--Agent:ServerUrl=https://server/", "--no-send"]);

        Assert.Equal(["--Agent:ServerUrl=https://server/"], cli.ConfigurationArgs);
    }

    [Theory]
    [InlineData("--bogus")]
    [InlineData("--output")]
    [InlineData("--environment")]
    public void Invalid_arguments_produce_an_error(string arg)
    {
        Assert.NotNull(AgentCommandLine.Parse([arg]).Error);
    }

    [Fact]
    public void Output_without_collect_is_rejected()
    {
        Assert.NotNull(AgentCommandLine.Parse(["--output", "x.json"]).Error);
    }

    [Theory]
    [InlineData("--help", "Help")]
    [InlineData("-h", "Help")]
    [InlineData("--version", "Version")]
    public void Informational_commands(string arg, string expected)
    {
        Assert.Equal(expected, AgentCommandLine.Parse([arg]).Command.ToString());
    }
}
