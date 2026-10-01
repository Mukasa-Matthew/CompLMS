using System.Security.Cryptography;
using System.Text.Json;
using LabMonitor.Core.Serialization;

namespace LabMonitor.Core.Inventory;

/// <summary>
/// "sha256:&lt;hex&gt;" over the canonical JSON of a profile. Profiles are sorted and
/// property order is fixed by declaration, so equal inventories give equal fingerprints.
/// </summary>
public static class InventoryFingerprint
{
    public const string Prefix = "sha256:";

    public static string Compute<T>(T profile)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(profile, AgentJson.Options);
        return Prefix + Convert.ToHexStringLower(SHA256.HashData(json));
    }
}
