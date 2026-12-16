using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LabMonitor.Server.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace LabMonitor.Server.Tests;

public class GlobalSearchTests
{
    [Fact]
    public async Task Search_returns_matching_devices_and_labs_and_requires_authentication()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await LabMonitorTestServer.StartAsync();
        var (id, _) = await server.EnrollDeviceAsync(Guid.NewGuid());
        await server.WithDbAsync(async db => { var device = await db.Devices.SingleAsync(d => d.Id == id, ct); device.Hostname = "SEARCH-PC"; device.Location = "Search Lab"; device.OsName = "SearchOS"; db.Inventories.Add(new LabMonitor.Server.Data.DeviceInventory { DeviceId = id, Section = "software", CollectedAt = server.Clock.GetUtcNow(), ReceivedAt = server.Clock.GetUtcNow(), Fingerprint = "test", Data = "{\"applications\":[{\"name\":\"Editor\",\"publisher\":\"SearchWorks\",\"version\":\"1.0\"}]}", Issues = "[]" }); return await db.SaveChangesAsync(ct); });
        var result = await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/search?q=Search", ct);
        Assert.Contains(result.GetProperty("computers").EnumerateArray(), d => d.GetProperty("id").GetGuid() == id);
        Assert.Contains(result.GetProperty("labs").EnumerateArray(), l => l.GetString() == "Search Lab");
        Assert.Contains(result.GetProperty("software").EnumerateArray(), s => s.GetProperty("name").GetString() == "Editor");
        var software = await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/software?search=SearchWorks", ct);
        Assert.Contains(software.EnumerateArray(), s => s.GetProperty("name").GetString() == "Editor");
        using var response = await server.CreateClient().GetAsync("/api/ui/search?q=Search", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
