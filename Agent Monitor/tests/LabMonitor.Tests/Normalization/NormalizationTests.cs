using LabMonitor.Core.Identity;
using LabMonitor.Core.Normalization;
using LabMonitor.Infrastructure.Windows.Wmi;

namespace LabMonitor.Tests.Normalization;

public class NormalizationTests
{
    [Theory]
    [InlineData("To Be Filled By O.E.M.")]
    [InlineData("Default string")]
    [InlineData("System Serial Number")]
    [InlineData("0000000000")]
    [InlineData("FFFFFFFF")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Placeholder_hardware_values_become_null(string? value)
    {
        Assert.Null(HardwareValueSanitizer.Clean(value));
    }

    [Theory]
    [InlineData("  7B5RN32 ", "7B5RN32")]
    [InlineData("PF2ABCDE", "PF2ABCDE")]
    public void Real_serials_are_trimmed_and_kept(string value, string expected)
    {
        Assert.Equal(expected, HardwareValueSanitizer.Clean(value));
    }

    [Theory]
    [InlineData("0719_770B_6BFC_FDAB_000C_2966_7BCA_4551.", "0719_770B_6BFC_FDAB_000C_2966_7BCA_4551")]
    [InlineData("  S4EWNX0R123456K  ", "S4EWNX0R123456K")]
    public void Disk_serials_lose_windows_nvme_trailing_dot(string value, string expected) =>
        Assert.Equal(expected, HardwareValueSanitizer.CleanDiskSerial(value));

    [Fact]
    public void Placeholder_disk_serial_becomes_null() =>
        Assert.Null(HardwareValueSanitizer.CleanDiskSerial("0000000000000000."));

    [Theory]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF")]
    [InlineData("not-a-uuid")]
    public void Placeholder_uuids_become_null(string value)
    {
        Assert.Null(HardwareValueSanitizer.CleanUuid(value));
    }

    [Fact]
    public void Text_normalizer_removes_control_characters_and_collapses_whitespace()
    {
        Assert.Equal("Visual Studio Code", TextNormalizer.Clean("  Visual\tStudio\r\n  Code\0 "));
    }

    [Fact]
    public void Text_normalizer_bounds_length()
    {
        Assert.Equal(10, TextNormalizer.Clean(new string('a', 5000), 10)!.Length);
    }

    [Fact]
    public void For_log_prevents_line_injection()
    {
        Assert.DoesNotContain('\n', TextNormalizer.ForLog("ok\n[ERR] forged entry"));
    }

    [Fact]
    public void Hardware_binding_is_stable_and_case_insensitive()
    {
        var a = HardwareBinding.Compute(new HardwareIdentifiers("4c4c4544-0042-3510-8052-b7c04f4e3732", "7b5rn32"));
        var b = HardwareBinding.Compute(new HardwareIdentifiers("4C4C4544-0042-3510-8052-B7C04F4E3732", " 7B5RN32 "));

        Assert.NotNull(a);
        Assert.Equal(a, b);
        Assert.DoesNotContain("7B5RN32", a!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Hardware_binding_is_null_when_only_placeholders_exist()
    {
        Assert.Null(HardwareBinding.Compute(new HardwareIdentifiers("00000000-0000-0000-0000-000000000000", "Default string")));
    }

    [Theory]
    [InlineData("20261001083015.500000+180", "2026-10-01T05:30:15.5000000+00:00")]
    [InlineData("20240229235959.000000-060", "2024-03-01T00:59:59.0000000+00:00")]
    [InlineData("20200101000000.000000+000", "2020-01-01T00:00:00.0000000+00:00")]
    public void Cim_datetime_is_parsed_to_utc(string value, string expected)
    {
        Assert.Equal(DateTimeOffset.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), CimDateTime.TryParse(value));
    }

    [Theory]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("20261301083015.500000+180")]
    [InlineData("20261001083015.500000*180")]
    public void Invalid_cim_datetime_returns_null(string value)
    {
        Assert.Null(CimDateTime.TryParse(value));
    }
}
