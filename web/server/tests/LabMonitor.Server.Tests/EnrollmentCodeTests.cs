using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LabMonitor.Server.Tests.TestSupport;

namespace LabMonitor.Server.Tests;

public class EnrollmentCodeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Code_stops_enrolling_new_computers_after_max_uses()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        var code = await server.CreateCodeAsync(maxUses: 2);

        await server.EnrollDeviceAsync(Guid.NewGuid(), code);
        await server.EnrollDeviceAsync(Guid.NewGuid(), code);
        using var third = await server.EnrollAsync(code, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Unauthorized, third.StatusCode);
        var listed = Assert.Single((await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/enrollment-codes", Ct)).EnumerateArray());
        Assert.Equal(2, listed.GetProperty("useCount").GetInt32());
        Assert.Equal(2, listed.GetProperty("maxUses").GetInt32());
        Assert.False(listed.GetProperty("active").GetBoolean());
    }

    [Fact]
    public async Task Max_uses_does_not_block_approved_reenrollment()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        var code = await server.CreateCodeAsync(maxUses: 1);
        var installationId = Guid.NewGuid();
        var (deviceId, _) = await server.EnrollDeviceAsync(installationId, code);
        using var request = await server.EnrollAsync(code, installationId);
        using var approve = await server.Admin.PostAsync($"/api/ui/devices/{deviceId}/approve-reenrollment", null, Ct);
        Assert.Equal(HttpStatusCode.NoContent, approve.StatusCode);

        using var approved = await server.EnrollAsync(code, installationId);

        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10001)]
    public async Task Max_uses_outside_1_to_10000_is_rejected(int maxUses)
    {
        await using var server = await LabMonitorTestServer.StartAsync();

        using var response = await server.Admin.PostAsJsonAsync("/api/ui/enrollment-codes", new { label = "Lab", expiresInDays = 7, maxUses }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
