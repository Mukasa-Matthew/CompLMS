using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using LabMonitor.Core.Collectors;
using LabMonitor.Core.Configuration;
using LabMonitor.Core.Models;
using LabMonitor.Core.Software;
using LabMonitor.Infrastructure.Windows.Registry;
using Microsoft.Extensions.Options;

namespace LabMonitor.Infrastructure.Collectors;

/// <summary>
/// Reads the Uninstall registry keys (the data behind "Apps &amp; features"):
/// HKLM 64-bit and 32-bit views for machine-wide software and, optionally, the
/// Uninstall key of each loaded user hive. Win32_Product is deliberately not used:
/// it is slow and triggers MSI consistency checks/repairs.
/// </summary>
public sealed partial class InstalledSoftwareCollector(
    IRegistryReader registry,
    IOptions<AgentOptions> options,
    SystemArchitectureInfo architecture) : ICollector<SoftwareInventory>
{
    internal const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    public string Component => "software";

    public Task<SoftwareInventory> CollectAsync(CollectionContext context, CancellationToken cancellationToken)
    {
        var raw = new List<RawUninstallEntry>();

        if (architecture.Is64BitOperatingSystem)
        {
            var native = architecture.IsArm64 ? SoftwareArchitecture.Arm64 : SoftwareArchitecture.X64;
            ReadKey(raw, RegistryRoot.LocalMachine, RegistryViewKind.Registry64, UninstallPath, InstallScope.Machine, native, cancellationToken);
            ReadKey(raw, RegistryRoot.LocalMachine, RegistryViewKind.Registry32, UninstallPath, InstallScope.Machine, SoftwareArchitecture.X86, cancellationToken);
        }
        else
        {
            ReadKey(raw, RegistryRoot.LocalMachine, RegistryViewKind.Default, UninstallPath, InstallScope.Machine, SoftwareArchitecture.X86, cancellationToken);
        }

        if (options.Value.Software?.IncludePerUserInstalls == true)
        {
            foreach (var sid in registry.GetSubKeyNames(RegistryRoot.Users, RegistryViewKind.Default, string.Empty))
            {
                // Only real loaded user profiles; skip service accounts and *_Classes hives.
                if (UserSid().IsMatch(sid))
                {
                    ReadKey(raw, RegistryRoot.Users, RegistryViewKind.Default, $@"{sid}\{UninstallPath}", InstallScope.User, null, cancellationToken);
                }
            }
        }

        var applications = SoftwareNormalizer.Normalize(raw);
        if (raw.Count == 0)
        {
            context.ReportIssue(Component, "No Uninstall registry entries could be read.");
        }

        return Task.FromResult(new SoftwareInventory { Applications = applications });
    }

    private void ReadKey(
        List<RawUninstallEntry> sink,
        RegistryRoot root,
        RegistryViewKind view,
        string path,
        InstallScope scope,
        SoftwareArchitecture? arch,
        CancellationToken cancellationToken)
    {
        foreach (var keyName in registry.GetSubKeyNames(root, view, path))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var values = registry.GetValues(root, view, $@"{path}\{keyName}", SoftwareNormalizer.ValueNames);
            if (values is not null)
            {
                sink.Add(new RawUninstallEntry(keyName, scope, arch, values));
            }
        }
    }

    [GeneratedRegex(@"^S-1-5-21-\d+-\d+-\d+-\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex UserSid();
}

/// <summary>OS bitness, injectable for tests.</summary>
public sealed record SystemArchitectureInfo(bool Is64BitOperatingSystem, bool IsArm64)
{
    public static SystemArchitectureInfo Current { get; } = new(
        Environment.Is64BitOperatingSystem,
        RuntimeInformation.OSArchitecture == Architecture.Arm64);
}
