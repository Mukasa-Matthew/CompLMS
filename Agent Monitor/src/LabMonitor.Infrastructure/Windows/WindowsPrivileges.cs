using System.Runtime.Versioning;
using System.Security.Principal;

namespace LabMonitor.Infrastructure.Windows;

[SupportedOSPlatform("windows")]
internal static class WindowsPrivileges
{
    /// <summary>True when running as LocalSystem or in an elevated administrator token.</summary>
    public static bool IsSystemOrElevatedAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.IsSystem)
        {
            return true;
        }

        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }
}
