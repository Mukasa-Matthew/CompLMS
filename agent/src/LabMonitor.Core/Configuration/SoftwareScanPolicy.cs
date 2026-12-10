using Microsoft.Extensions.Options;

namespace LabMonitor.Core.Configuration;

/// <summary>Only the enumerated software scan intervals can be supplied by the server.</summary>
public sealed class SoftwareScanPolicy
{
    private readonly string path;
    private readonly TimeSpan local;
    private int minutes;
    public SoftwareScanPolicy(AgentPaths paths, IOptions<AgentOptions> options)
    {
        path = Path.Combine(paths.StateDirectory, "software-scan-minutes");
        local = options.Value.SoftwareInventoryInterval;
        if (File.Exists(path) && int.TryParse(File.ReadAllText(path), out var cached) && Allowed(cached))
            minutes = cached;
    }

    public TimeSpan Interval => Volatile.Read(ref minutes) is var m && m > 0 ? TimeSpan.FromMinutes(m) : local;

    private static bool Allowed(int value) => value is 0 or 15 or 30 or 60 or 360;

    public void Apply(int value)
    {
        if (!Allowed(value) || value == Volatile.Read(ref minutes)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".tmp", value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        File.Move(path + ".tmp", path, true);
        Volatile.Write(ref minutes, value);
    }
}
