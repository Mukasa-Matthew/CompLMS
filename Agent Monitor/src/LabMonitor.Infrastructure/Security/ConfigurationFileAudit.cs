using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace LabMonitor.Infrastructure.Security;

/// <summary>
/// Detects machine configuration files that non-administrators can modify. Such a file would
/// let a lab user redirect the agent to another server, so the agent warns loudly.
/// </summary>
public static class ConfigurationFileAudit
{
    /// <returns>Names of broad groups that can modify the file (empty when safe or not applicable).</returns>
    public static IReadOnlyList<string> FindUnsafeWriters(string path)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(path))
        {
            return [];
        }

        return FindUnsafeWritersWindows(path);
    }

    [SupportedOSPlatform("windows")]
    private static List<string> FindUnsafeWritersWindows(string path)
    {
        const FileSystemRights WriteRights =
            FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteAttributes |
            FileSystemRights.WriteExtendedAttributes | FileSystemRights.Delete | FileSystemRights.ChangePermissions |
            FileSystemRights.TakeOwnership;

        var broad = new[]
        {
            new SecurityIdentifier(WellKnownSidType.WorldSid, null),
            new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
            new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            new SecurityIdentifier(WellKnownSidType.InteractiveSid, null),
        };

        var security = new FileInfo(path).GetAccessControl();
        var unsafeWriters = new List<string>();

        if (security.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner && !IsTrusted(owner))
        {
            unsafeWriters.Add("owner " + Name(owner));
        }

        foreach (FileSystemAccessRule rule in security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType == AccessControlType.Allow
                && (rule.FileSystemRights & WriteRights) != 0
                && rule.IdentityReference is SecurityIdentifier sid
                && broad.Contains(sid))
            {
                unsafeWriters.Add(Name(sid));
            }
        }

        return [.. unsafeWriters.Distinct()];
    }

    [SupportedOSPlatform("windows")]
    private static bool IsTrusted(SecurityIdentifier sid) =>
        sid.IsWellKnown(WellKnownSidType.LocalSystemSid) || sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid);

    [SupportedOSPlatform("windows")]
    private static string Name(SecurityIdentifier sid)
    {
        try
        {
            return sid.Translate(typeof(NTAccount)).Value;
        }
        catch (IdentityNotMappedException)
        {
            return sid.Value;
        }
    }
}
