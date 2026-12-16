using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using LabMonitor.Server.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Testcontainers.PostgreSql;

namespace LabMonitor.Server.Tests.TestSupport;

/// <summary>
/// The real server on a throw-away PostgreSQL container, with a signed-in administrator client.
/// </summary>
public sealed class LabMonitorTestServer : IAsyncDisposable
{
    private readonly PostgreSqlContainer _database;
    private readonly WebApplicationFactory<Program> _factory;
    private readonly List<HttpClient> _clients = [];

    private LabMonitorTestServer(PostgreSqlContainer database, WebApplicationFactory<Program> factory, string adminPassword, FakeTimeProvider clock)
    {
        Clock = clock;
        _database = database;
        _factory = factory;
        AdminPassword = adminPassword;
        Admin = CreateClient();
    }

    public string AdminPassword { get; }

    /// <summary>The server's clock; starts at the real current time and moves only when advanced.</summary>
    public FakeTimeProvider Clock { get; }

    /// <summary>Signed in as the bootstrap administrator once <see cref="StartAsync"/> returns.</summary>
    public HttpClient Admin { get; }

    public IServiceProvider Services => _factory.Services;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<LabMonitorTestServer> StartAsync(
        Action<IServiceCollection>? services = null,
        IReadOnlyDictionary<string, string?>? settings = null,
        bool signIn = true)
    {
        var database = new PostgreSqlBuilder("postgres:17-alpine").Build();
        await database.StartAsync(Ct);
        var password = RandomNumberGenerator.GetHexString(32);
        var configuration = new Dictionary<string, string?>
        {
            ["ConnectionStrings:LabMonitor"] = database.GetConnectionString(),
            ["LabMonitor:BootstrapAdminPassword"] = password,
            ["LabMonitor:LoginPermitsPerMinute"] = "1000",
            ["LabMonitor:EnrollPermitsPerMinute"] = "1000",
        };
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            configuration[key] = value;
        }

        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureServices(collection =>
            {
                collection.AddTransient<IStartupFilter, TestConnectionFilter>();
                collection.Replace(ServiceDescriptor.Singleton<TimeProvider>(clock));
                services?.Invoke(collection);
            });
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(configuration));
        });

        var server = new LabMonitorTestServer(database, factory, password, clock);
        if (signIn)
        {
            await server.SignInAsync();
        }

        return server;
    }

    /// <summary>Signs <see cref="Admin"/> in again, e.g. after advancing <see cref="Clock"/> past the session lifetime.</summary>
    public async Task SignInAsync()
    {
        using var login = await Admin.PostAsJsonAsync("/api/ui/auth/login", new { username = "admin", password = AdminPassword }, Ct);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    public HttpClient CreateClient(string baseAddress = "https://localhost")
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri(baseAddress) });
        client.DefaultRequestHeaders.Add("X-LabMonitor-Request", "1");
        _clients.Add(client);
        return client;
    }

    public async Task<string> CreateCodeAsync(string label = "Test lab", int? expiresInDays = 1, int? maxUses = null)
    {
        using var response = await Admin.PostAsJsonAsync("/api/ui/enrollment-codes", new { label, expiresInDays, maxUses }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return json.GetProperty("code").GetString()!;
    }

    public Task<HttpResponseMessage> EnrollAsync(string code, Guid installationId, Guid? previousInstallationId = null, string hostname = "test-pc") =>
        CreateClient().PostAsJsonAsync(
            "/api/v1/agents/enroll",
            new { schemaVersion = 1, enrollmentCode = code, installationId, previousInstallationId, hostname, agentVersion = "1" },
            Ct);

    /// <summary>Enrolls a new computer and returns its device id and a client carrying its credential.</summary>
    public async Task<(Guid DeviceId, HttpClient Client)> EnrollDeviceAsync(Guid installationId, string? code = null)
    {
        using var response = await EnrollAsync(code ?? await CreateCodeAsync(), installationId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return (Guid.Parse(json.GetProperty("deviceId").GetString()!), DeviceClient(json.GetProperty("credential").GetString()!));
    }

    public HttpClient DeviceClient(string credential)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", credential);
        return client;
    }

    public async Task<T> WithDbAsync<T>(Func<ServerDbContext, Task<T>> query)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<ServerDbContext>());
    }

    public Task MigrateToAsync(string? migration = null) =>
        WithDbAsync(async db =>
        {
            await db.GetService<IMigrator>().MigrateAsync(migration, Ct);
            return true;
        });

    /// <summary>Only for this fixture's disposable PostgreSQL container.</summary>
    public async Task BackupAsync(string path)
    {
        var connection = new NpgsqlConnectionStringBuilder(_database.GetConnectionString());
        var result = await _database.ExecAsync(["env", $"PGPASSWORD={connection.Password}", "pg_dump", "-h", "127.0.0.1", "-U", connection.Username!, "-d", connection.Database!, "--format=custom", "--file", path], Ct);
        Assert.True(result.ExitCode == 0, "Disposable database backup failed: " + result.Stderr);
    }

    /// <summary>Restores only this fixture's disposable database, never an external server.</summary>
    public async Task RestoreAsync(string path)
    {
        var connection = new NpgsqlConnectionStringBuilder(_database.GetConnectionString());
        var result = await _database.ExecAsync(["env", $"PGPASSWORD={connection.Password}", "pg_restore", "-h", "127.0.0.1", "-U", connection.Username!, "-d", connection.Database!, "--clean", "--if-exists", "--no-owner", "--no-privileges", "--single-transaction", path], Ct);
        Assert.True(result.ExitCode == 0, "Disposable database restore failed: " + result.Stderr);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var client in _clients)
        {
            client.Dispose();
        }

        await _factory.DisposeAsync();
        await _database.DisposeAsync();
    }

    /// <summary>Lets a test choose the remote address with X-Test-Remote and reports what the server observed.</summary>
    public sealed class TestConnectionFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                if (IPAddress.TryParse(context.Request.Headers["X-Test-Remote"].ToString(), out var remote))
                {
                    context.Connection.RemoteIpAddress = remote;
                }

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
