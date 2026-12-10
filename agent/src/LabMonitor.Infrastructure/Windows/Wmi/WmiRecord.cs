using System.Globalization;
using LabMonitor.Core.Normalization;

namespace LabMonitor.Infrastructure.Windows.Wmi;

/// <summary>Property bag for one WMI object, with tolerant typed accessors.</summary>
public sealed class WmiRecord(IReadOnlyDictionary<string, object?> properties)
{
    private readonly Dictionary<string, object?> _properties =
        new(properties, StringComparer.OrdinalIgnoreCase);

    public object? this[string name] => _properties.GetValueOrDefault(name);

    public string? GetString(string name, int maxLength = TextNormalizer.DefaultMaxLength) =>
        TextNormalizer.Clean(this[name], maxLength);

    public ulong? GetUInt64(string name) => this[name] switch
    {
        null => null,
        ulong u => u,
        long l when l >= 0 => (ulong)l,
        uint u => u,
        int i when i >= 0 => (ulong)i,
        ushort u => u,
        short s when s >= 0 => (ulong)s,
        byte b => b,
        string s when ulong.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
        _ => null,
    };

    public int? GetInt32(string name)
    {
        var value = GetUInt64(name);
        return value is <= int.MaxValue ? (int)value.Value : null;
    }

    public bool? GetBoolean(string name) => this[name] switch
    {
        bool b => b,
        string s when bool.TryParse(s, out var parsed) => parsed,
        _ => null,
    };

    public IReadOnlyList<ulong> GetUInt64Array(string name) => this[name] switch
    {
        ushort[] values => values.Select(v => (ulong)v).ToArray(),
        uint[] values => values.Select(v => (ulong)v).ToArray(),
        int[] values => values.Where(v => v >= 0).Select(v => (ulong)v).ToArray(),
        ulong[] values => values,
        _ => [],
    };

    public DateTimeOffset? GetDateTime(string name) => CimDateTime.TryParse(this[name] as string);
}
