using System.Net;
using Microsoft.Extensions.Options;

namespace LabMonitor.Core.Configuration;

public sealed class AgentOptionsValidator : IValidateOptions<AgentOptions>
{
    private static readonly string[] LogLevels = ["Verbose", "Debug", "Information", "Warning", "Error", "Fatal"];
    private static readonly string[] LogFormats = ["Text", "Json"];

    public ValidateOptionsResult Validate(string? name, AgentOptions options)
    {
        var failures = GetFailures(options);
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    public static IReadOnlyList<string> GetFailures(AgentOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();

        ValidateServerUrl(options, failures);

        Range(failures, nameof(options.HeartbeatInterval), options.HeartbeatInterval, TimeSpan.FromSeconds(10), TimeSpan.FromHours(1));
        Range(failures, nameof(options.TelemetryInterval), options.TelemetryInterval, TimeSpan.FromSeconds(10), TimeSpan.FromHours(1));
        Range(failures, nameof(options.HardwareInventoryInterval), options.HardwareInventoryInterval, TimeSpan.FromMinutes(1), TimeSpan.FromDays(7));
        Range(failures, nameof(options.SoftwareInventoryInterval), options.SoftwareInventoryInterval, TimeSpan.FromMinutes(1), TimeSpan.FromDays(7));
        Range(failures, nameof(options.InventoryResendInterval), options.InventoryResendInterval, TimeSpan.FromMinutes(1), TimeSpan.FromDays(30));
        Range(failures, nameof(options.StartupJitter), options.StartupJitter, TimeSpan.Zero, TimeSpan.FromHours(1));
        Range(failures, nameof(options.RequestTimeout), options.RequestTimeout, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(5));
        Range(failures, nameof(options.MaxRequestBodyBytes), options.MaxRequestBodyBytes, 64 * 1024, 50 * 1024 * 1024);

        var retry = options.Retry;
        if (retry is null)
        {
            failures.Add("Retry section is required.");
        }
        else
        {
            Range(failures, "Retry.BaseDelay", retry.BaseDelay, TimeSpan.FromMilliseconds(100), TimeSpan.FromMinutes(5));
            Range(failures, "Retry.MaxDelay", retry.MaxDelay, TimeSpan.FromSeconds(1), TimeSpan.FromHours(1));
            if (retry.MaxDelay < retry.BaseDelay)
            {
                failures.Add("Retry.MaxDelay must be greater than or equal to Retry.BaseDelay.");
            }
        }

        var queue = options.Queue;
        if (queue is null)
        {
            failures.Add("Queue section is required.");
        }
        else
        {
            Range(failures, "Queue.MaxItems", queue.MaxItems, 10, 100_000);
            Range(failures, "Queue.MaxTotalBytes", queue.MaxTotalBytes, 1L * 1024 * 1024, 1024L * 1024 * 1024);
            Range(failures, "Queue.TelemetryRetention", queue.TelemetryRetention, TimeSpan.FromMinutes(5), TimeSpan.FromDays(30));
            Range(failures, "Queue.InventoryRetention", queue.InventoryRetention, TimeSpan.FromHours(1), TimeSpan.FromDays(90));
            Range(failures, "Queue.MaxTelemetryBatchSize", queue.MaxTelemetryBatchSize, 1, 1000);
        }

        var logging = options.Logging;
        if (logging is null)
        {
            failures.Add("Logging section is required.");
        }
        else
        {
            if (!LogLevels.Contains(logging.MinimumLevel, StringComparer.OrdinalIgnoreCase))
            {
                failures.Add($"Logging.MinimumLevel must be one of: {string.Join(", ", LogLevels)}.");
            }

            if (!LogFormats.Contains(logging.Format, StringComparer.OrdinalIgnoreCase))
            {
                failures.Add($"Logging.Format must be one of: {string.Join(", ", LogFormats)}.");
            }

            Range(failures, "Logging.RetainedFileCount", logging.RetainedFileCount, 1, 365);
            Range(failures, "Logging.FileSizeLimitBytes", logging.FileSizeLimitBytes, 1L * 1024 * 1024, 1024L * 1024 * 1024);
        }

        if (options.Software is null)
        {
            failures.Add("Software section is required.");
        }

        return failures;
    }

    private static void ValidateServerUrl(AgentOptions options, List<string> failures)
    {
        if (string.IsNullOrWhiteSpace(options.ServerUrl))
        {
            return; // Not configured yet: the agent collects and queues but does not send.
        }

        if (!Uri.TryCreate(options.ServerUrl, UriKind.Absolute, out var uri))
        {
            failures.Add("ServerUrl must be an absolute URL.");
            return;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            failures.Add("ServerUrl must not contain credentials.");
        }

        if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            failures.Add("ServerUrl must not contain a query string or fragment.");
        }

        if (uri.Scheme == Uri.UriSchemeHttps)
        {
            return;
        }

        if (uri.Scheme == Uri.UriSchemeHttp && options.IsDevelopment && IsLoopback(uri))
        {
            return; // Plain HTTP is tolerated only for a local development server.
        }

        failures.Add(options.IsDevelopment
            ? "ServerUrl must use https (http is only allowed for localhost in Development)."
            : "ServerUrl must use https.");
    }

    private static bool IsLoopback(Uri uri) =>
        uri.IsLoopback
        || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)
        || (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip));

    private static void Range<T>(List<string> failures, string name, T value, T min, T max)
        where T : IComparable<T>
    {
        if (value.CompareTo(min) < 0 || value.CompareTo(max) > 0)
        {
            failures.Add($"{name} must be between {min} and {max} (was {value}).");
        }
    }
}
