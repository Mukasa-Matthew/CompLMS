using LabMonitor.Core.Models;

namespace LabMonitor.Core.Collectors;

public static class NetworkClassifier
{
    private static readonly string[] VirtualMarkers =
    [
        "hyper-v", "vethernet", "vmware", "virtualbox", "virtual adapter", "virtual ethernet",
        "tap-windows", "tap adapter", "wintun", "wireguard", "openvpn", "zerotier", "tailscale",
        "wan miniport", "teredo", "isatap", "6to4", "pseudo-interface", "loopback", "npcap",
        "kernel debug", "wi-fi direct", "bluetooth", "docker", "wsl", "fortinet", "cisco anyconnect",
        "globalprotect", "pangp", "sonicwall", "juniper", "forticlient",
    ];

    /// <summary>Heuristic: hypervisor, VPN, tunnel, Bluetooth PAN and similar non-LAN adapters.</summary>
    public static bool IsVirtual(string? name, string? description)
    {
        var text = $"{name} {description}";
        return VirtualMarkers.Any(marker => text.Contains(marker, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Marks at most one adapter as primary. Preference: up, physical, has an IPv4 default
    /// gateway, has a routable IPv4 address; wired before wireless.
    /// </summary>
    public static IReadOnlyList<NetworkAdapterInfo> MarkPrimary(IReadOnlyList<NetworkAdapterInfo> adapters)
    {
        var best = adapters
            .Select((adapter, index) => (adapter, index, score: Score(adapter)))
            .Where(x => x.score > 0)
            .OrderByDescending(x => x.score)
            .ThenBy(x => x.index)
            .Select(x => (int?)x.index)
            .FirstOrDefault();

        return adapters
            .Select((adapter, index) => adapter with { IsPrimary = index == best })
            .ToArray();
    }

    private static int Score(NetworkAdapterInfo adapter)
    {
        if (!string.Equals(adapter.Status, "Up", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        var hasRoutableIpv4 = adapter.IPv4Addresses.Any(a => !a.Address.StartsWith("169.254.", StringComparison.Ordinal));
        if (!hasRoutableIpv4)
        {
            return 0;
        }

        var score = 1;
        if (adapter.Gateways.Any(g => g.Contains('.', StringComparison.Ordinal)))
        {
            score += 100;
        }

        if (!adapter.IsVirtual)
        {
            score += 50;
        }

        if (adapter.InterfaceType.Contains("Ethernet", StringComparison.OrdinalIgnoreCase))
        {
            score += 10;
        }
        else if (adapter.InterfaceType.Contains("Wireless", StringComparison.OrdinalIgnoreCase))
        {
            score += 5;
        }

        return score;
    }
}
