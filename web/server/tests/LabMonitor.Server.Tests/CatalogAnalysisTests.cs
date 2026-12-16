using System.Buffers.Binary;
using LabMonitor.Server.SoftwareCatalog;
using LabMonitor.Server;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Text.Json;

namespace LabMonitor.Server.Tests;

public sealed class CatalogAnalysisTests
{
    [Fact]
    public async Task Unconfigured_storage_does_not_claim_a_job()
    {
        var service = new CatalogAnalysisService(null!, Options.Create(new ServerOptions()), TimeProvider.System, NullLogger<CatalogAnalysisService>.Instance);
        await service.ProcessOneAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(0x014c, "x86")]
    [InlineData(0x8664, "x64")]
    [InlineData(0xaa64, "ARM64")]
    [InlineData(0x0000, null)]
    public async Task Extracts_only_known_pe_machine_values(int machine, string? expected)
    {
        var bytes = new byte[256];
        bytes[0] = (byte)'M'; bytes[1] = (byte)'Z';
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(60), 128);
        bytes[128] = (byte)'P'; bytes[129] = (byte)'E';
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(132), (ushort)machine);
        using var stream = new MemoryStream(bytes);
        Assert.Equal(expected, await CatalogAnalysisService.ReadPeArchitectureAsync(stream, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Rejects_truncated_and_out_of_range_headers()
    {
        var bytes = new byte[64]; bytes[0] = (byte)'M'; bytes[1] = (byte)'Z';
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(60), uint.MaxValue);
        using var stream = new MemoryStream(bytes);
        Assert.Null(await CatalogAnalysisService.ReadPeArchitectureAsync(stream, TestContext.Current.CancellationToken));
    }

    private static string? Sample(string variable) => Environment.GetEnvironmentVariable(variable) is { Length: > 0 } path ? path : null;
    private static string Field(InstallerReport report, string name) => report.Fields[name].Value;

    [Fact]
    public async Task Inspects_official_git_sample_when_supplied()
    {
        if (Sample("LABMONITOR_TEST_INSTALLER") is not { } path) { Assert.Skip("Set LABMONITOR_TEST_INSTALLER to the official Git for Windows installer."); return; }
        if (!await InstallerSandbox.IsAvailableAsync(TestContext.Current.CancellationToken)) { Assert.Skip("Sandbox tools unavailable on this host."); return; }
        await using (var stream = File.OpenRead(path))
            Assert.Equal("x64", await CatalogAnalysisService.ReadPeArchitectureAsync(stream, TestContext.Current.CancellationToken));
        var report = await InstallerInspector.InspectAsync(path, ".exe", TestContext.Current.CancellationToken);
        Assert.Equal(MetadataStatuses.Extracted, report.MetadataStatus);
        Assert.Equal("Git", Field(report, "ProductName"));
        Assert.Equal("2.56.1.2", Field(report, "ProductVersion"));
        Assert.Equal("2.56.1.2", Field(report, "FileVersion"));
        Assert.Equal("The Git Development Community", Field(report, "Publisher"));
        Assert.StartsWith("PE version resource", report.Fields["ProductName"].Source);
        Assert.Equal("Inno Setup", report.Technology);
        Assert.Contains("RCDATA resource 11111", report.TechnologyEvidence);
        Assert.NotNull(report.Icon);
        Assert.Equal("image/png", report.Icon.ContentType);
        Assert.Equal(256, report.Icon.Width);
        Assert.Contains(report.Suggestions, s => s.Kind == "SilentInstall" && s.Value.Contains("/VERYSILENT"));
        Assert.Contains(report.Suggestions, s => s.Kind == "Detection" && s.Value.Contains("\"Git\""));
    }

    [Fact]
    public async Task Inspects_an_unrelated_installer_without_guessing_switches_when_supplied()
    {
        if (Sample("LABMONITOR_TEST_SECOND_INSTALLER") is not { } path) { Assert.Skip("Set LABMONITOR_TEST_SECOND_INSTALLER to the official 7-Zip EXE installer."); return; }
        if (!await InstallerSandbox.IsAvailableAsync(TestContext.Current.CancellationToken)) { Assert.Skip("Sandbox tools unavailable on this host."); return; }
        var report = await InstallerInspector.InspectAsync(path, ".exe", TestContext.Current.CancellationToken);
        Assert.Equal("7-Zip", Field(report, "ProductName"));
        Assert.Equal("26.06", Field(report, "ProductVersion"));
        Assert.Equal("26.6.0.0", Field(report, "ProductVersionFixed"));
        Assert.Equal("Igor Pavlov", Field(report, "Publisher"));
        Assert.Null(report.Technology);
        Assert.DoesNotContain(report.Suggestions, s => s.Kind is "SilentInstall" or "SilentUninstall");
        Assert.NotNull(report.Icon);
        Assert.Equal("image/x-icon", report.Icon.ContentType);
    }

    [Fact]
    public async Task Inspects_an_official_msi_when_supplied()
    {
        if (Sample("LABMONITOR_TEST_MSI_INSTALLER") is not { } path) { Assert.Skip("Set LABMONITOR_TEST_MSI_INSTALLER to the official 7-Zip MSI."); return; }
        if (!await InstallerSandbox.IsAvailableAsync(TestContext.Current.CancellationToken)) { Assert.Skip("Sandbox tools unavailable on this host."); return; }
        var report = await InstallerInspector.InspectAsync(path, ".msi", TestContext.Current.CancellationToken);
        Assert.Equal(MetadataStatuses.Extracted, report.MetadataStatus);
        Assert.Equal("Windows Installer (MSI)", report.Technology);
        Assert.StartsWith("7-Zip", Field(report, "ProductName"));
        Assert.Equal("Igor Pavlov", Field(report, "Publisher"));
        Assert.Matches(@"^\{[0-9A-F-]{36}\}$", Field(report, "ProductCode"));
        Assert.Equal("x64", report.Architecture);
        Assert.Contains(report.Suggestions, s => s.Kind == "SilentUninstall" && s.Value.Contains(Field(report, "ProductCode")));
    }

    [Fact]
    public async Task Sandbox_has_no_network_no_host_files_no_capabilities_and_no_writes()
    {
        var ct = TestContext.Current.CancellationToken;
        if (!await InstallerSandbox.IsAvailableAsync(ct)) { Assert.Skip("Sandbox tools unavailable on this host."); return; }
        var input = Path.GetTempFileName();
        try
        {
            async Task<(bool ok, string output)> Run(params string[] command)
            {
                var result = await InstallerSandbox.RunAsync(input, command, 64 * 1024, TimeSpan.FromSeconds(10), ct);
                return (result.Succeeded, System.Text.Encoding.UTF8.GetString(result.Output));
            }
            var net = await Run("/usr/bin/cat", "/proc/net/dev");
            Assert.True(net.ok);
            var interfaces = net.output.Split('\n').Skip(2).Where(l => l.Contains(':')).Select(l => l.Split(':')[0].Trim()).ToList();
            Assert.Equal(["lo"], interfaces);
            Assert.False((await Run("/usr/bin/ls", "/home")).ok);
            Assert.False((await Run("/usr/bin/ls", "/etc")).ok);
            Assert.False((await Run("/usr/bin/touch", "/tmp/written")).ok);
            Assert.False((await Run("/usr/bin/getent", "hosts", "example.com")).ok);
            var status = await Run("/usr/bin/cat", "/proc/self/status");
            Assert.Contains("CapEff:\t0000000000000000", status.output);
            var env = await Run("/usr/bin/env");
            Assert.Equal(["LANG=C.UTF-8", "PATH=/usr/bin", "PWD=/tmp"], env.output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Order().ToArray());
            var limits = await Run("/usr/bin/cat", "/proc/self/limits");
            Assert.Matches(@"Max address space\s+536870912", limits.output);
            Assert.Matches(@"Max cpu time\s+10", limits.output);
            Assert.Matches(@"Max file size\s+0", limits.output);
        }
        finally { File.Delete(input); }
    }

    [Fact]
    public async Task Sandbox_enforces_timeout_and_output_limits()
    {
        var ct = TestContext.Current.CancellationToken;
        if (!await InstallerSandbox.IsAvailableAsync(ct)) { Assert.Skip("Sandbox tools unavailable on this host."); return; }
        var input = Path.GetTempFileName();
        try
        {
            var slow = await InstallerSandbox.RunAsync(input, ["/usr/bin/sleep", "30"], 1024, TimeSpan.FromSeconds(1), ct);
            Assert.Equal(SandboxRunStatus.Failed, slow.Status);
            Assert.Equal("Timed out", slow.Reason);
            var noisy = await InstallerSandbox.RunAsync(input, ["/usr/bin/yes"], 4096, TimeSpan.FromSeconds(5), ct);
            Assert.Equal(SandboxRunStatus.Failed, noisy.Status);
            Assert.Equal("Output limit exceeded", noisy.Reason);
        }
        finally { File.Delete(input); }
    }

    [Fact]
    public void Seven_zip_arguments_disable_wildcards_and_end_options_before_the_file()
    {
        var command = InstallerSandbox.SevenZipCommand("e", "PE", "*");
        Assert.Contains("-spd", command);
        Assert.Equal(["--", InstallerSandbox.SandboxedFile, "*"], command[^3..]);
    }

    [Fact]
    public void Icon_reader_accepts_only_bounded_known_formats()
    {
        Assert.Null(IconReader.Normalize(new byte[100]));
        var png = new byte[40];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(png, 0);
        "IHDR"u8.CopyTo(png.AsSpan(12));
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), 4096);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), 32);
        Assert.Null(IconReader.Normalize(png));
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), 32);
        Assert.Equal("image/png", IconReader.Normalize(png)!.ContentType);
        var dib = new byte[40 + 32 * 32 * 4];
        BinaryPrimitives.WriteInt32LittleEndian(dib, 40);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4), 32);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8), 64);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(14), 32);
        var ico = IconReader.Normalize(dib)!;
        Assert.Equal("image/x-icon", ico.ContentType);
        Assert.Equal(32, ico.Height);
        Assert.Null(IconReader.Normalize(ico.Data.AsSpan(0, 30)));
    }

    [Fact]
    public void Msi_property_table_is_read_from_the_string_pool()
    {
        // Strings: 1 "ProductName", 2 "Example", 3 "ProductVersion", 4 "1.2.3".
        string[] values = ["ProductName", "Example", "ProductVersion", "1.2.3"];
        var pool = new List<byte> { 0, 0, 0, 0 };
        foreach (var value in values) { pool.AddRange(BitConverter.GetBytes((ushort)value.Length)); pool.AddRange(BitConverter.GetBytes((ushort)1)); }
        var data = System.Text.Encoding.Latin1.GetBytes(string.Concat(values));
        var strings = MsiReader.ReadStrings(pool.ToArray(), data)!.Value;
        var table = new byte[] { 1, 0, 3, 0, 2, 0, 4, 0 };
        var properties = MsiReader.ReadProperties(table, strings.Strings, strings.ReferenceBytes);
        Assert.Equal("Example", properties["ProductName"]);
        Assert.Equal("1.2.3", properties["ProductVersion"]);
        Assert.Null(MsiReader.ReadStrings(pool.ToArray(), data.AsSpan(0, 5)));
        Assert.Equal("x64", MsiReader.ArchitectureFromTemplate("x64;1033"));
        Assert.Equal("x86", MsiReader.ArchitectureFromTemplate("Intel;0"));
        Assert.Null(MsiReader.ArchitectureFromTemplate("Intel64;1033"));
    }

    [Fact]
    public void Conflicting_string_tables_are_not_silently_selected()
    {
        var fields = PeMetadataInspector.ParseVersionResources("Comment =\n{\nProductVersion: 1.0.0.0\nProductVersion: 1.0\nProductVersion: 2.0\nProductName: Example\nData Directories: 0\n}");
        Assert.False(fields.ContainsKey("ProductVersion"));
        Assert.Equal("1.0.0.0", fields["ProductVersionFixed"]);
    }
}
