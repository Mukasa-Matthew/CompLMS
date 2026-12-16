using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LabMonitor.Server.Data;
using LabMonitor.Server.Hosting;
using LabMonitor.Server.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace LabMonitor.Server.Tests;

public class FleetAvailabilityTests
{
    [Fact]
    public async Task Collector_records_the_same_online_definition_as_the_dashboard()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await LabMonitorTestServer.StartAsync();
        var (onlineId, _) = await server.EnrollDeviceAsync(Guid.NewGuid());
        var (degradedId, _) = await server.EnrollDeviceAsync(Guid.NewGuid());
        var captureClock = new FakeTimeProvider(server.Clock.GetUtcNow().AddMinutes(-15));
        await server.WithDbAsync(async db =>
        {
            var devices = db.Devices.Where(d => d.Id == onlineId || d.Id == degradedId).ToList();
            foreach (var device in devices) { device.LastHeartbeatAt = captureClock.GetUtcNow(); device.HealthStatus = device.Id == degradedId ? "degraded" : "healthy"; }
            return await db.SaveChangesAsync(ct);
        });
        var service = new FleetAvailabilityService(server.Services.GetRequiredService<IServiceScopeFactory>(), server.Services.GetRequiredService<IOptions<LabMonitor.Server.ServerOptions>>(), captureClock, NullLogger<FleetAvailabilityService>.Instance);
        await service.CaptureAsync(ct);
        var data = await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/overview/availability?range=1h", ct);
        Assert.Contains(data.EnumerateArray(), s => s.GetProperty("total").GetInt32() == 2 && s.GetProperty("online").GetInt32() == 1);
    }

    [Fact]
    public async Task Availability_returns_observed_values_and_rejects_unknown_ranges()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await LabMonitorTestServer.StartAsync();
        await server.WithDbAsync(async db =>
        {
            db.FleetAvailability.Add(new FleetAvailabilitySnapshot { Timestamp = server.Clock.GetUtcNow().AddMinutes(-10), Total = 4, Online = 3 });
            db.FleetAvailability.Add(new FleetAvailabilitySnapshot { Timestamp = server.Clock.GetUtcNow().AddMinutes(-5), Total = 0, Online = 0 });
            return await db.SaveChangesAsync(ct);
        });
        var data = await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/overview/availability?range=1h", ct);
        var recorded = data.EnumerateArray().First(s => s.GetProperty("total").GetInt32() == 4);
        Assert.Equal(75, recorded.GetProperty("percentage").GetDouble());
        Assert.Contains(data.EnumerateArray(), s => s.GetProperty("total").GetInt32() == 0 && s.GetProperty("percentage").ValueKind == JsonValueKind.Null);
        using var invalid = await server.Admin.GetAsync("/api/ui/overview/availability?range=invalid", ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }
}
