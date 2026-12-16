using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LabMonitor.Server.Data;
using LabMonitor.Server.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace LabMonitor.Server.Tests;

public class DeviceListTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Enrolls one computer per spec and sets its fields directly; returns ids in the same order.</summary>
    private static async Task<List<Guid>> AddDevicesAsync(LabMonitorTestServer server, params Action<Device, DateTimeOffset>[] specs)
    {
        var code = await server.CreateCodeAsync();
        var ids = new List<Guid>();
        foreach (var spec in specs)
        {
            var (id, _) = await server.EnrollDeviceAsync(Guid.NewGuid(), code);
            ids.Add(id);
            await server.WithDbAsync(async db =>
            {
                var device = await db.Devices.SingleAsync(d => d.Id == id, Ct);
                device.LastHeartbeatAt = server.Clock.GetUtcNow();
                device.HealthStatus = "healthy";
                spec(device, server.Clock.GetUtcNow());
                return await db.SaveChangesAsync(Ct);
            });
        }

        return ids;
    }

    private static string[] Hostnames(JsonElement rows) => rows.EnumerateArray().Select(r => r.GetProperty("hostname").GetString()!).ToArray();

    [Fact]
    public async Task Operating_systems_can_be_listed_and_filtered()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        await AddDevicesAsync(server, (d, _) => { d.Hostname = "win-pc"; d.OsName = "Windows 11"; }, (d, _) => { d.Hostname = "other-pc"; d.OsName = "Windows 10"; });
        var systems = await server.Admin.GetFromJsonAsync<string[]>("/api/ui/devices/operating-systems", Ct);
        Assert.NotNull(systems);
        Assert.Equal(["Windows 10", "Windows 11"], systems);
        var page = await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/devices?limit=10&os=Windows%2011", Ct);
        Assert.Equal(["win-pc"], Hostnames(page.GetProperty("rows")));
    }

    [Fact]
    public async Task Without_limit_the_list_is_a_plain_array_as_before()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        await AddDevicesAsync(server, (d, _) => d.Hostname = "b-pc", (d, _) => d.Hostname = "a-pc");

        var json = await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/devices", Ct);

        Assert.Equal(JsonValueKind.Array, json.ValueKind);
        Assert.Equal(["a-pc", "b-pc"], Hostnames(json));
    }

    [Fact]
    public async Task Limit_and_offset_return_one_page_and_the_filtered_total()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        await AddDevicesAsync(server,
            (d, _) => { d.Hostname = "pc-1"; d.Location = "Lab 1"; },
            (d, _) => { d.Hostname = "pc-2"; d.Location = "Lab 1"; },
            (d, _) => { d.Hostname = "pc-3"; d.Location = "Lab 1"; },
            (d, _) => { d.Hostname = "pc-4"; d.Location = "Lab 2"; });

        var json = await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/devices?location=Lab%201&limit=2&offset=1", Ct);

        Assert.Equal(3, json.GetProperty("total").GetInt32());
        Assert.Equal(["pc-2", "pc-3"], Hostnames(json.GetProperty("rows")));
    }

    [Fact]
    public async Task Sort_by_hostname_descending()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        await AddDevicesAsync(server, (d, _) => d.Hostname = "a-pc", (d, _) => d.Hostname = "c-pc", (d, _) => d.Hostname = "b-pc");

        var json = await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/devices?limit=10&sort=hostname&dir=desc", Ct);

        Assert.Equal(["c-pc", "b-pc", "a-pc"], Hostnames(json.GetProperty("rows")));
    }

    [Fact]
    public async Task Sort_by_status_puts_problems_first_offline_degraded_blocked_online()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        await AddDevicesAsync(server,
            (d, _) => d.Hostname = "online-pc",
            (d, _) => { d.Hostname = "blocked-pc"; d.IsBlocked = true; },
            (d, now) => { d.Hostname = "offline-pc"; d.LastHeartbeatAt = now.AddHours(-1); },
            (d, _) => { d.Hostname = "degraded-pc"; d.HealthStatus = "degraded"; });

        var json = await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/devices?limit=10&sort=status", Ct);

        Assert.Equal(["offline-pc", "degraded-pc", "blocked-pc", "online-pc"], Hostnames(json.GetProperty("rows")));
    }

    [Fact]
    public async Task Sort_by_cpu_descending_keeps_unknown_values_last()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        await AddDevicesAsync(server,
            (d, _) => { d.Hostname = "unknown"; d.CpuPercent = null; },
            (d, _) => { d.Hostname = "busy"; d.CpuPercent = 90; },
            (d, _) => { d.Hostname = "idle"; d.CpuPercent = 5; });

        var desc = await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/devices?limit=10&sort=cpu&dir=desc", Ct);
        var asc = await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/devices?limit=10&sort=cpu&dir=asc", Ct);

        Assert.Equal(["busy", "idle", "unknown"], Hostnames(desc.GetProperty("rows")));
        Assert.Equal(["idle", "busy", "unknown"], Hostnames(asc.GetProperty("rows")));
    }

    [Theory]
    [InlineData("limit=0")]
    [InlineData("limit=501")]
    [InlineData("limit=10&offset=-1")]
    [InlineData("limit=10&sort=password")]
    [InlineData("limit=10&dir=sideways")]
    public async Task Invalid_paging_or_sort_is_rejected(string query)
    {
        await using var server = await LabMonitorTestServer.StartAsync();

        using var response = await server.Admin.GetAsync($"/api/ui/devices?{query}", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Map_lists_every_computer_with_only_id_hostname_location_and_status()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        var ids = await AddDevicesAsync(server,
            (d, _) => { d.Hostname = "pc-b"; d.Location = "Lab 1"; },
            (d, now) => { d.Hostname = "pc-a"; d.Location = "Lab 1"; d.LastHeartbeatAt = now.AddHours(-1); },
            (d, _) => { d.Hostname = "pc-c"; d.Location = null; });

        var json = await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/devices/map", Ct);

        var rows = json.EnumerateArray().ToArray();
        Assert.Equal(["pc-a", "pc-b", "pc-c"], rows.Select(r => r.GetProperty("hostname").GetString()).ToArray());
        Assert.Equal(["id", "hostname", "location", "status"], rows[0].EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(ids[1], rows[0].GetProperty("id").GetGuid());
        Assert.Equal("offline", rows[0].GetProperty("status").GetString());
        Assert.Equal("online", rows[1].GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, rows[2].GetProperty("location").ValueKind);
    }

    [Fact]
    public async Task Overview_lists_computers_waiting_for_reenrollment_approval()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        var code = await server.CreateCodeAsync();
        var installationId = Guid.NewGuid();
        var (waiting, _) = await server.EnrollDeviceAsync(installationId, code);
        await server.EnrollDeviceAsync(Guid.NewGuid(), code);
        using var request = await server.EnrollAsync(code, installationId);
        Assert.Equal(HttpStatusCode.Forbidden, request.StatusCode);

        var before = await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/overview", Ct);
        using var approve = await server.Admin.PostAsync($"/api/ui/devices/{waiting}/approve-reenrollment", null, Ct);
        var after = await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/overview", Ct);

        var listed = Assert.Single(before.GetProperty("reEnrollmentRequests").EnumerateArray());
        Assert.Equal(waiting, listed.GetProperty("id").GetGuid());
        Assert.Empty(after.GetProperty("reEnrollmentRequests").EnumerateArray());
    }
}
