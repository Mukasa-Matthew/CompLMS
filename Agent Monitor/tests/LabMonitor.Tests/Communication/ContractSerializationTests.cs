using System.Text.Json;
using LabMonitor.Core.Contracts;
using LabMonitor.Core.Models;
using LabMonitor.Core.Serialization;

namespace LabMonitor.Tests.Communication;

public class ContractSerializationTests
{
    [Fact]
    public void Heartbeat_uses_camel_case_string_enums_and_explicit_null_device_id()
    {
        var heartbeat = new HeartbeatRequest
        {
            InstallationId = Guid.Parse("550e8400-e29b-41d4-a716-446655440000"),
            Hostname = "LAB1-PC-017",
            AgentVersion = "0.1.0",
            TimestampUtc = new DateTimeOffset(2026, 10, 1, 10, 0, 0, TimeSpan.Zero),
            UptimeSeconds = 12345,
            Status = AgentStatus.Healthy,
        };

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(heartbeat, AgentJson.Options));
        var root = doc.RootElement;

        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("550e8400-e29b-41d4-a716-446655440000", root.GetProperty("installationId").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("deviceId").ValueKind);
        Assert.Equal("LAB1-PC-017", root.GetProperty("hostname").GetString());
        Assert.Equal("healthy", root.GetProperty("status").GetString());
        Assert.Equal(12345, root.GetProperty("uptimeSeconds").GetInt64());
        Assert.Equal("2026-10-01T10:00:00+00:00", root.GetProperty("timestampUtc").GetString());
    }

    [Fact]
    public void Inventory_report_round_trips()
    {
        var report = new InventoryReport
        {
            ReportId = Guid.NewGuid(),
            InstallationId = Guid.NewGuid(),
            Hostname = "LAB1-PC-017",
            AgentVersion = "0.1.0",
            CollectedAtUtc = DateTimeOffset.UtcNow,
            Section = InventorySection.Software,
            Fingerprint = "sha256:abc",
            Software = new SoftwareInventory
            {
                Applications =
                [
                    new InstalledApplication
                    {
                        Name = "Visual Studio Code",
                        Version = "1.95.0",
                        UninstallKey = "{EA457B21-F73E-494C-ACAB-524FDE069978}_is1",
                        Scope = InstallScope.Machine,
                        Architecture = SoftwareArchitecture.X64,
                        InstallDate = new DateOnly(2024, 11, 2),
                    },
                ],
            },
            Changes =
            [
                new InventoryChange
                {
                    Category = ChangeCategory.Software,
                    ChangeType = ChangeType.Added,
                    Subject = "Visual Studio Code",
                    CurrentValue = "1.95.0",
                    Summary = "Visual Studio Code installed",
                },
            ],
        };

        var json = JsonSerializer.Serialize(report, AgentJson.Options);
        var back = JsonSerializer.Deserialize<InventoryReport>(json, AgentJson.Options)!;

        Assert.Contains("\"section\":\"software\"", json, StringComparison.Ordinal);
        Assert.Contains("\"architecture\":\"x64\"", json, StringComparison.Ordinal);
        Assert.Contains("\"installDate\":\"2024-11-02\"", json, StringComparison.Ordinal);
        Assert.Contains("\"changeType\":\"added\"", json, StringComparison.Ordinal);
        Assert.Equal(report.ReportId, back.ReportId);
        Assert.Equal("Visual Studio Code", back.Software!.Applications[0].Name);
        Assert.Equal(ChangeType.Added, back.Changes[0].ChangeType);
    }

    [Fact]
    public void Unknown_enum_numbers_are_not_accepted()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<HeartbeatRequest>(
            "{\"installationId\":\"550e8400-e29b-41d4-a716-446655440000\",\"hostname\":\"x\",\"agentVersion\":\"1\",\"timestampUtc\":\"2026-10-01T00:00:00Z\",\"status\":7}",
            AgentJson.Options));
    }
}
