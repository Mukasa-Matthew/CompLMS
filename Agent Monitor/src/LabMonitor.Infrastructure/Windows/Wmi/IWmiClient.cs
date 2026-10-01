namespace LabMonitor.Infrastructure.Windows.Wmi;

/// <summary>
/// Minimal WMI/CIM query abstraction so collectors can be unit-tested with canned records.
/// </summary>
public interface IWmiClient
{
    public const string DefaultNamespace = @"root\cimv2";
    public const string StorageNamespace = @"root\Microsoft\Windows\Storage";

    /// <summary>Runs a WQL query. Throws on failure; callers decide how to degrade.</summary>
    IReadOnlyList<WmiRecord> Query(string wql, string wmiNamespace = DefaultNamespace);
}

/// <summary>Used on non-Windows hosts (development/tests): every query reports "unsupported".</summary>
public sealed class UnsupportedWmiClient : IWmiClient
{
    public IReadOnlyList<WmiRecord> Query(string wql, string wmiNamespace = IWmiClient.DefaultNamespace) =>
        throw new PlatformNotSupportedException("WMI is only available on Windows.");
}
