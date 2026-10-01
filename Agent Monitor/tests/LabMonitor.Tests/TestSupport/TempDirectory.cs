using LabMonitor.Core.Configuration;

namespace LabMonitor.Tests.TestSupport;

internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "labmonitor-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
        Paths = new AgentPaths(Path);
        foreach (var directory in Paths.AllDirectories)
        {
            Directory.CreateDirectory(directory);
        }
    }

    public string Path { get; }

    public AgentPaths Paths { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
