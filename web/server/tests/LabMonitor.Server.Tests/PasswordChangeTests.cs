using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LabMonitor.Server.Tests.TestSupport;

namespace LabMonitor.Server.Tests;

public class PasswordChangeTests
{
    private const string NewPassword = "a-much-better-passphrase";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Changing_password_lets_the_new_one_sign_in_and_rejects_the_old_one()
    {
        await using var server = await LabMonitorTestServer.StartAsync();

        using var change = await server.Admin.PostAsJsonAsync("/api/ui/auth/change-password", new { currentPassword = server.AdminPassword, newPassword = NewPassword }, Ct);
        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);

        var client = server.CreateClient();
        using var oldLogin = await client.PostAsJsonAsync("/api/ui/auth/login", new { username = "admin", password = server.AdminPassword }, Ct);
        using var newLogin = await client.PostAsJsonAsync("/api/ui/auth/login", new { username = "admin", password = NewPassword }, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, oldLogin.StatusCode);
        Assert.Equal(HttpStatusCode.OK, newLogin.StatusCode);
    }

    [Fact]
    public async Task Changing_password_keeps_this_session_and_signs_out_other_sessions()
    {
        await using var server = await LabMonitorTestServer.StartAsync();
        var otherSession = server.CreateClient();
        using var otherLogin = await otherSession.PostAsJsonAsync("/api/ui/auth/login", new { username = "admin", password = server.AdminPassword }, Ct);
        Assert.Equal(HttpStatusCode.OK, otherLogin.StatusCode);

        using var change = await server.Admin.PostAsJsonAsync("/api/ui/auth/change-password", new { currentPassword = server.AdminPassword, newPassword = NewPassword }, Ct);
        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);

        using var mine = await server.Admin.GetAsync("/api/ui/auth/me", Ct);
        using var theirs = await otherSession.GetAsync("/api/ui/auth/me", Ct);
        Assert.Equal(HttpStatusCode.OK, mine.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, theirs.StatusCode);
    }

    [Fact]
    public async Task Wrong_current_password_is_refused_with_a_message()
    {
        await using var server = await LabMonitorTestServer.StartAsync();

        using var change = await server.Admin.PostAsJsonAsync("/api/ui/auth/change-password", new { currentPassword = "not-the-password", newPassword = NewPassword }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, change.StatusCode);
        Assert.Equal("Current password is incorrect.", (await change.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task New_password_shorter_than_12_characters_is_refused()
    {
        await using var server = await LabMonitorTestServer.StartAsync();

        using var change = await server.Admin.PostAsJsonAsync("/api/ui/auth/change-password", new { currentPassword = server.AdminPassword, newPassword = "short-pass1" }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, change.StatusCode);
        Assert.Equal("Password must be at least 12 characters.", (await change.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task Password_change_is_recorded_in_the_audit_log()
    {
        await using var server = await LabMonitorTestServer.StartAsync();

        using var change = await server.Admin.PostAsJsonAsync("/api/ui/auth/change-password", new { currentPassword = server.AdminPassword, newPassword = NewPassword }, Ct);
        var audit = await server.Admin.GetFromJsonAsync<JsonElement>("/api/ui/audit", Ct);

        Assert.Contains(audit.EnumerateArray(), e => e.GetProperty("action").GetString() == "admin.password-changed");
    }
}
