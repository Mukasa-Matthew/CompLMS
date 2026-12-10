using System.Management;
using System.Runtime.Versioning;

namespace LabMonitor.Infrastructure.Windows.Wmi;

/// <summary>
/// System.Management-based WMI client. Queries should select only the properties needed;
/// results are copied into plain dictionaries and all COM objects are disposed promptly.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WmiClient : IWmiClient
{
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(30);

    public IReadOnlyList<WmiRecord> Query(string wql, string wmiNamespace = IWmiClient.DefaultNamespace)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(wql);

        var scope = new ManagementScope(wmiNamespace);
        var options = new System.Management.EnumerationOptions
        {
            Timeout = QueryTimeout,
            ReturnImmediately = true,
            Rewindable = false,
        };

        using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery(wql), options);
        using var results = searcher.Get();

        var records = new List<WmiRecord>();
        foreach (var item in results)
        {
            using (item)
            {
                var properties = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (var property in item.Properties)
                {
                    properties[property.Name] = property.Value;
                }

                records.Add(new WmiRecord(properties));
            }
        }

        return records;
    }
}
