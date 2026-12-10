using LabMonitor.Core.Configuration;
using Microsoft.Extensions.Configuration;

namespace LabMonitor.Tests.Configuration;

/// <summary>Every configuration file shipped in the repository must bind and pass validation.</summary>
public class ShippedConfigurationTests
{
    [Theory]
    [InlineData("src/LabMonitor.Agent/appsettings.json", "Production")]
    [InlineData("src/LabMonitor.Agent/appsettings.Development.json", "Development")]
    [InlineData("deploy/agent.json.example", "Production")]
    public void Shipped_configuration_is_valid(string relativePath, string environment)
    {
        var path = Path.Combine(FindRepositoryRoot(), relativePath);
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(FindRepositoryRoot(), "src/LabMonitor.Agent/appsettings.json"))
            .AddJsonFile(path)
            .Build();

        var options = new AgentOptions();
        configuration.GetSection("Agent").Bind(options, o => o.ErrorOnUnknownConfiguration = true);
        options.Environment = environment;

        Assert.Empty(AgentOptionsValidator.GetFailures(options));
    }

    private static string FindRepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "LabMonitor.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Repository root (LabMonitor.slnx) not found.");
    }
}
