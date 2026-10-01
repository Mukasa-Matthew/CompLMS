using LabMonitor.Core.Models;

namespace LabMonitor.Core.Collectors;

public static class NetworkClassifier
{
    private static readonly string[] VirtualMarkers =
    [
        "hyper-v", "vethernet", "vmware", "vmnet", "virtualbox", "virtual adapter", "virtual ethernet",
        "tap-windows", "tap adapter", "wintun", "wireguard", "openvpn", "zerotier", "tailscale",
        "wan miniport", "teredo", "isatap", "6to4", "pseudo-interface", "loopback", "npcap",
        "kernel debug", "wi-fi direct", "bluetooth", "docker", "wsl", "fortinet", "cisco anyconnect",
        "globalprotect", "pangp", "sonicwall", "juniper", "forticlient",
    ];

    private const long MaxPlausibleMbps = 1_000_000;

    /// <summary>
    /// Link speed in Mbps, or null when unknown. Disconnected adapters report sentinel values
    /// (e.g. uint.MaxValue), which are not real speeds.
    /// </summary>
    public static long? SpeedMbps(long bitsPerSecond)
    {
        var mbps = bitsPerSecond / 1_000_000;
        return mbps is > 0 and <= MaxPlausibleMbps ? mbps : null;
    }

    /// <summary>Heuristic: hypervisor, VPN, tunnel, Bluetooth PAN and similar non-LAN adapters.</summary>
    public static bool IsVirtual(string? name, string? description)
    {
        var text = $"{name} {description}";
        return VirtualMarkers.Any(marker => text.Contains(marker, StringComparison.OrdinalIgnoreCase));
    }

    // Windows-internal pseudo adapters that never represent a usable network connection.
    private static readonly string[] SystemPseudoAdapterPrefixes =
    [
        "WAN Miniport", "Microsoft Kernel Debug Network Adapter",
    ];

    /// <summary>
    /// Removes entries that are not adapters: interfaces Windows reports as NotPresent,
    /// Windows-internal WAN miniports and the kernel debugger adapter (whose state flips
    /// between NotPresent and Up), and NDIS filter bindings such as
    /// "Intel(R) 82574L Gigabit Network Connection-QoS Packet Scheduler-0000", which repeat
    /// the parent adapter's MAC address (or lack of one).
    /// </summary>
    public static IReadOnlyList<NetworkAdapterInfo> ExcludePseudoAdapters(IReadOnlyList<NetworkAdapterInfo> adapters) =>
        adapters
            .Where(a => !string.Equals(a.Status, "NotPresent", StringComparison.OrdinalIgnoreCase))
            .Where(a => !IsSystemPseudoAdapter(a))
            .Where(a => !IsFilterBinding(a, adapters))
            .ToArray();

    private static bool IsSystemPseudoAdapter(NetworkAdapterInfo adapter) =>
        adapter.Description is { } description
        && SystemPseudoAdapterPrefixes.Any(prefix => description.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    // The parent may itself be NotPresent while its filter bindings are listed, so parents
    // are searched among all interfaces.
    private static bool IsFilterBinding(NetworkAdapterInfo candidate, IReadOnlyList<NetworkAdapterInfo> adapters)
    {
        var description = candidate.Description;
        if (description is null || !HasInstanceSuffix(description))
        {
            return false;
        }

        return adapters.Any(parent =>
            !ReferenceEquals(parent, candidate)
            && parent.Description is { Length: > 0 } parentDescription
            && string.Equals(parent.MacAddress, candidate.MacAddress, StringComparison.OrdinalIgnoreCase)
            && description.Length > parentDescription.Length + 1
            && description.StartsWith(parentDescription + "-", StringComparison.OrdinalIgnoreCase));
    }

    // Filter bindings end in "-NNNN", the filter instance number.
    private static bool HasInstanceSuffix(string description) =>
        description.Length > 5
        && description[^5] == '-'
        && description[^4..].All(char.IsAsciiDigit);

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
