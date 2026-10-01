using LabMonitor.Core.Collectors;
using LabMonitor.Core.Models;
using LabMonitor.Infrastructure.Windows.Registry;
using LabMonitor.Infrastructure.Windows.Wmi;

namespace LabMonitor.Tests.TestSupport;

/// <summary>Returns canned records for queries whose FROM clause matches a registered class.</summary>
internal sealed class FakeWmiClient : IWmiClient
{
    private readonly Dictionary<string, Func<IReadOnlyList<WmiRecord>>> _classes = new(StringComparer.OrdinalIgnoreCase);

    public List<string> Queries { get; } = [];

    public FakeWmiClient Add(string wmiClass, params Dictionary<string, object?>[] records)
    {
        _classes[wmiClass] = () => records.Select(r => new WmiRecord(r)).ToArray();
        return this;
    }

    public FakeWmiClient Fail(string wmiClass, string message = "Invalid class")
    {
        _classes[wmiClass] = () => throw new InvalidOperationException(message);
        return this;
    }

    public IReadOnlyList<WmiRecord> Query(string wql, string wmiNamespace = IWmiClient.DefaultNamespace)
    {
        Queries.Add(wql);
        var wmiClass = wql.Split(" FROM ", StringSplitOptions.TrimEntries)[^1];
        return _classes.TryGetValue(wmiClass, out var factory)
            ? factory()
            : throw new InvalidOperationException($"Not found: {wmiClass}");
    }
}

internal sealed class FakeRegistryReader : IRegistryReader
{
    private readonly Dictionary<string, Dictionary<string, object?>> _keys = new(StringComparer.OrdinalIgnoreCase);

    public FakeRegistryReader AddKey(RegistryRoot root, RegistryViewKind view, string path, Dictionary<string, object?> values)
    {
        _keys[Key(root, view, path)] = new Dictionary<string, object?>(values, StringComparer.OrdinalIgnoreCase);
        return this;
    }

    public IReadOnlyList<string> GetSubKeyNames(RegistryRoot root, RegistryViewKind view, string path)
    {
        var prefix = path.Length == 0 ? Key(root, view, path) : Key(root, view, path) + "\\";
        return _keys.Keys
            .Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(k => k[prefix.Length..].Split('\\')[0])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public IReadOnlyDictionary<string, object?>? GetValues(
        RegistryRoot root, RegistryViewKind view, string path, IReadOnlyCollection<string> valueNames) =>
        _keys.TryGetValue(Key(root, view, path), out var values)
            ? values.Where(v => valueNames.Contains(v.Key, StringComparer.OrdinalIgnoreCase)).ToDictionary(v => v.Key, v => v.Value)
            : null;

    private static string Key(RegistryRoot root, RegistryViewKind view, string path) => $"{root}|{view}|{path}";
}

internal sealed class FakeSystemMetrics : ISystemMetrics
{
    private readonly Queue<CpuTimes?> _cpu = new();

    public MemoryStatus? Memory { get; set; } = new MemoryStatus(16UL << 30, 6UL << 30);

    public TimeSpan Uptime { get; set; } = TimeSpan.FromHours(3);

    public FakeSystemMetrics EnqueueCpu(params CpuTimes?[] samples)
    {
        foreach (var sample in samples)
        {
            _cpu.Enqueue(sample);
        }

        return this;
    }

    public CpuTimes? GetCpuTimes() => _cpu.Count > 0 ? _cpu.Dequeue() : null;

    public MemoryStatus? GetMemoryStatus() => Memory;

    public TimeSpan GetUptime() => Uptime;
}

internal sealed class FakeVolumeProvider(params VolumeInfo[] volumes) : IVolumeProvider
{
    public VolumeInfo[] Volumes { get; set; } = volumes;

    public IReadOnlyList<VolumeInfo> GetFixedVolumes() => Volumes;
}

internal static class Rec
{
    public static Dictionary<string, object?> Of(params (string Key, object? Value)[] values) =>
        values.ToDictionary(v => v.Key, v => v.Value, StringComparer.OrdinalIgnoreCase);
}
