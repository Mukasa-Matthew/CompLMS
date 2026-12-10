using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Testcontainers.PostgreSql;

namespace LabMonitor.Server.Tests;

public class ServerTests
{
    [Fact]
    public async Task Login_requires_valid_credentials_and_is_rate_limited()
    {
        await using var database = new PostgreSqlBuilder("postgres:17-alpine").Build();
        await database.StartAsync(TestContext.Current.CancellationToken);
        var password = RandomNumberGenerator.GetHexString(32);
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureServices(services => services.AddTransient<IStartupFilter, TestConnectionFilter>());
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:LabMonitor"] = database.GetConnectionString(),
                ["LabMonitor:BootstrapAdminPassword"] = password,
                ["LabMonitor:LoginPermitsPerMinute"] = "2",
            }));
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        client.DefaultRequestHeaders.Add("X-LabMonitor-Request", "1");
        var wrong = await client.PostAsJsonAsync("/api/ui/auth/login", new { username = "admin", password = "invalid" }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        var valid = await client.PostAsJsonAsync("/api/ui/auth/login", new { username = "admin", password }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
        var createCode = await client.PostAsJsonAsync("/api/ui/enrollment-codes", new { label = "Test lab", expiresInDays = 1 }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, createCode.StatusCode);
        var codeJson = await createCode.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        var installationId = Guid.NewGuid();
        var enrollment = await client.PostAsJsonAsync("/api/v1/agents/enroll", new { schemaVersion = 1, enrollmentCode = codeJson.GetProperty("code").GetString(), installationId, hostname = "test-pc", agentVersion = "1" }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, enrollment.StatusCode);
        var enrollmentJson = await enrollment.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        var heartbeat = new { schemaVersion = 1, installationId, hostname = "test-pc", uptimeSeconds = 1 };
        var unauthorized = await client.PostAsJsonAsync("/api/v1/agents/heartbeat", heartbeat, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", enrollmentJson.GetProperty("credential").GetString());
        var authorized = await client.PostAsJsonAsync("/api/v1/agents/heartbeat", heartbeat, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, authorized.StatusCode);
        var ct = TestContext.Current.CancellationToken;
        var policy = await client.PostAsJsonAsync("/api/ui/scan-settings", new { location = "Test lab", minutes = 15 }, ct);
        Assert.Equal(HttpStatusCode.NoContent, policy.StatusCode);
        client.DefaultRequestHeaders.Add("X-LabMonitor-Scan-Seconds", "21600");
        using var pending = await client.PostAsJsonAsync("/api/v1/agents/heartbeat", heartbeat, ct);
        Assert.Equal("15", pending.Headers.GetValues("X-LabMonitor-Scan-Minutes").Single());
        client.DefaultRequestHeaders.Remove("X-LabMonitor-Scan-Seconds");
        client.DefaultRequestHeaders.Add("X-LabMonitor-Scan-Seconds", "900");
        using var confirmation = await client.PostAsJsonAsync("/api/v1/agents/heartbeat", heartbeat, ct);
        Assert.Equal(HttpStatusCode.OK, confirmation.StatusCode);
        var statuses = await client.GetFromJsonAsync<JsonElement>("/api/ui/scan-settings", ct);
        Assert.Equal(900, Assert.Single(statuses.EnumerateArray()).GetProperty("reportedScanSeconds").GetInt32());
        var report = new
        {
            reportId = Guid.NewGuid(), installationId, section = "software", collectedAtUtc = DateTimeOffset.UtcNow,
            hostname = "test-pc", software = new { applications = Array.Empty<object>() },
            changes = new[] { new { category = "software", changeType = "changed", subject = "Pilot App",
                previousValue = "1.0", currentValue = "2.0", summary = "Pilot App updated" } }
        };
        using var inventory = await client.PostAsJsonAsync("/api/v1/agents/inventory", report, ct);
        Assert.Equal(HttpStatusCode.OK, inventory.StatusCode);
        var history = await client.GetFromJsonAsync<JsonElement>("/api/ui/software/history?computer=TEST&application=PILOT", ct);
        var row = Assert.Single(history.GetProperty("rows").EnumerateArray());
        Assert.Equal("1.0", row.GetProperty("previousValue").GetString());
        Assert.Equal("2.0", row.GetProperty("currentValue").GetString());
        var excluded = await client.GetFromJsonAsync<JsonElement>("/api/ui/software/history?computer=other", ct);
        Assert.Empty(excluded.GetProperty("rows").EnumerateArray());
        var limited = await client.PostAsJsonAsync("/api/ui/auth/login", new { username = "admin", password }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
    }

    [Fact]
    public async Task Forwarded_headers_are_accepted_only_from_loopback()
    {
        await using var database = new PostgreSqlBuilder("postgres:17-alpine").Build();
        await database.StartAsync(TestContext.Current.CancellationToken);
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureServices(services => services.AddTransient<IStartupFilter, TestConnectionFilter>());
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:LabMonitor"] = database.GetConnectionString(),
                ["LabMonitor:BootstrapAdminPassword"] = RandomNumberGenerator.GetHexString(32),
            }));
        });
        using var client = factory.CreateClient();
        using var trusted = new HttpRequestMessage(HttpMethod.Get, "/healthz");
        trusted.Headers.Add("X-Test-Remote", "127.0.0.1");
        trusted.Headers.Add("X-Forwarded-For", "198.51.100.23");
        trusted.Headers.Add("X-Forwarded-Proto", "https");
        using var first = await client.SendAsync(trusted, TestContext.Current.CancellationToken);
        Assert.Equal("198.51.100.23|https", first.Headers.GetValues("X-Test-Observed").Single());
        using var untrusted = new HttpRequestMessage(HttpMethod.Get, "/healthz");
        untrusted.Headers.Add("X-Test-Remote", "192.0.2.10");
        untrusted.Headers.Add("X-Forwarded-For", "198.51.100.24");
        untrusted.Headers.Add("X-Forwarded-Proto", "https");
        using var second = await client.SendAsync(untrusted, TestContext.Current.CancellationToken);
        Assert.Equal("192.0.2.10|http", second.Headers.GetValues("X-Test-Observed").Single());
    }

    public sealed class TestConnectionFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                if (IPAddress.TryParse(context.Request.Headers["X-Test-Remote"].ToString(), out var remote))
                    context.Connection.RemoteIpAddress = remote;
                context.Response.OnStarting(() =>
                {
                    context.Response.Headers["X-Test-Observed"] = $"{context.Connection.RemoteIpAddress}|{context.Request.Scheme}";
                    return Task.CompletedTask;
                });
                await nextMiddleware();
            });
            next(app);
        };
    }
}
