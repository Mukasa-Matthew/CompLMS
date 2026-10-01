using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using LabMonitor.Core.Configuration;
using LabMonitor.Infrastructure.Windows;

namespace LabMonitor.Infrastructure.Security;

/// <summary>
/// Creates the agent data directories and, on Windows, restricts the root to
/// SYSTEM and Administrators so standard lab users cannot read or tamper with
/// identity, queue or (future) credential files.
/// </summary>
public static class DataDirectoryInitializer
{
    /// <returns>A short human-readable description of the hardening outcome.</returns>
    public static string Initialize(AgentPaths paths, bool hardenPermissions)
    {
        ArgumentNullException.ThrowIfNull(paths);

        foreach (var directory in paths.AllDirectories)
        {
            Directory.CreateDirectory(directory);
        }

        if (!hardenPermissions)
        {
            return "skipped (development)";
        }

        if (!OperatingSystem.IsWindows())
        {
            return "skipped (not Windows)";
        }

        if (!WindowsPrivileges.IsSystemOrElevatedAdministrator())
        {
            return "skipped (not elevated; existing permissions kept)";
        }

        HardenWindowsDirectory(paths.DataDirectory);
        return "applied (SYSTEM + Administrators only)";
    }

    [SupportedOSPlatform("windows")]
    private static void HardenWindowsDirectory(string directory)
    {
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));

        foreach (var sid in new[]
                 {
                     new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                     new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                 })
        {
            security.AddAccessRule(new FileSystemAccessRule(
                sid, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        }

        if (TryGetServiceSid() is { } serviceSid)
        {
            security.AddAccessRule(new FileSystemAccessRule(
                serviceSid, FileSystemRights.Modify, inherit, PropagationFlags.None, AccessControlType.Allow));
        }

        new DirectoryInfo(directory).SetAccessControl(security);
    }

    /// <summary>
    /// SID of the per-service virtual account (NT SERVICE\LabMonitorAgent), used when the
    /// service is configured for least privilege instead of LocalSystem. Null when the
    /// service is not installed.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static SecurityIdentifier? TryGetServiceSid()
    {
        try
        {
            return (SecurityIdentifier)new NTAccount("NT SERVICE", AgentServiceInfo.ServiceName)
                .Translate(typeof(SecurityIdentifier));
        }
        catch (IdentityNotMappedException)
        {
            return null;
        }
    }
}
