using LabMonitor.Core.Inventory;
using LabMonitor.Core.Models;
using LabMonitor.Tests.TestSupport;
using static LabMonitor.Tests.TestSupport.SampleInventory;

namespace LabMonitor.Tests.Inventory;

public class InventoryDifferTests
{
    [Theory]
    [InlineData(0UL, "0 B")]
    [InlineData(1536UL, "1.5 KB")]
    [InlineData(17_179_869_184UL, "16 GB")]
    [InlineData(500_107_862_016UL, "465.8 GB")]
    [InlineData(2_199_023_255_552UL, "2 TB")]
    public void Byte_sizes_are_formatted_like_windows(ulong bytes, string expected)
    {
        Assert.Equal(expected, ByteSize.Format(bytes));
    }

    [Fact]
    public void Fingerprint_ignores_volatile_values()
    {
        var before = HardwareWith();
        var after = before with
        {
            OperatingSystem = before.OperatingSystem! with { UptimeSeconds = 99_999, LastBootUtc = DateTimeOffset.UtcNow },
            Processor = before.Processor! with { UtilizationPercent = 93 },
            Memory = before.Memory! with { AvailableBytes = 1 * GiB, UsagePercent = 95, TotalBytes = before.Memory.TotalBytes - (16UL * 1024 * 1024) },
            Storage = before.Storage! with { Volumes = [before.Storage.Volumes[0] with { FreeBytes = 3 * GiB, UsagePercent = 99 }] },
            Network = before.Network! with
            {
                Adapters = [before.Network.Adapters[0] with { IPv4Addresses = [new IpAddressInfo("10.10.1.99", 24)], Status = "Down", SpeedMbps = 100 }],
            },
        };

        Assert.Equal(Fp(before), Fp(after));
    }

    [Fact]
    public void Fingerprint_does_not_depend_on_collection_order()
    {
        var a = SoftwareWith(("Google Chrome", "129.0"), ("7-Zip 24.08 (x64)", "24.08"), ("Cisco Packet Tracer", "8.2.2"));
        var b = SoftwareWith(("Cisco Packet Tracer", "8.2.2"), ("Google Chrome", "129.0"), ("7-Zip 24.08 (x64)", "24.08"));

        Assert.Equal(InventoryFingerprint.Compute(InventoryProjection.ToProfile(a)), InventoryFingerprint.Compute(InventoryProjection.ToProfile(b)));
        Assert.StartsWith("sha256:", InventoryFingerprint.Compute(InventoryProjection.ToProfile(a)));
    }

    [Fact]
    public void Fingerprint_changes_when_hardware_changes()
    {
        Assert.NotEqual(Fp(HardwareWith(16)), Fp(HardwareWith(8)));
    }

    [Fact]
    public void Per_user_installs_do_not_affect_software_fingerprint_or_changes()
    {
        var before = SoftwareWith(("Google Chrome", "129.0"));
        var after = before with { Applications = [.. before.Applications, App("Spotify", "1.2", InstallScope.User)] };

        var p = InventoryProjection.ToProfile(before);
        var c = InventoryProjection.ToProfile(after);

        Assert.Equal(InventoryFingerprint.Compute(p), InventoryFingerprint.Compute(c));
        Assert.Empty(InventoryDiffer.Compare(p, c));
    }

    [Fact]
    public void Software_install_removal_and_update_are_described_plainly()
    {
        var before = InventoryProjection.ToProfile(SoftwareWith(("Cisco Packet Tracer", "8.2.1"), ("Google Chrome", "128.0"), ("Python 3.12.6 (64-bit)", "3.12.6")));
        var after = InventoryProjection.ToProfile(SoftwareWith(("Visual Studio Code", "1.94.0"), ("Google Chrome", "129.0.6668.90"), ("Python 3.12.6 (64-bit)", "3.12.6")));

        var changes = InventoryDiffer.Compare(before, after);

        Assert.Equal(
            ["Cisco Packet Tracer removed", "Google Chrome version changed from 128.0 to 129.0.6668.90", "Visual Studio Code installed"],
            changes.Select(c => c.Summary).Order());
        var install = changes.Single(c => c.ChangeType == ChangeType.Added);
        Assert.Equal(ChangeCategory.Software, install.Category);
        Assert.Equal("Visual Studio Code", install.Subject);
        Assert.Equal("1.94.0", install.CurrentValue);
    }

    [Fact]
    public void Side_by_side_versions_are_compared_as_sets()
    {
        var before = InventoryProjection.ToProfile(SoftwareWith(("Java Runtime", "8.0.401"), ("Java Runtime", "17.0.12")));
        var after = InventoryProjection.ToProfile(SoftwareWith(("Java Runtime", "17.0.12"), ("Java Runtime", "21.0.4")));

        var changes = InventoryDiffer.Compare(before, after);

        Assert.Equal(2, changes.Count);
        Assert.Contains(changes, c => c is { ChangeType: ChangeType.Removed, PreviousValue: "8.0.401" });
        Assert.Contains(changes, c => c is { ChangeType: ChangeType.Added, CurrentValue: "21.0.4" });
    }

    [Fact]
    public void Same_app_for_two_architectures_is_tracked_separately()
    {
        var before = InventoryProjection.ToProfile(new SoftwareInventory { Applications = [App("Visual C++ Runtime", "14.40", arch: SoftwareArchitecture.X64)] });
        var after = InventoryProjection.ToProfile(new SoftwareInventory
        {
            Applications = [App("Visual C++ Runtime", "14.40", arch: SoftwareArchitecture.X64), App("Visual C++ Runtime", "14.40", arch: SoftwareArchitecture.X86)],
        });

        var change = Assert.Single(InventoryDiffer.Compare(before, after));
        Assert.Equal("Visual C++ Runtime installed", change.Summary);
    }

    [Fact]
    public void Name_case_differences_are_not_changes()
    {
        var before = InventoryProjection.ToProfile(SoftwareWith(("Mozilla Firefox", "131.0")));
        var after = InventoryProjection.ToProfile(SoftwareWith(("MOZILLA FIREFOX", "131.0")));

        Assert.Empty(InventoryDiffer.Compare(before, after));
    }

    [Fact]
    public void Ram_change_is_reported_in_gigabytes()
    {
        var changes = Diff(HardwareWith(16), HardwareWith(8));

        Assert.Contains(changes, c => c.Summary == "RAM changed from 16 GB to 8 GB" && c.Category == ChangeCategory.Memory);
        Assert.Contains(changes, c => c.Summary.StartsWith("Memory module removed: 8 GB Samsung", StringComparison.Ordinal));
    }

    [Fact]
    public void Disk_replacement_and_health_degradation_are_detected()
    {
        var before = HardwareWith();
        var replaced = before with
        {
            Storage = before.Storage! with
            {
                PhysicalDisks =
                [
                    before.Storage.PhysicalDisks[0] with { HealthStatus = "Warning" },
                    new PhysicalDiskInfo { Model = "WDC WD10EZEX-08WN4A0", SerialNumber = "WD-WCC6Y1234567", SizeBytes = 1_000_204_886_016, MediaType = "HDD", Source = "MSFT_PhysicalDisk" },
                ],
            },
        };

        var summaries = Diff(before, replaced).Select(c => c.Summary).ToList();

        Assert.Contains("Disk added: WDC WD10EZEX-08WN4A0 931.5 GB (HDD)", summaries);
        Assert.Contains("Disk Samsung SSD 870 EVO 500GB health changed from Healthy to Warning", summaries);
    }

    [Fact]
    public void Os_update_hostname_and_new_physical_adapter_are_detected()
    {
        var before = HardwareWith();
        var after = before with
        {
            Computer = before.Computer! with { Hostname = "LAB1-PC-018" },
            OperatingSystem = before.OperatingSystem! with { UpdateBuildRevision = 4391 },
            Network = before.Network! with
            {
                Adapters = [.. before.Network.Adapters, new NetworkAdapterInfo { Name = "Wi-Fi", Description = "Intel(R) Wi-Fi 6 AX201", InterfaceType = "Wireless", Status = "Down", MacAddress = "DE:AD:BE:EF:00:01" }],
            },
        };

        var summaries = Diff(before, after).Select(c => c.Summary).ToList();

        Assert.Contains("Hostname changed from LAB1-PC-017 to LAB1-PC-018", summaries);
        Assert.Contains("Windows version changed from 23H2 (build 22631.4317) to 23H2 (build 22631.4391)", summaries);
        Assert.Contains("Network adapter added: Intel(R) Wi-Fi 6 AX201 (DE:AD:BE:EF:00:01)", summaries);
        Assert.Equal(3, summaries.Count);
    }

    [Fact]
    public void Virtual_adapters_are_not_tracked()
    {
        var before = HardwareWith();
        var after = before with { Network = before.Network! with { Adapters = [before.Network.Adapters[0]] } };

        Assert.Empty(Diff(before, after));
    }

    [Fact]
    public void Failed_section_falls_back_to_baseline_instead_of_reporting_removal()
    {
        var baseline = InventoryProjection.ToProfile(HardwareWith());
        var partial = HardwareWith() with { Storage = null, Memory = null };

        var current = InventoryProjection.WithFallback(InventoryProjection.ToProfile(partial), baseline);

        Assert.Empty(InventoryDiffer.Compare(baseline, current));
        Assert.Equal(InventoryFingerprint.Compute(baseline), InventoryFingerprint.Compute(current));
    }

    [Fact]
    public void Value_that_became_unavailable_is_not_a_change()
    {
        var before = HardwareWith();
        var after = before with { Computer = before.Computer! with { BiosVersion = null, SerialNumber = null } };

        Assert.Empty(Diff(before, after));
    }

    [Fact]
    public void No_baseline_means_no_change_entries()
    {
        Assert.Empty(InventoryDiffer.Compare(null, InventoryProjection.ToProfile(HardwareWith())));
        Assert.Empty(InventoryDiffer.Compare(null, InventoryProjection.ToProfile(SoftwareWith(("A", "1")))));
    }

    [Fact]
    public void Change_list_is_bounded()
    {
        var many = Enumerable.Range(0, InventoryDiffer.MaxChanges + 500).Select(i => ($"App {i:D5}", "1.0")).ToArray();

        var changes = InventoryDiffer.Compare(InventoryProjection.ToProfile(SoftwareWith()), InventoryProjection.ToProfile(SoftwareWith(many)));

        Assert.Equal(InventoryDiffer.MaxChanges, changes.Count);
    }

    private static string Fp(HardwareInventory inventory) => InventoryFingerprint.Compute(InventoryProjection.ToProfile(inventory));

    private static IReadOnlyList<InventoryChange> Diff(HardwareInventory before, HardwareInventory after) =>
        InventoryDiffer.Compare(InventoryProjection.ToProfile(before), InventoryProjection.ToProfile(after));
}
