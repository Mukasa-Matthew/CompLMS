using System.Threading.RateLimiting;
using System.Net;
using LabMonitor.Server;
using LabMonitor.Server.Agents;
using LabMonitor.Server.Dashboard;
using LabMonitor.Server.Data;
using LabMonitor.Server.Hosting;
using LabMonitor.Server.Management;
using LabMonitor.Server.SoftwareCatalog;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.HttpOverrides;

var bootstrapManagement = args.Length == 2 && args[0] == "--bootstrap-management-admin" ? args[1] : null;
var createSigningKey = args.Length == 1 && args[0] == "--create-management-signing-key";
var builder = WebApplication.CreateBuilder(bootstrapManagement is null && !createSigningKey ? args : []);

builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.AddServerHeader = false;
    // Agents send at most 4 MB of JSON; the limit also caps the size after gzip decompression.
    kestrel.Limits.MaxRequestBodySize = 8 * 1024 * 1024;
    kestrel.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(30);
});

builder.Services.Configure<ServerOptions>(builder.Configuration.GetSection(ServerOptions.SectionName));
var serverOptions = builder.Configuration.GetSection(ServerOptions.SectionName).Get<ServerOptions>() ?? new ServerOptions();

builder.Services.AddDbContext<ServerDbContext>((services, options) =>
{
    var connectionString = services.GetRequiredService<IConfiguration>().GetConnectionString("LabMonitor");
    options.UseNpgsql(string.IsNullOrWhiteSpace(connectionString)
        ? throw new InvalidOperationException("ConnectionStrings:LabMonitor is not configured.")
        : connectionString);
});

var dataProtection = builder.Services.AddDataProtection().SetApplicationName("LabMonitor.Server");
if (!string.IsNullOrWhiteSpace(serverOptions.KeysDirectory))
{
    dataProtection.PersistKeysToFileSystem(new DirectoryInfo(serverOptions.KeysDirectory));
}

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(DashboardAuth.ConfigureCookie);
builder.Services.AddAuthorization(options =>
{
    foreach (var permission in ManagementPermissions.All)
        options.AddPolicy(permission, policy => policy.RequireAuthenticatedUser().AddRequirements(new ManagementPermissionRequirement(permission)));
});
builder.Services.AddScoped<IAuthorizationHandler, ManagementPermissionHandler>();
builder.Services.AddScoped<ManagementKeyStore>();
builder.Services.AddScoped<ManagementDispatch>();
builder.Services.AddRequestDecompression();
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
    options.KnownProxies.Add(IPAddress.Loopback);
    options.KnownProxies.Add(IPAddress.IPv6Loopback);
    options.ForwardLimit = 1;
});
builder.Services.AddRateLimiter(limiter =>
{
    limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    limiter.OnRejected = (context, _) =>
    {
        context.HttpContext.Response.Headers.RetryAfter = "60";
        return ValueTask.CompletedTask;
    };
    limiter.AddPolicy(AgentEndpoints.EnrollRateLimitPolicy, http => PerClientIp(http, Options(http).EnrollPermitsPerMinute));
    limiter.AddPolicy(DashboardAuth.LoginRateLimitPolicy, http => PerClientIp(http, Options(http).LoginPermitsPerMinute));
});
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHostedService<RetentionService>();
builder.Services.AddHostedService<FleetAvailabilityService>();
builder.Services.AddHostedService<CatalogAnalysisService>();
builder.Services.AddSingleton<LabMonitor.Server.SoftwareCatalog.ClamAvScanner>();
builder.Services.AddSingleton<LabMonitor.Server.SoftwareCatalog.InstallerSecurity>();
builder.Services.AddScoped<LabMonitor.Server.SoftwareCatalog.PackageLifecycle>();
builder.Services.AddScoped<RemoteOperations>();
builder.Services.AddScoped<Deployments>();
builder.Services.AddScoped<Rollouts>();
builder.Services.AddHostedService<RolloutWorker>();
builder.Services.AddHealthChecks().AddDbContextCheck<ServerDbContext>();

var app = builder.Build();

app.UseForwardedHeaders();
app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers.XContentTypeOptions = "nosniff";
    headers.XFrameOptions = "DENY";
    headers["Referrer-Policy"] = "no-referrer";
    headers.ContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; " +
        "object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";
    await next();
});

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

app.UseRequestDecompression();
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = context =>
    {
        // Vite gives assets content-hashed names; index.html must always be revalidated.
        context.Context.Response.Headers.CacheControl = context.Context.Request.Path.StartsWithSegments("/assets")
            ? "public, max-age=31536000, immutable"
            : "no-cache";
    },
});
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapHealthChecks("/healthz");
app.MapAgentEndpoints();
app.MapManagementAgentEndpoints();

var dashboard = app.MapGroup("/api/ui").RequireAuthorization().AddEndpointFilter<RequestHeaderFilter>();
dashboard.MapDashboardAuthEndpoints();
dashboard.MapDashboardEndpoints();
dashboard.MapAdminEndpoints();
dashboard.MapManagementEndpoints();
dashboard.MapCatalogEndpoints();
dashboard.MapPackageEndpoints();
dashboard.MapDeploymentEndpoints();

// Unknown API routes must never fall through to index.html: agents treat any 2xx as delivered.
app.Map("/api/{**rest}", () => Results.NotFound());
app.MapFallbackToFile("index.html", new StaticFileOptions
{
    OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache",
});

if (createSigningKey)
{
    // Local operator command: creates a Pending key. Activation happens separately, after the
    // public key has been installed in the agents' protected configuration.
    await using var scope = app.Services.CreateAsyncScope();
    try
    {
        var key = await scope.ServiceProvider.GetRequiredService<ManagementKeyStore>().CreateAsync("local-operator", CancellationToken.None);
        Console.WriteLine($"Created pending management signing key {key.KeyId}.");
        Console.WriteLine("Public key for the agents' Management:TrustedSigningKeys setting:");
        Console.WriteLine(Convert.ToBase64String(key.PublicKey));
    }
    catch (InvalidOperationException ex)
    {
        Console.Error.WriteLine($"Signing key not created: {ex.Message}");
        Environment.ExitCode = 1;
    }
    return;
}

if (bootstrapManagement is not null)
{
    var username = DashboardAuth.NormalizeUsername(bootstrapManagement);
    await using var scope = app.Services.CreateAsyncScope();
    var roles = new ManagementRoles(scope.ServiceProvider.GetRequiredService<ServerDbContext>(), scope.ServiceProvider.GetRequiredService<TimeProvider>());
    if (username is null || !await roles.BootstrapAsync(username, CancellationToken.None))
    {
        Console.Error.WriteLine("Management bootstrap failed: user missing or a management administrator already exists.");
        Environment.ExitCode = 1;
        return;
    }
    Console.WriteLine("Management administrator provisioned; execution remains disabled.");
    return;
}
await DatabaseInitializer.InitializeAsync(app.Services, app.Lifetime.ApplicationStopping);
await app.RunAsync();

static ServerOptions Options(HttpContext http) => http.RequestServices.GetRequiredService<IOptions<ServerOptions>>().Value;

static RateLimitPartition<string> PerClientIp(HttpContext http, int permitsPerMinute) =>
    RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = permitsPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });

public partial class Program;
