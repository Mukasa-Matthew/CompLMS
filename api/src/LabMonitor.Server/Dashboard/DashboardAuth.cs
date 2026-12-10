using System.Security.Claims;
using System.Security.Cryptography;
using LabMonitor.Server.Data;
using LabMonitor.Server.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LabMonitor.Server.Dashboard;

public static class DashboardAuth
{
    public const string CookieName = "__Host-labmonitor";
    public const string LoginRateLimitPolicy = "dashboard-login";
    public const string StampClaim = "labmonitor:stamp";

    /// <summary>
    /// Header required on every state-changing dashboard request. Browsers cannot add it to
    /// cross-site requests without a CORS preflight, which this server never allows.
    /// </summary>
    public const string RequestHeader = "X-LabMonitor-Request";

    public const int MinPasswordLength = 12;

    private static readonly PasswordHasher<AdminUser> Hasher = new();

    // Verified when the user does not exist, so response time does not reveal valid usernames.
    private static readonly AdminUser DummyUser = new() { Username = "", PasswordHash = "", SecurityStamp = "" };
    private static readonly string DummyHash = Hasher.HashPassword(DummyUser, RandomNumberGenerator.GetHexString(32));

    public static void ConfigureCookie(CookieAuthenticationOptions options)
    {
        options.Cookie.Name = CookieName;
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.Path = "/";
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
        options.Events.OnValidatePrincipal = ValidateSessionAsync;
    }

    public static string HashPassword(AdminUser user, string password) => Hasher.HashPassword(user, password);

    public static string NewSecurityStamp() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    public static string? ValidatePassword(string? password) =>
        password is null || password.Length < MinPasswordLength
            ? $"Password must be at least {MinPasswordLength} characters."
            : password.Length > 200 ? "Password is too long." : null;

    public static string? NormalizeUsername(string? username)
    {
        var cleaned = Text.Clean(username, 50)?.ToLowerInvariant();
        return cleaned is not null && cleaned.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') ? cleaned : null;
    }

    public static string CurrentUsername(this ClaimsPrincipal user) => user.Identity?.Name ?? "unknown";

    public static void MapDashboardAuthEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/auth/login", LoginAsync).AllowAnonymous().RequireRateLimiting(LoginRateLimitPolicy);
        api.MapPost("/auth/logout", async (HttpContext http) =>
        {
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.NoContent();
        }).AllowAnonymous();
        api.MapGet("/auth/me", (ClaimsPrincipal user) => Results.Ok(new { username = user.CurrentUsername() }));
        api.MapPost("/auth/change-password", ChangePasswordAsync);
    }

    public sealed record LoginRequest(string? Username, string? Password);

    public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);

    private static async Task<IResult> LoginAsync([FromBody] LoginRequest request, HttpContext http, ServerDbContext db, TimeProvider time, ILoggerFactory loggers)
    {
        var username = NormalizeUsername(request.Username);
        var user = username is null ? null : await db.AdminUsers.FirstOrDefaultAsync(u => u.Username == username, http.RequestAborted);
        var password = request.Password ?? "";
        bool verified;
        if (user is null)
        {
            Hasher.VerifyHashedPassword(DummyUser, DummyHash, password);
            verified = false;
        }
        else
        {
            verified = Hasher.VerifyHashedPassword(user, user.PasswordHash, password) != PasswordVerificationResult.Failed;
        }

        var now = time.GetUtcNow();
        if (!verified || user is null)
        {
            loggers.CreateLogger("LabMonitor.Server.Dashboard").LogWarning(
                "Failed dashboard sign-in for {Username} from {RemoteIp}.", username ?? "(invalid)", http.Connection.RemoteIpAddress);
            db.Audit(now, username ?? "(invalid)", "admin.login-failed", detail: http.Connection.RemoteIpAddress?.ToString());
            await db.SaveChangesAsync(http.RequestAborted);
            return Results.Unauthorized();
        }

        user.LastLoginAt = now;
        db.Audit(now, user.Username, "admin.login", detail: http.Connection.RemoteIpAddress?.ToString());
        await db.SaveChangesAsync(http.RequestAborted);

        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim(ClaimTypes.Name, user.Username),
                new Claim(StampClaim, user.SecurityStamp),
            ],
            CookieAuthenticationDefaults.AuthenticationScheme);
        await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
        return Results.Ok(new { username = user.Username });
    }

    private static async Task<IResult> ChangePasswordAsync([FromBody] ChangePasswordRequest request, HttpContext http, ServerDbContext db, TimeProvider time)
    {
        var user = await FindCurrentUserAsync(http, db);
        if (user is null)
        {
            return Results.Unauthorized();
        }

        if (Hasher.VerifyHashedPassword(user, user.PasswordHash, request.CurrentPassword ?? "") == PasswordVerificationResult.Failed)
        {
            return Results.BadRequest(new { error = "Current password is incorrect." });
        }

        if (ValidatePassword(request.NewPassword) is { } problem)
        {
            return Results.BadRequest(new { error = problem });
        }

        user.PasswordHash = HashPassword(user, request.NewPassword!);
        user.SecurityStamp = NewSecurityStamp();
        db.Audit(time.GetUtcNow(), user.Username, "admin.password-changed");
        await db.SaveChangesAsync(http.RequestAborted);

        // Other sessions are now invalid; sign this one in again with the new stamp.
        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim(ClaimTypes.Name, user.Username),
                new Claim(StampClaim, user.SecurityStamp),
            ],
            CookieAuthenticationDefaults.AuthenticationScheme);
        await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
        return Results.NoContent();
    }

    private static async Task<AdminUser?> FindCurrentUserAsync(HttpContext http, ServerDbContext db) =>
        Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
            ? await db.AdminUsers.FirstOrDefaultAsync(u => u.Id == id, http.RequestAborted)
            : null;

    private static async Task ValidateSessionAsync(CookieValidatePrincipalContext context)
    {
        var principal = context.Principal;
        var stamp = principal?.FindFirstValue(StampClaim);
        var db = context.HttpContext.RequestServices.GetRequiredService<ServerDbContext>();
        var valid = Guid.TryParse(principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
                    && stamp is not null
                    && await db.AdminUsers.AnyAsync(u => u.Id == id && u.SecurityStamp == stamp, context.HttpContext.RequestAborted);
        if (!valid)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        }
    }
}

/// <summary>Rejects state-changing dashboard requests that lack <see cref="DashboardAuth.RequestHeader"/>.</summary>
public sealed class RequestHeaderFilter : IEndpointFilter
{
    public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var request = context.HttpContext.Request;
        if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method)
            && request.Headers[DashboardAuth.RequestHeader] != "1")
        {
            return ValueTask.FromResult<object?>(Results.BadRequest(new { error = $"Missing {DashboardAuth.RequestHeader} header." }));
        }

        return next(context);
    }
}
