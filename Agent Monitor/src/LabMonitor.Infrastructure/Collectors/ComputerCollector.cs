using System.Runtime.InteropServices;
using LabMonitor.Core.Collectors;
using LabMonitor.Core.Models;
using LabMonitor.Core.Normalization;
using LabMonitor.Infrastructure.Windows.Wmi;

namespace LabMonitor.Infrastructure.Collectors;

/// <summary>
/// Sources: Win32_ComputerSystem, Win32_BIOS, Win32_ComputerSystemProduct.
/// Each query is independent so one failing WMI class does not hide the others.
/// </summary>
public sealed class ComputerCollector(IWmiClient wmi) : ICollector<ComputerInfo>
{
    public string Component => "computer";

    public Task<ComputerInfo> CollectAsync(CollectionContext context, CancellationToken cancellationToken)
    {
        var system = QueryFirst(context, "SELECT Manufacturer, Model, SystemFamily, SystemType, Domain, PartOfDomain, Workgroup FROM Win32_ComputerSystem");
        var bios = QueryFirst(context, "SELECT Manufacturer, SerialNumber, SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS");
        var product = QueryFirst(context, "SELECT UUID, IdentifyingNumber, Vendor FROM Win32_ComputerSystemProduct");

        var partOfDomain = system?.GetBoolean("PartOfDomain");
        var info = new ComputerInfo
        {
            Hostname = Environment.MachineName,
            PartOfDomain = partOfDomain,
            DomainOrWorkgroup = partOfDomain == false
                ? system?.GetString("Workgroup") ?? system?.GetString("Domain")
                : system?.GetString("Domain"),
            Manufacturer = HardwareValueSanitizer.Clean(system?.GetString("Manufacturer"))
                           ?? HardwareValueSanitizer.Clean(product?.GetString("Vendor")),
            Model = HardwareValueSanitizer.Clean(system?.GetString("Model")),
            SystemFamily = HardwareValueSanitizer.Clean(system?.GetString("SystemFamily")),
            SerialNumber = HardwareValueSanitizer.Clean(bios?.GetString("SerialNumber"))
                           ?? HardwareValueSanitizer.Clean(product?.GetString("IdentifyingNumber")),
            SystemUuid = HardwareValueSanitizer.CleanUuid(product?.GetString("UUID")),
            BiosManufacturer = HardwareValueSanitizer.Clean(bios?.GetString("Manufacturer")),
            BiosVersion = HardwareValueSanitizer.Clean(bios?.GetString("SMBIOSBIOSVersion")),
            BiosReleaseDate = bios?.GetDateTime("ReleaseDate"),
            Architecture = Architectures.Format(RuntimeInformation.OSArchitecture),
            SystemType = system?.GetString("SystemType"),
        };

        return Task.FromResult(info);
    }

    private WmiRecord? QueryFirst(CollectionContext context, string wql)
    {
        try
        {
            return wmi.Query(wql).FirstOrDefault();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            context.ReportIssue(Component, $"{wql.Split(" FROM ")[^1]}: {ex.Message}");
            return null;
        }
    }
}

internal static class Architectures
{
    public static string Format(Architecture architecture) => architecture switch
    {
        Architecture.X64 => "x64",
        Architecture.X86 => "x86",
        Architecture.Arm64 => "arm64",
        Architecture.Arm => "arm",
        _ => architecture.ToString().ToLowerInvariant(),
    };
}
