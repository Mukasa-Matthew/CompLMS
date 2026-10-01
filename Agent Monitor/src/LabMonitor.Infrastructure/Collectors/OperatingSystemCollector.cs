using System.Globalization;
using System.Runtime.InteropServices;
using LabMonitor.Core.Collectors;
using LabMonitor.Core.Models;
using LabMonitor.Core.Normalization;
using LabMonitor.Infrastructure.Windows.Registry;
using LabMonitor.Infrastructure.Windows.Wmi;

namespace LabMonitor.Infrastructure.Collectors;

/// <summary>
/// Sources: Win32_OperatingSystem (Caption, version, build, install/boot dates) and
/// HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion (DisplayVersion, UBR, EditionID).
/// The registry ProductName still says "Windows 10" on Windows 11, so WMI Caption is preferred.
/// </summary>
public sealed class OperatingSystemCollector(
    IWmiClient wmi,
    IRegistryReader registry,
    ISystemMetrics metrics,
    TimeProvider timeProvider) : ICollector<OperatingSystemInfo>
{
    internal const string CurrentVersionKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";

    private static readonly string[] RegistryValues =
        ["DisplayVersion", "ReleaseId", "UBR", "EditionID", "CurrentBuild", "ProductName", "InstallDate"];

    public string Component => "operatingSystem";

    public Task<OperatingSystemInfo> CollectAsync(CollectionContext context, CancellationToken cancellationToken)
    {
        WmiRecord? os = null;
        try
        {
            os = wmi.Query("SELECT Caption, Version, BuildNumber, InstallDate, LastBootUpTime FROM Win32_OperatingSystem").FirstOrDefault();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            context.ReportIssue(Component, $"Win32_OperatingSystem: {ex.Message}");
        }

        IReadOnlyDictionary<string, object?>? current = null;
        try
        {
            current = registry.GetValues(RegistryRoot.LocalMachine, RegistryViewKind.Registry64, CurrentVersionKey, RegistryValues);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            context.ReportIssue(Component, $"CurrentVersion registry: {ex.Message}");
        }

        var uptime = metrics.GetUptime();
        var lastBoot = os?.GetDateTime("LastBootUpTime") ?? timeProvider.GetUtcNow() - uptime;

        var info = new OperatingSystemInfo
        {
            Name = os?.GetString("Caption")
                   ?? TextNormalizer.Clean(Value(current, "ProductName"))
                   ?? RuntimeInformation.OSDescription,
            Edition = TextNormalizer.Clean(Value(current, "EditionID")),
            Version = os?.GetString("Version") ?? Environment.OSVersion.Version.ToString(3),
            DisplayVersion = TextNormalizer.Clean(Value(current, "DisplayVersion")) ?? TextNormalizer.Clean(Value(current, "ReleaseId")),
            BuildNumber = os?.GetString("BuildNumber") ?? TextNormalizer.Clean(Value(current, "CurrentBuild")),
            UpdateBuildRevision = Value(current, "UBR") is int ubr ? ubr : null,
            Architecture = Architectures.Format(RuntimeInformation.OSArchitecture),
            InstallDateUtc = os?.GetDateTime("InstallDate") ?? FromUnixSeconds(Value(current, "InstallDate")),
            LastBootUtc = lastBoot,
            UptimeSeconds = (long)uptime.TotalSeconds,
        };

        return Task.FromResult(info);
    }

    private static object? Value(IReadOnlyDictionary<string, object?>? values, string name) =>
        values is not null && values.TryGetValue(name, out var value) ? value : null;

    private static DateTimeOffset? FromUnixSeconds(object? value)
    {
        long? seconds = value switch
        {
            int i => (uint)i, // REG_DWORD is read as a signed int.
            long l => l,
            string s when long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null,
        };
        return seconds is > 0 ? DateTimeOffset.FromUnixTimeSeconds(seconds.Value) : null;
    }
}
