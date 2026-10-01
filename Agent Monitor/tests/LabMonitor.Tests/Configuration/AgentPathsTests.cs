using LabMonitor.Core.Configuration;

namespace LabMonitor.Tests.Configuration;

public class AgentPathsTests
{
    [Fact]
    public void Production_default_is_under_common_application_data()
    {
        var paths = AgentPaths.Resolve(null, isDevelopment: false);

        var expected = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            AgentPaths.ProductFolderName);
        Assert.Equal(Path.GetFullPath(expected), paths.DataDirectory);
    }

    [Fact]
    public void Development_default_is_per_user_so_no_elevation_is_needed()
    {
        var paths = AgentPaths.Resolve("  ", isDevelopment: true);

        Assert.EndsWith(AgentPaths.DevelopmentFolderName, paths.DataDirectory, StringComparison.Ordinal);
    }

    [Fact]
    public void Configured_directory_must_be_absolute()
    {
        Assert.Throws<ArgumentException>(() => AgentPaths.Resolve("relative/dir", isDevelopment: false));
    }

    [Fact]
    public void Subdirectories_are_inside_data_directory()
    {
        var root = Path.Combine(Path.GetTempPath(), "lm-paths-test");
        var paths = AgentPaths.Resolve(root, isDevelopment: false);

        Assert.All(paths.AllDirectories, d => Assert.StartsWith(paths.DataDirectory, d, StringComparison.Ordinal));
    }
}
