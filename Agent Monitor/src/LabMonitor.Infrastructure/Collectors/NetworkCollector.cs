using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using LabMonitor.Core.Collectors;
using LabMonitor.Core.Models;
using LabMonitor.Core.Normalization;

namespace LabMonitor.Infrastructure.Collectors;

/// <summary>
/// Source: System.Net.NetworkInformation (GetAdaptersAddresses underneath; no WMI).
/// Loopback, tunnel, not-present and NDIS filter pseudo-interfaces are skipped; virtual adapters are kept but
/// flagged and only chosen as primary if no physical adapter qualifies.
/// </summary>
public sealed class NetworkCollector : ICollector<NetworkInfo>
{
    // Windows' deprecated site-local DNS placeholders, present on adapters without IPv6 DNS.
    private static readonly HashSet<string> PlaceholderDns = ["fec0:0:0:ffff::1", "fec0:0:0:ffff::2", "fec0:0:0:ffff::3"];

    public string Component => "network";

    public Task<NetworkInfo> CollectAsync(CollectionContext context, CancellationToken cancellationToken)
    {
        var adapters = new List<NetworkAdapterInfo>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
            {
                continue;
            }

            try
            {
                adapters.Add(Map(nic));
            }
            catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException or InvalidOperationException)
            {
                context.ReportIssue(Component, $"Adapter '{TextNormalizer.ForLog(nic.Name, 64)}': {ex.Message}");
            }
        }

        var realAdapters = NetworkClassifier.ExcludePseudoAdapters(adapters);
        return Task.FromResult(new NetworkInfo { Adapters = NetworkClassifier.MarkPrimary(realAdapters) });
    }

    private static NetworkAdapterInfo Map(NetworkInterface nic)
    {
        var properties = nic.GetIPProperties();
        var unicast = properties.UnicastAddresses;

        return new NetworkAdapterInfo
        {
            Name = TextNormalizer.Clean(nic.Name, 128) ?? nic.Id,
            Description = TextNormalizer.Clean(nic.Description, 256),
            InterfaceType = nic.NetworkInterfaceType.ToString(),
            Status = nic.OperationalStatus.ToString(),
            MacAddress = FormatMac(nic.GetPhysicalAddress()),
            SpeedMbps = NetworkClassifier.SpeedMbps(nic.Speed),
            IsVirtual = NetworkClassifier.IsVirtual(nic.Name, nic.Description),
            DhcpEnabled = TryGetDhcp(properties),
            IPv4Addresses = unicast
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => new IpAddressInfo(a.Address.ToString(), a.PrefixLength))
                .ToArray(),
            IPv6Addresses = unicast
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetworkV6 && !a.Address.IsIPv6LinkLocal)
                .Select(a => new IpAddressInfo(a.Address.ToString(), a.PrefixLength))
                .ToArray(),
            Gateways = properties.GatewayAddresses
                .Select(g => g.Address)
                .Where(a => !a.Equals(IPAddress.Any) && !a.Equals(IPAddress.IPv6Any))
                .Select(a => a.ToString())
                .Distinct()
                .ToArray(),
            DnsServers = properties.DnsAddresses
                .Select(a => a.ToString())
                .Where(a => !PlaceholderDns.Contains(a))
                .Distinct()
                .ToArray(),
        };
    }

    private static bool? TryGetDhcp(IPInterfaceProperties properties)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            return properties.GetIPv4Properties()?.IsDhcpEnabled;
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    internal static string? FormatMac(PhysicalAddress? address)
    {
        var bytes = address?.GetAddressBytes();
        if (bytes is null || bytes.Length == 0 || bytes.All(b => b == 0))
        {
            return null;
        }

        return string.Join(':', bytes.Select(b => b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)));
    }
}
