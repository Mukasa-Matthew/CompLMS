using System.Net.Http.Json;
using System.Text.Json;
using LabMonitor.Server.Data;
using LabMonitor.Server.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace LabMonitor.Server.Tests;

public class ChangesPageTests
{
    [Fact]
    public async Task Change_pages_filter_and_count_the_full_matching_set()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await LabMonitorTestServer.StartAsync();
        var (id, _) = await server.EnrollDeviceAsync(Guid.NewGuid());
        await server.WithDbAsync(async db =>
        {
            var device = await db.Devices.SingleAsync(d => d.Id == id, ct); device.Location = "Lab A";
            db.Changes.AddRange(Enumerable.Range(0, 3).Select(i => new InventoryChangeRecord { DeviceId = id, DetectedAt = server.Clock.GetUtcNow().AddMinutes(-i), Category = "software", ChangeType = "added", Subject = "Editor", Summary = "Editor installed" }));
            return await db.SaveChangesAsync(ct);
        });
        var result = await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/changes/page?search=Editor&location=Lab%20A&days=7&limit=2&offset=2", ct);
        Assert.Equal(3, result.GetProperty("total").GetInt32());
        Assert.Contains(result.GetProperty("byCategory").EnumerateArray(), c => c.GetProperty("category").GetString() == "software" && c.GetProperty("count").GetInt32() == 3);
        Assert.Single(result.GetProperty("rows").EnumerateArray());
    }
}
