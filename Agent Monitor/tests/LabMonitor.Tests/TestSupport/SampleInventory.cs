using LabMonitor.Core.Models;

namespace LabMonitor.Tests.TestSupport;

/// <summary>Realistic lab PC inventory for change-detection tests.</summary>
internal static class SampleInventory
{
    public const ulong GiB = 1024UL * 1024 * 1024;

    public static HardwareInventory HardwareWith(ulong ramGiB = 16) => new()
    {
        Computer = new ComputerInfo
        {
            Hostname = "LAB1-PC-017",
            DomainOrWorkgroup = "school.local",
            PartOfDomain = true,
            Manufacturer = "Dell Inc.",
            Model = "OptiPlex 7090",
            SerialNumber = "7B5RN32",
            SystemUuid = "4C4C4544-0042-3510-8052-B7C04F4E3732",
            BiosVersion = "1.20.0",
            Architecture = "x64",
        },
        OperatingSystem = new OperatingSystemInfo
        {
            Name = "Microsoft Windows 11 Education",
            Edition = "Education",
            Version = "10.0.22631",
            DisplayVersion = "23H2",
            BuildNumber = "22631",
            UpdateBuildRevision = 4317,
            Architecture = "x64",
            LastBootUtc = DateTimeOffset.UtcNow.AddHours(-3),
            UptimeSeconds = 10_800,
        },
        Processor = new ProcessorInfo { Name = "Intel(R) Core(TM) i5-10500 CPU @ 3.10GHz", SocketCount = 1, PhysicalCores = 6, LogicalProcessors = 12, UtilizationPercent = 7.5 },
        Memory = new MemoryInfo
        {
            TotalBytes = (ramGiB * GiB) - (300UL * 1024 * 1024),
            AvailableBytes = 8 * GiB,
            UsagePercent = 50,
            InstalledBytes = ramGiB * GiB,
            Modules = ramGiB >= 16
                ? [Module("DIMM 1", ramGiB / 2, "S1"), Module("DIMM 2", ramGiB / 2, "S2")]
                : [Module("DIMM 1", ramGiB, "S1")],
        },
        Storage = new StorageInfo
        {
            Volumes = [new VolumeInfo { Name = "C:\\", Label = "OS", FileSystem = "NTFS", TotalBytes = 475 * GiB, FreeBytes = 200 * GiB, UsedBytes = 275 * GiB, UsagePercent = 57.9 }],
            PhysicalDisks = [new PhysicalDiskInfo { Model = "Samsung SSD 870 EVO 500GB", SerialNumber = "S5Y1NX0T123456", SizeBytes = 500_107_862_016, MediaType = "SSD", BusType = "SATA", HealthStatus = "Healthy", Source = "MSFT_PhysicalDisk" }],
        },
        Network = new NetworkInfo
        {
            Adapters =
            [
                new NetworkAdapterInfo
                {
                    Name = "Ethernet", Description = "Intel(R) Ethernet Connection (11) I219-LM", InterfaceType = "Ethernet", Status = "Up",
                    MacAddress = "AA:BB:CC:00:11:22", SpeedMbps = 1000, IsPrimary = true, DhcpEnabled = true,
                    IPv4Addresses = [new IpAddressInfo("10.10.1.17", 24)], Gateways = ["10.10.1.1"], DnsServers = ["10.10.0.10"],
                },
                new NetworkAdapterInfo { Name = "vEthernet (Default Switch)", Description = "Hyper-V Virtual Ethernet Adapter", InterfaceType = "Ethernet", Status = "Up", IsVirtual = true },
            ],
        },
    };

    public static SoftwareInventory SoftwareWith(params (string Name, string Version)[] machineApps) => new()
    {
        Applications = [.. machineApps.Select(a => App(a.Name, a.Version))],
    };

    public static InstalledApplication App(string name, string version, InstallScope scope = InstallScope.Machine, SoftwareArchitecture arch = SoftwareArchitecture.X64) => new()
    {
        Name = name,
        Version = version,
        Publisher = "Publisher of " + name,
        UninstallKey = name.Replace(' ', '_'),
        Scope = scope,
        Architecture = arch,
    };

    private static MemoryModuleInfo Module(string slot, ulong sizeGiB, string serial) => new()
    {
        Slot = slot,
        CapacityBytes = sizeGiB * GiB,
        Manufacturer = "Samsung",
        PartNumber = "M378A1K43EB2-CWE",
        SerialNumber = serial,
        SpeedMhz = 3200,
    };
}
