using LabMonitor.Core.Collectors;
using LabMonitor.Core.Models;
using LabMonitor.Core.Services;
using LabMonitor.Infrastructure.Collectors;
using LabMonitor.Infrastructure.Windows.Registry;
using LabMonitor.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;

namespace LabMonitor.Tests.Collectors;

public class HardwareCollectorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Computer_collector_maps_wmi_and_sanitizes_placeholders()
    {
        var wmi = new FakeWmiClient()
            .Add("Win32_ComputerSystem", Rec.Of(
                ("Manufacturer", "Dell Inc."), ("Model", "OptiPlex 7090"), ("SystemFamily", "OptiPlex"),
                ("SystemType", "x64-based PC"), ("Domain", "SCHOOL.LOCAL"), ("PartOfDomain", true)))
            .Add("Win32_BIOS", Rec.Of(
                ("Manufacturer", "Dell Inc."), ("SerialNumber", "  7B5RN32 "), ("SMBIOSBIOSVersion", "1.19.0"),
                ("ReleaseDate", "20230512000000.000000+000")))
            .Add("Win32_ComputerSystemProduct", Rec.Of(("UUID", "4C4C4544-0042-3510-8052-B7C04F4E3732"), ("Vendor", "Dell Inc.")));
        var context = new CollectionContext();

        var info = await new ComputerCollector(wmi).CollectAsync(context, Ct);

        Assert.Equal("Dell Inc.", info.Manufacturer);
        Assert.Equal("OptiPlex 7090", info.Model);
        Assert.Equal("7B5RN32", info.SerialNumber);
        Assert.Equal("SCHOOL.LOCAL", info.DomainOrWorkgroup);
        Assert.Equal(new DateTimeOffset(2023, 5, 12, 0, 0, 0, TimeSpan.Zero), info.BiosReleaseDate);
        Assert.Equal(Environment.MachineName, info.Hostname);
        Assert.Empty(context.Issues);
    }

    [Fact]
    public async Task Computer_collector_reports_placeholder_serial_as_unavailable_and_survives_bios_failure()
    {
        var wmi = new FakeWmiClient()
            .Add("Win32_ComputerSystem", Rec.Of(("Manufacturer", "To Be Filled By O.E.M."), ("Model", "System Product Name"), ("PartOfDomain", false), ("Workgroup", "LAB1")))
            .Fail("Win32_BIOS")
            .Add("Win32_ComputerSystemProduct", Rec.Of(("UUID", "FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF"), ("IdentifyingNumber", "Default string")));
        var context = new CollectionContext();

        var info = await new ComputerCollector(wmi).CollectAsync(context, Ct);

        Assert.Null(info.Manufacturer);
        Assert.Null(info.Model);
        Assert.Null(info.SerialNumber);
        Assert.Null(info.SystemUuid);
        Assert.Equal("LAB1", info.DomainOrWorkgroup);
        Assert.Single(context.Issues);
    }

    [Fact]
    public async Task Operating_system_collector_prefers_wmi_caption_and_reads_display_version_and_ubr()
    {
        var wmi = new FakeWmiClient().Add("Win32_OperatingSystem", Rec.Of(
            ("Caption", "Microsoft Windows 11 Education"), ("Version", "10.0.22631"), ("BuildNumber", "22631"),
            ("InstallDate", "20240115093000.000000+180"), ("LastBootUpTime", "20261001070000.000000+180")));
        var registry = new FakeRegistryReader().AddKey(
            RegistryRoot.LocalMachine, RegistryViewKind.Registry64, OperatingSystemCollector.CurrentVersionKey,
            Rec.Of(("ProductName", "Windows 10 Education"), ("DisplayVersion", "23H2"), ("UBR", 4317), ("EditionID", "Education")));

        var info = await new OperatingSystemCollector(wmi, registry, new FakeSystemMetrics(), TimeProvider.System)
            .CollectAsync(new CollectionContext(), Ct);

        Assert.Equal("Microsoft Windows 11 Education", info.Name);
        Assert.Equal("23H2", info.DisplayVersion);
        Assert.Equal(4317, info.UpdateBuildRevision);
        Assert.Equal("Education", info.Edition);
        Assert.Equal("22631", info.BuildNumber);
        Assert.Equal(new DateTimeOffset(2026, 10, 1, 4, 0, 0, TimeSpan.Zero), info.LastBootUtc);
        Assert.Equal(3 * 3600, info.UptimeSeconds);
    }

    [Fact]
    public async Task Processor_collector_aggregates_sockets_and_measures_utilization()
    {
        var wmi = new FakeWmiClient().Add("Win32_Processor",
            Rec.Of(("Name", "Intel(R) Xeon(R) Silver 4210"), ("Manufacturer", "GenuineIntel"), ("NumberOfCores", 10u), ("NumberOfLogicalProcessors", 20u), ("MaxClockSpeed", 2200u)),
            Rec.Of(("Name", "Intel(R) Xeon(R) Silver 4210"), ("Manufacturer", "GenuineIntel"), ("NumberOfCores", 10u), ("NumberOfLogicalProcessors", 20u), ("MaxClockSpeed", 2200u)));
        var metrics = new FakeSystemMetrics().EnqueueCpu(new CpuTimes(1000, 2000, 1000), new CpuTimes(1750, 3000, 1000));

        var info = await new ProcessorCollector(wmi, metrics, TimeProvider.System).CollectAsync(new CollectionContext(), Ct);

        Assert.Equal(2, info.SocketCount);
        Assert.Equal(20, info.PhysicalCores);
        Assert.Equal(40, info.LogicalProcessors);
        Assert.Equal(25.0, info.UtilizationPercent);
    }

    [Fact]
    public async Task Memory_collector_computes_usage_and_tolerates_module_failure()
    {
        var metrics = new FakeSystemMetrics { Memory = new MemoryStatus(16UL << 30, 4UL << 30) };
        var context = new CollectionContext();

        var info = await new MemoryCollector(new FakeWmiClient().Fail("Win32_PhysicalMemory"), metrics).CollectAsync(context, Ct);

        Assert.Equal(12UL << 30, info.UsedBytes);
        Assert.Equal(75.0, info.UsagePercent);
        Assert.Empty(info.Modules);
        Assert.Null(info.InstalledBytes);
        Assert.Single(context.Issues);
    }

    [Fact]
    public async Task Memory_collector_maps_modules()
    {
        var wmi = new FakeWmiClient().Add("Win32_PhysicalMemory",
            Rec.Of(("DeviceLocator", "DIMM1"), ("Capacity", 8UL << 30), ("Manufacturer", "80CE000080CE"), ("PartNumber", "M378A1K43EB2-CWE  "), ("Speed", 3200u), ("SMBIOSMemoryType", 26u)),
            Rec.Of(("DeviceLocator", "DIMM2"), ("Capacity", 8UL << 30), ("Manufacturer", "Kingston"), ("PartNumber", "KVR32N22S8/8"), ("Speed", 0u), ("SMBIOSMemoryType", 26u)));

        var info = await new MemoryCollector(wmi, new FakeSystemMetrics()).CollectAsync(new CollectionContext(), Ct);

        Assert.Equal(16UL << 30, info.InstalledBytes);
        Assert.Equal("Samsung", info.Modules[0].Manufacturer);
        Assert.Equal("M378A1K43EB2-CWE", info.Modules[0].PartNumber);
        Assert.Equal("DDR4", info.Modules[0].MemoryType);
        Assert.Null(info.Modules[1].SpeedMhz);
    }

    [Fact]
    public async Task Storage_collector_uses_storage_api_and_excludes_usb()
    {
        var wmi = new FakeWmiClient().Add("MSFT_PhysicalDisk",
            Rec.Of(("Model", "Samsung SSD 870 EVO 500GB"), ("SerialNumber", "S6PXNM0T123456"), ("Size", 500107862016UL), ("MediaType", (ushort)4), ("BusType", (ushort)11), ("HealthStatus", (ushort)0), ("OperationalStatus", new ushort[] { 2 })),
            Rec.Of(("Model", "SanDisk Ultra"), ("Size", 32000000000UL), ("MediaType", (ushort)0), ("BusType", (ushort)7), ("HealthStatus", (ushort)0)));
        var volumes = new FakeVolumeProvider(new VolumeInfo { Name = "C:\\", TotalBytes = 100, FreeBytes = 40, UsedBytes = 60, UsagePercent = 60 });

        var info = await new StorageCollector(wmi, volumes).CollectAsync(new CollectionContext(), Ct);

        var disk = Assert.Single(info.PhysicalDisks);
        Assert.Equal("SSD", disk.MediaType);
        Assert.Equal("SATA", disk.BusType);
        Assert.Equal("Healthy", disk.HealthStatus);
        Assert.Equal("OK", disk.OperationalStatus);
        Assert.Single(info.Volumes);
    }

    [Fact]
    public async Task Storage_collector_falls_back_to_win32_diskdrive_without_inventing_media_type()
    {
        var wmi = new FakeWmiClient()
            .Fail("MSFT_PhysicalDisk", "Invalid namespace")
            .Add("Win32_DiskDrive", Rec.Of(("Model", "ST1000DM010"), ("SerialNumber", "Z9A1B2C3"), ("Size", 1000202273280UL), ("InterfaceType", "IDE"), ("Status", "Pred Fail")));
        var context = new CollectionContext();

        var info = await new StorageCollector(wmi, new FakeVolumeProvider()).CollectAsync(context, Ct);

        var disk = Assert.Single(info.PhysicalDisks);
        Assert.Null(disk.MediaType);
        Assert.Equal("Warning", disk.HealthStatus);
        Assert.Equal("Win32_DiskDrive", disk.Source);
        Assert.Single(context.Issues);
    }

    [Fact]
    public async Task Hardware_service_isolates_a_throwing_collector()
    {
        var service = new HardwareInventoryService(
            new ThrowingCollector<ComputerInfo>(),
            new OperatingSystemCollector(new FakeWmiClient(), new FakeRegistryReader(), new FakeSystemMetrics(), TimeProvider.System),
            new ProcessorCollector(new FakeWmiClient(), new FakeSystemMetrics(), TimeProvider.System),
            new MemoryCollector(new FakeWmiClient(), new FakeSystemMetrics()),
            new StorageCollector(new FakeWmiClient(), new FakeVolumeProvider()),
            new NetworkCollector(),
            TimeProvider.System,
            NullLogger<HardwareInventoryService>.Instance);

        var result = await service.CollectAsync(Ct);

        Assert.Null(result.Inventory.Computer);
        Assert.NotNull(result.Inventory.OperatingSystem);
        Assert.NotNull(result.Inventory.Memory);
        Assert.Contains(result.Issues, i => i.Component == "throwing");
    }

    private sealed class ThrowingCollector<T> : ICollector<T>
        where T : class
    {
        public string Component => "throwing";

        public Task<T> CollectAsync(CollectionContext context, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("boom");
    }
}
