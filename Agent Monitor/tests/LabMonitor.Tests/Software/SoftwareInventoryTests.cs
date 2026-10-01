using LabMonitor.Core.Collectors;
using LabMonitor.Core.Configuration;
using LabMonitor.Core.Models;
using LabMonitor.Core.Software;
using LabMonitor.Infrastructure.Collectors;
using LabMonitor.Infrastructure.Windows.Registry;
using LabMonitor.Tests.TestSupport;
using Microsoft.Extensions.Options;

namespace LabMonitor.Tests.Software;

public class SoftwareInventoryTests
{
    private const string Uninstall = InstalledSoftwareCollector.UninstallPath;
    private const string UserSid = "S-1-5-21-1111111111-2222222222-3333333333-1001";

    [Fact]
    public void Entries_without_display_name_are_ignored()
    {
        var result = SoftwareNormalizer.Normalize([Raw("{GUID-1}", ("DisplayVersion", "1.0"))]);

        Assert.Empty(result);
    }

    [Theory]
    [InlineData("SystemComponent", 1)]
    [InlineData("SystemComponent", "1")]
    [InlineData("ParentKeyName", "Microsoft Office 16")]
    [InlineData("ReleaseType", "Security Update")]
    [InlineData("ReleaseType", "Hotfix")]
    public void System_components_patches_and_updates_are_hidden(string valueName, object value)
    {
        var result = SoftwareNormalizer.Normalize([Raw("k", ("DisplayName", "Hidden Thing"), (valueName, value))]);

        Assert.Empty(result);
    }

    [Theory]
    [InlineData("Security Update for Microsoft Office 2016 (KB5002700)")]
    [InlineData("Update for Microsoft Visual Studio 2022 KB5012170")]
    public void Hotfix_names_are_hidden(string name)
    {
        Assert.Empty(SoftwareNormalizer.Normalize([Raw("k", ("DisplayName", name))]));
    }

    [Fact]
    public void Malformed_values_are_tolerated()
    {
        var entry = Raw(
            "{ABC}",
            ("DisplayName", "  Cisco\tPacket Tracer 8.2.2 64Bit \0"),
            ("DisplayVersion", 822), // DWORD instead of string
            ("Publisher", ""),
            ("InstallDate", "31/12/2023"), // locale-specific: not guessed
            ("InstallLocation", "\"C:\\Program Files\\Cisco Packet Tracer 8.2.2\\\""),
            ("EstimatedSize", "not-a-number"),
            ("SystemComponent", new byte[] { 1, 2 }));

        var app = Assert.Single(SoftwareNormalizer.Normalize([entry]));

        Assert.Equal("Cisco Packet Tracer 8.2.2 64Bit", app.Name);
        Assert.Equal("822", app.Version);
        Assert.Null(app.Publisher);
        Assert.Null(app.InstallDate);
        Assert.Equal(@"C:\Program Files\Cisco Packet Tracer 8.2.2\", app.InstallLocation);
        Assert.Null(app.EstimatedSizeBytes);
    }

    [Theory]
    [InlineData("20240115", 2024, 1, 15)]
    [InlineData("2024-01-15", 2024, 1, 15)]
    public void Install_date_formats(string value, int y, int m, int d)
    {
        Assert.Equal(new DateOnly(y, m, d), SoftwareNormalizer.ParseInstallDate(value));
    }

    [Theory]
    [InlineData("20241345")]
    [InlineData("01/02/2024")]
    [InlineData("19000101")]
    public void Invalid_or_ambiguous_install_dates_are_null(string value)
    {
        Assert.Null(SoftwareNormalizer.ParseInstallDate(value));
    }

    [Fact]
    public void Duplicates_across_views_and_scopes_are_merged_preferring_machine_x64()
    {
        var entries = new[]
        {
            Raw("Chrome", InstallScope.User, null, ("DisplayName", "Google Chrome"), ("DisplayVersion", "130.0.6723.70"), ("Publisher", "Google LLC")),
            Raw("{C1}", InstallScope.Machine, SoftwareArchitecture.X86, ("DisplayName", "Google Chrome "), ("DisplayVersion", "130.0.6723.70"), ("Publisher", "google llc"), ("InstallDate", "20241020")),
            Raw("{C2}", InstallScope.Machine, SoftwareArchitecture.X64, ("DisplayName", "google chrome"), ("DisplayVersion", "130.0.6723.70"), ("Publisher", "Google LLC")),
        };

        var app = Assert.Single(SoftwareNormalizer.Normalize(entries));

        Assert.Equal(InstallScope.Machine, app.Scope);
        Assert.Equal(SoftwareArchitecture.X64, app.Architecture);
        Assert.Equal("{C2}", app.UninstallKey);
        Assert.Equal(new DateOnly(2024, 10, 20), app.InstallDate); // filled from the x86 duplicate
    }

    [Fact]
    public void Side_by_side_versions_are_kept_separately()
    {
        var entries = new[]
        {
            Raw("a", ("DisplayName", "Python 3.11.9 (64-bit)"), ("DisplayVersion", "3.11.9150.0")),
            Raw("b", ("DisplayName", "Microsoft Visual C++ 2015-2022 Redistributable (x64)"), ("DisplayVersion", "14.40.33810.0")),
            Raw("c", ("DisplayName", "Microsoft Visual C++ 2015-2022 Redistributable (x64)"), ("DisplayVersion", "14.38.33135.0")),
        };

        Assert.Equal(3, SoftwareNormalizer.Normalize(entries).Count);
    }

    [Fact]
    public void Output_is_sorted_by_name()
    {
        var result = SoftwareNormalizer.Normalize([Raw("1", ("DisplayName", "Zoom")), Raw("2", ("DisplayName", "7-Zip")), Raw("3", ("DisplayName", "audacity"))]);

        Assert.Equal(["7-Zip", "audacity", "Zoom"], result.Select(a => a.Name));
    }

    [Fact]
    public async Task Collector_reads_both_views_and_loaded_user_hives_only()
    {
        var registry = new FakeRegistryReader()
            .AddKey(RegistryRoot.LocalMachine, RegistryViewKind.Registry64, $@"{Uninstall}\VSCode", Rec.Of(("DisplayName", "Microsoft Visual Studio Code"), ("DisplayVersion", "1.95.0")))
            .AddKey(RegistryRoot.LocalMachine, RegistryViewKind.Registry32, $@"{Uninstall}\7zip", Rec.Of(("DisplayName", "7-Zip 23.01"), ("DisplayVersion", "23.01")))
            .AddKey(RegistryRoot.Users, RegistryViewKind.Default, $@"{UserSid}\{Uninstall}\Spotify", Rec.Of(("DisplayName", "Spotify"), ("DisplayVersion", "1.2.48")))
            .AddKey(RegistryRoot.Users, RegistryViewKind.Default, $@"{UserSid}_Classes\{Uninstall}\Bogus", Rec.Of(("DisplayName", "Should not appear")))
            .AddKey(RegistryRoot.Users, RegistryViewKind.Default, $@"S-1-5-18\{Uninstall}\Sys", Rec.Of(("DisplayName", "LocalSystem app")));

        var inventory = await CreateCollector(registry, includeUsers: true).CollectAsync(new CollectionContext(), TestContext.Current.CancellationToken);

        Assert.Equal(["7-Zip 23.01", "Microsoft Visual Studio Code", "Spotify"], inventory.Applications.Select(a => a.Name));
        Assert.Equal(SoftwareArchitecture.X86, inventory.Applications[0].Architecture);
        Assert.Equal(InstallScope.User, inventory.Applications[2].Scope);
        Assert.DoesNotContain(inventory.Applications, a => a.UninstallKey.Contains("S-1-5", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Per_user_installs_can_be_disabled()
    {
        var registry = new FakeRegistryReader()
            .AddKey(RegistryRoot.LocalMachine, RegistryViewKind.Registry64, $@"{Uninstall}\VSCode", Rec.Of(("DisplayName", "VS Code")))
            .AddKey(RegistryRoot.Users, RegistryViewKind.Default, $@"{UserSid}\{Uninstall}\Spotify", Rec.Of(("DisplayName", "Spotify")));

        var inventory = await CreateCollector(registry, includeUsers: false).CollectAsync(new CollectionContext(), TestContext.Current.CancellationToken);

        Assert.Equal("VS Code", Assert.Single(inventory.Applications).Name);
    }

    private static InstalledSoftwareCollector CreateCollector(FakeRegistryReader registry, bool includeUsers) =>
        new(
            registry,
            Options.Create(new AgentOptions { Software = new SoftwareInventoryOptions { IncludePerUserInstalls = includeUsers } }),
            new SystemArchitectureInfo(Is64BitOperatingSystem: true, IsArm64: false));

    private static RawUninstallEntry Raw(string key, params (string Name, object? Value)[] values) =>
        Raw(key, InstallScope.Machine, SoftwareArchitecture.X64, values);

    private static RawUninstallEntry Raw(string key, InstallScope scope, SoftwareArchitecture? arch, params (string Name, object? Value)[] values) =>
        new(key, scope, arch, Rec.Of(values));
}
