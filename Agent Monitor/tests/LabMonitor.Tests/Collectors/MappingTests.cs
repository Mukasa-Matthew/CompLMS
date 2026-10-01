using LabMonitor.Core.Collectors;
using LabMonitor.Core.Models;

namespace LabMonitor.Tests.Collectors;

public class MappingTests
{
    [Theory]
    [InlineData(1_000_000_000L, 1000L)]
    [InlineData(100_000_000L, 100L)]
    [InlineData(0L, null)]
    [InlineData(-1L, null)]
    [InlineData(4_294_967_295_000_000L, null)]
    public void Link_speed_sentinels_are_reported_as_unknown(long bitsPerSecond, long? expectedMbps) =>
        Assert.Equal(expectedMbps, NetworkClassifier.SpeedMbps(bitsPerSecond));

    [Fact]
    public void Adapter_ip_lists_use_clean_json_names()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(
            new NetworkAdapterInfo { Name = "Ethernet", InterfaceType = "Ethernet", Status = "Up" }, Core.Serialization.AgentJson.Options);

        Assert.Contains("\"ipv4Addresses\"", json, StringComparison.Ordinal);
        Assert.Contains("\"ipv6Addresses\"", json, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(3UL, "HDD")]
    [InlineData(4UL, "SSD")]
    [InlineData(0UL, null)]
    [InlineData(99UL, null)]
    public void Disk_media_type(ulong code, string? expected) => Assert.Equal(expected, HardwareMappings.DiskMediaType(code));

    [Theory]
    [InlineData(0UL, "Healthy")]
    [InlineData(1UL, "Warning")]
    [InlineData(2UL, "Unhealthy")]
    [InlineData(5UL, null)]
    public void Disk_health_unknown_is_not_invented(ulong code, string? expected) => Assert.Equal(expected, HardwareMappings.DiskHealth(code));

    [Fact]
    public void Cpu_utilization_from_system_times()
    {
        // 1000 ticks elapsed (kernel 800 incl. idle 600, user 200) => busy 400 => 40%.
        var previous = new CpuTimes(10_000, 20_000, 5_000);
        var current = new CpuTimes(10_600, 20_800, 5_200);

        Assert.Equal(40.0, UsageMath.CpuUtilization(previous, current));
    }

    [Fact]
    public void Cpu_utilization_rejects_counter_reset() =>
        Assert.Null(UsageMath.CpuUtilization(new CpuTimes(100, 100, 100), new CpuTimes(50, 200, 200)));

    [Fact]
    public void Percent_handles_zero_total() => Assert.Null(UsageMath.Percent(5, 0));

    [Theory]
    [InlineData("vEthernet (Default Switch)", "Hyper-V Virtual Ethernet Adapter", true)]
    [InlineData("Ethernet 2", "TAP-Windows Adapter V9", true)]
    [InlineData("Ethernet", "Intel(R) Ethernet Connection (17) I219-LM", false)]
    [InlineData("Wi-Fi", "Intel(R) Wi-Fi 6 AX201 160MHz", false)]
    [InlineData("Bluetooth Network Connection", "Bluetooth Device (Personal Area Network)", true)]
    public void Virtual_adapter_heuristic(string name, string description, bool expected) =>
        Assert.Equal(expected, NetworkClassifier.IsVirtual(name, description));

    [Fact]
    public void Primary_adapter_prefers_physical_with_gateway_over_virtual_and_disconnected()
    {
        var adapters = new[]
        {
            Adapter("vEthernet", "Ethernet", "Up", virt: true, ip: "172.20.0.1", gateway: null),
            Adapter("Ethernet", "Ethernet", "Down", virt: false, ip: null, gateway: null),
            Adapter("VPN", "Ppp", "Up", virt: true, ip: "10.8.0.2", gateway: "10.8.0.1"),
            Adapter("Wi-Fi", "Wireless80211", "Up", virt: false, ip: "192.168.1.50", gateway: "192.168.1.1"),
        };

        var result = NetworkClassifier.MarkPrimary(adapters);

        Assert.Equal("Wi-Fi", Assert.Single(result, a => a.IsPrimary).Name);
    }

    [Fact]
    public void Apipa_only_adapter_is_never_primary()
    {
        var result = NetworkClassifier.MarkPrimary([Adapter("Ethernet", "Ethernet", "Up", virt: false, ip: "169.254.10.20", gateway: null)]);

        Assert.DoesNotContain(result, a => a.IsPrimary);
    }

    [Fact]
    public void Ndis_filter_bindings_and_not_present_interfaces_are_excluded()
    {
        const string Nic = "Intel(R) 82574L Gigabit Network Connection";
        const string Mac = "00:0C:29:7A:8B:22";
        var adapters = new[]
        {
            Device("Ethernet0", Nic, "Down", Mac),
            Device("Bluetooth Network Connection", "Bluetooth Device (Personal Area Network)", "Down", "4C:EB:BD:68:1A:F8"),
            Device("Ethernet0-WFP Native MAC Layer LightWeight Filter-0000", Nic + "-WFP Native MAC Layer LightWeight Filter-0000", "Down", Mac),
            Device("Ethernet0-QoS Packet Scheduler-0000", Nic + "-QoS Packet Scheduler-0000", "Down", Mac),
            Device("Ethernet0-WFP 802.3 MAC Layer LightWeight Filter-0000", Nic + "-WFP 802.3 MAC Layer LightWeight Filter-0000", "Down", Mac),
            Device("Ethernet (Kernel Debugger)", "Microsoft Kernel Debug Network Adapter", "NotPresent", null),
            Device("Local Area Connection* 6", "WAN Miniport (IP)", "NotPresent", null),
        };

        var result = NetworkClassifier.ExcludePseudoAdapters(adapters);

        Assert.Equal(["Ethernet0", "Bluetooth Network Connection"], result.Select(a => a.Name));
    }

    [Fact]
    public void Wan_miniports_and_their_mac_less_filter_bindings_are_excluded_when_up()
    {
        var adapters = new[]
        {
            Device("Ethernet0", "Intel(R) 82574L Gigabit Network Connection", "Down", "00:0C:29:7A:8B:22"),
            Device("Local Area Connection* 6-WFP Native MAC Layer LightWeight Filter-0000", "WAN Miniport (IP)-WFP Native MAC Layer LightWeight Filter-0000", "Up", null),
            Device("Local Area Connection* 6-QoS Packet Scheduler-0000", "WAN Miniport (IP)-QoS Packet Scheduler-0000", "Up", null),
            Device("Local Area Connection* 8-QoS Packet Scheduler-0000", "WAN Miniport (Network Monitor)-QoS Packet Scheduler-0000", "Up", null),
            Device("Local Area Connection* 6", "WAN Miniport (IP)", "Up", null),
            Device("Local Area Connection* 8", "WAN Miniport (Network Monitor)", "NotPresent", null),
            Device("Local Area Connection* 5", "WAN Miniport (PPPOE)", "Down", null),
        };

        var result = NetworkClassifier.ExcludePseudoAdapters(adapters);

        Assert.Equal("Ethernet0", Assert.Single(result).Name);
    }

    [Fact]
    public void Filter_binding_is_excluded_when_its_parent_is_not_present()
    {
        const string Nic = "Realtek PCIe GbE Family Controller";
        var adapters = new[]
        {
            Device("Ethernet", Nic, "NotPresent", "AA:BB:CC:00:00:01"),
            Device("Ethernet-QoS Packet Scheduler-0000", Nic + "-QoS Packet Scheduler-0000", "Up", "AA:BB:CC:00:00:01"),
            Device("Wi-Fi", "Intel(R) Wi-Fi 6 AX201 160MHz", "Up", "AA:BB:CC:00:00:02"),
        };

        Assert.Equal("Wi-Fi", Assert.Single(NetworkClassifier.ExcludePseudoAdapters(adapters)).Name);
    }

    [Fact]
    public void Adapter_with_instance_like_suffix_is_kept_without_matching_parent()
    {
        var adapters = new[]
        {
            Device("Ethernet", "Intel(R) Ethernet Connection I219-LM", "Up", "AA:BB:CC:00:00:01"),
            Device("Ethernet 2", "Realtek USB GbE Family Controller-0001", "Up", "AA:BB:CC:00:00:02"),
            Device("Ethernet 3", "Intel(R) Ethernet Connection I219-LM-Filter-0000", "Up", "AA:BB:CC:00:00:03"),
        };

        Assert.Equal(3, NetworkClassifier.ExcludePseudoAdapters(adapters).Count);
    }

    private static NetworkAdapterInfo Device(string name, string description, string status, string? mac) => new()
    {
        Name = name,
        Description = description,
        InterfaceType = "Ethernet",
        Status = status,
        MacAddress = mac,
    };

    private static NetworkAdapterInfo Adapter(string name, string type, string status, bool virt, string? ip, string? gateway) => new()
    {
        Name = name,
        InterfaceType = type,
        Status = status,
        IsVirtual = virt,
        IPv4Addresses = ip is null ? [] : [new IpAddressInfo(ip, 24)],
        Gateways = gateway is null ? [] : [gateway],
    };
}
