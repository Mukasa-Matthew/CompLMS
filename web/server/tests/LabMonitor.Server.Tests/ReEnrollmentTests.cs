using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LabMonitor.Server.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace LabMonitor.Server.Tests;

/// <summary>
/// Anyone holding an enrollment code and a computer's installation id could otherwise take over
/// that computer's identity. Re-enrolling an existing computer therefore waits for an administrator.
/// </summary>
public class ReEnrollmentTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Reenrolling_an_existing_computer_waits_for_approval()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        var code = await server.CreateCodeAsync();
        var installationId = Guid.NewGuid();
        var (deviceId, original) = await server.EnrollDeviceAsync(installationId, code);

        using var second = await server.EnrollAsync(code, installationId);

        Assert.Equal(HttpStatusCode.Forbidden, second.StatusCode);
        await AssertHeartbeatAsync(original, installationId, HttpStatusCode.OK);
        Assert.NotNull(await RequestedAtAsync(server, deviceId));
    }

    [Fact]
    public async Task Approved_reenrollment_issues_a_new_credential_once()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        var code = await server.CreateCodeAsync();
        var installationId = Guid.NewGuid();
        var (deviceId, original) = await server.EnrollDeviceAsync(installationId, code);
        using var request = await server.EnrollAsync(code, installationId);

        await ApproveAsync(server, deviceId, HttpStatusCode.NoContent);
        using var approved = await server.EnrollAsync(code, installationId);

        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        var replacement = server.DeviceClient(await CredentialAsync(approved));
        await AssertHeartbeatAsync(original, installationId, HttpStatusCode.Unauthorized);
        await AssertHeartbeatAsync(replacement, installationId, HttpStatusCode.OK);
        Assert.Null(await RequestedAtAsync(server, deviceId));
        using var again = await server.EnrollAsync(code, installationId);
        Assert.Equal(HttpStatusCode.Forbidden, again.StatusCode);
    }

    [Fact]
    public async Task Approval_is_shown_until_the_computer_reconnects()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        var code = await server.CreateCodeAsync();
        var installationId = Guid.NewGuid();
        var (deviceId, _) = await server.EnrollDeviceAsync(installationId, code);
        using var request = await server.EnrollAsync(code, installationId);

        await ApproveAsync(server, deviceId, HttpStatusCode.NoContent);

        var row = await DeviceRowAsync(server, deviceId);
        Assert.Equal(
            LabMonitor.Server.Agents.AgentEndpoints.ToStoredPrecision(server.Clock.GetUtcNow().AddHours(24)),
            row.GetProperty("reEnrollmentApprovedUntil").GetDateTimeOffset());
        using var reconnected = await server.EnrollAsync(code, installationId);
        Assert.Equal(JsonValueKind.Null, (await DeviceRowAsync(server, deviceId)).GetProperty("reEnrollmentApprovedUntil").ValueKind);
    }

    [Fact]
    public async Task Expired_code_still_records_a_request_for_an_existing_computer()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        var code = await server.CreateCodeAsync(expiresInDays: 1);
        var installationId = Guid.NewGuid();
        var (deviceId, _) = await server.EnrollDeviceAsync(installationId, code);
        server.Clock.Advance(TimeSpan.FromDays(2));
        await server.SignInAsync();

        using var request = await server.EnrollAsync(code, installationId);

        Assert.Equal(HttpStatusCode.Forbidden, request.StatusCode);
        Assert.NotNull(await RequestedAtAsync(server, deviceId));
        await ApproveAsync(server, deviceId, HttpStatusCode.NoContent);
        using var approved = await server.EnrollAsync(code, installationId);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
    }

    [Fact]
    public async Task Unknown_code_records_no_request()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        var installationId = Guid.NewGuid();
        var (deviceId, _) = await server.EnrollDeviceAsync(installationId);

        using var refused = await server.EnrollAsync("ABCD-EFGH-JKMN-PQRS", installationId);

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Null(await RequestedAtAsync(server, deviceId));
    }

    [Fact]
    public async Task Request_shows_the_address_it_came_from()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        var code = await server.CreateCodeAsync();
        var installationId = Guid.NewGuid();
        var (deviceId, _) = await server.EnrollDeviceAsync(installationId, code);

        using var message = new HttpRequestMessage(HttpMethod.Post, "/api/v1/agents/enroll")
        {
            Content = JsonContent.Create(new { schemaVersion = 1, enrollmentCode = code, installationId, hostname = "test-pc", agentVersion = "1" }),
        };
        message.Headers.Add("X-Test-Remote", "198.51.100.7");
        using var request = await server.CreateClient().SendAsync(message, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, request.StatusCode);
        Assert.Equal("198.51.100.7", (await DeviceRowAsync(server, deviceId)).GetProperty("reEnrollmentRequestedFromIp").GetString());
    }

    [Fact]
    public async Task Approval_expires_after_24_hours()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        var code = await server.CreateCodeAsync(expiresInDays: 30);
        var installationId = Guid.NewGuid();
        var (deviceId, _) = await server.EnrollDeviceAsync(installationId, code);
        using var request = await server.EnrollAsync(code, installationId);
        await ApproveAsync(server, deviceId, HttpStatusCode.NoContent);

        server.Clock.Advance(TimeSpan.FromHours(25));
        using var late = await server.EnrollAsync(code, installationId);

        Assert.Equal(HttpStatusCode.Forbidden, late.StatusCode);
    }

    [Fact]
    public async Task Approved_reenrollment_accepts_an_expired_code()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        var code = await server.CreateCodeAsync(expiresInDays: 1);
        var installationId = Guid.NewGuid();
        var (deviceId, _) = await server.EnrollDeviceAsync(installationId, code);
        server.Clock.Advance(TimeSpan.FromHours(23));
        await server.SignInAsync();
        using var request = await server.EnrollAsync(code, installationId);
        await ApproveAsync(server, deviceId, HttpStatusCode.NoContent);

        // The code expired (24 h after creation); the approval given at hour 23 is still valid.
        server.Clock.Advance(TimeSpan.FromHours(2));
        using var approved = await server.EnrollAsync(code, installationId);

        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
    }

    [Fact]
    public async Task Approved_reenrollment_refuses_a_revoked_code()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        var code = await server.CreateCodeAsync();
        var installationId = Guid.NewGuid();
        var (deviceId, _) = await server.EnrollDeviceAsync(installationId, code);
        using var request = await server.EnrollAsync(code, installationId);
        await ApproveAsync(server, deviceId, HttpStatusCode.NoContent);

        var codeId = await server.WithDbAsync(db => db.EnrollmentCodes.Select(c => c.Id).SingleAsync(Ct));
        using var revoke = await server.Admin.PostAsync($"/api/ui/enrollment-codes/{codeId}/revoke", null, Ct);
        Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        using var refused = await server.EnrollAsync(code, installationId);

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
    }

    [Fact]
    public async Task Approve_without_pending_request_is_a_conflict()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        var (deviceId, _) = await server.EnrollDeviceAsync(Guid.NewGuid());

        await ApproveAsync(server, deviceId, HttpStatusCode.Conflict);
        await ApproveAsync(server, Guid.NewGuid(), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Clones_still_enroll_immediately()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        var code = await server.CreateCodeAsync();
        var original = Guid.NewGuid();
        await server.EnrollDeviceAsync(original, code);

        using var clone = await server.EnrollAsync(code, Guid.NewGuid(), previousInstallationId: original);

        Assert.Equal(HttpStatusCode.OK, clone.StatusCode);
    }

    [Fact]
    public async Task Pending_retries_write_one_audit_event()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        var code = await server.CreateCodeAsync();
        var installationId = Guid.NewGuid();
        await server.EnrollDeviceAsync(installationId, code);

        for (var i = 0; i < 3; i++)
        {
            using var retry = await server.EnrollAsync(code, installationId);
            Assert.Equal(HttpStatusCode.Forbidden, retry.StatusCode);
        }

        Assert.Equal(1, await server.WithDbAsync(db => db.AuditEvents.CountAsync(a => a.Action == "device.re-enrollment-requested", Ct)));
    }

    [Fact]
    public async Task Blocked_computer_is_refused_without_a_pending_request()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        var code = await server.CreateCodeAsync();
        var installationId = Guid.NewGuid();
        var (deviceId, _) = await server.EnrollDeviceAsync(installationId, code);
        using var block = await server.Admin.PostAsync($"/api/ui/devices/{deviceId}/block", null, Ct);
        Assert.Equal(HttpStatusCode.NoContent, block.StatusCode);

        using var refused = await server.EnrollAsync(code, installationId);

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Null(await RequestedAtAsync(server, deviceId));
    }

    /// <summary>Reads the pending request time as the dashboard's device list shows it.</summary>
    private static async Task<DateTimeOffset?> RequestedAtAsync(LabMonitorTestServer server, Guid deviceId)
    {
        var row = await DeviceRowAsync(server, deviceId);
        var value = row.GetProperty("reEnrollmentRequestedAt");
        return value.ValueKind == JsonValueKind.Null ? null : value.GetDateTimeOffset();
    }

    private static async Task<JsonElement> DeviceRowAsync(LabMonitorTestServer server, Guid deviceId)
    {
        var rows = await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/devices", Ct);
        return rows.EnumerateArray().Single(r => r.GetProperty("id").GetGuid() == deviceId);
    }

    private static async Task ApproveAsync(LabMonitorTestServer server, Guid deviceId, HttpStatusCode expected)
    {
        using var response = await server.Admin.PostAsync($"/api/ui/devices/{deviceId}/approve-reenrollment", null, Ct);
        Assert.Equal(expected, response.StatusCode);
    }

    private static async Task<string> CredentialAsync(HttpResponseMessage enrollment)
    {
        var json = await enrollment.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return json.GetProperty("credential").GetString()!;
    }

    private static async Task AssertHeartbeatAsync(HttpClient device, Guid installationId, HttpStatusCode expected)
    {
        using var response = await device.PostAsJsonAsync(
            "/api/v1/agents/heartbeat", new { schemaVersion = 1, installationId, hostname = "test-pc", uptimeSeconds = 1 }, Ct);
        Assert.Equal(expected, response.StatusCode);
    }
}
