using LabMonitor.Core.Configuration;
using LabMonitor.Tests.TestSupport;
using Microsoft.Extensions.Options;

namespace LabMonitor.Tests.Configuration;

public class SoftwareScanPolicyTests
{
    [Fact]
    public void Policy_survives_restart_ignores_unsupported_values_and_can_revert()
    {
        using var temp = new TempDirectory();
        var options = Options.Create(new AgentOptions { SoftwareInventoryInterval = TimeSpan.FromHours(2) });
        var first = new SoftwareScanPolicy(temp.Paths, options);
        Assert.Equal(TimeSpan.FromHours(2), first.Interval);
        first.Apply(15);
        var restarted = new SoftwareScanPolicy(temp.Paths, options);
        Assert.Equal(TimeSpan.FromMinutes(15), restarted.Interval);
        restarted.Apply(-1);
        Assert.Equal(TimeSpan.FromMinutes(15), restarted.Interval);
        restarted.Apply(0);
        Assert.Equal(TimeSpan.FromHours(2), new SoftwareScanPolicy(temp.Paths, options).Interval);
    }
}
