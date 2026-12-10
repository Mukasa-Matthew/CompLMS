using System.Runtime.Versioning;
using System.Security;
using Microsoft.Win32;

namespace LabMonitor.Infrastructure.Windows.Registry;

[SupportedOSPlatform("windows")]
public sealed class WindowsRegistryReader : IRegistryReader
{
    public IReadOnlyList<string> GetSubKeyNames(RegistryRoot root, RegistryViewKind view, string path)
    {
        try
        {
            using var key = Open(root, view, path);
            return key?.GetSubKeyNames() ?? [];
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return [];
        }
    }

    public IReadOnlyDictionary<string, object?>? GetValues(
        RegistryRoot root, RegistryViewKind view, string path, IReadOnlyCollection<string> valueNames)
    {
        try
        {
            using var key = Open(root, view, path);
            if (key is null)
            {
                return null;
            }

            var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in valueNames)
            {
                var value = key.GetValue(name);
                if (value is not null)
                {
                    values[name] = value;
                }
            }

            return values;
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    private static RegistryKey? Open(RegistryRoot root, RegistryViewKind view, string path)
    {
        var hive = root == RegistryRoot.Users ? RegistryHive.Users : RegistryHive.LocalMachine;
        var registryView = view switch
        {
            RegistryViewKind.Registry64 => RegistryView.Registry64,
            RegistryViewKind.Registry32 => RegistryView.Registry32,
            _ => RegistryView.Default,
        };

        if (string.IsNullOrEmpty(path))
        {
            return RegistryKey.OpenBaseKey(hive, registryView);
        }

        using var baseKey = RegistryKey.OpenBaseKey(hive, registryView);
        return baseKey.OpenSubKey(path, writable: false);
    }
}
