using LabMonitor.Core.Configuration;

namespace LabMonitor.Tests.Configuration;

public class AgentOptionsValidatorTests
{
    [Fact]
    public void Defaults_are_valid()
    {
        Assert.Empty(AgentOptionsValidator.GetFailures(new AgentOptions()));
    }

    [Fact]
    public void Empty_server_url_is_allowed_so_agent_can_queue_until_configured()
    {
        var options = new AgentOptions { ServerUrl = "" };
        Assert.Empty(AgentOptionsValidator.GetFailures(options));
    }

    [Theory]
    [InlineData("https://labmonitor.school.edu/")]
    [InlineData("https://labmonitor.school.edu:8443/api-root/")]
    public void Https_server_url_is_valid(string url)
    {
        Assert.Empty(AgentOptionsValidator.GetFailures(new AgentOptions { ServerUrl = url }));
    }

    [Theory]
    [InlineData("http://labmonitor.school.edu/")]
    [InlineData("http://localhost:5080/")]
    [InlineData("ftp://labmonitor.school.edu/")]
    [InlineData("not a url")]
    [InlineData("/relative/path")]
    public void Production_rejects_non_https_urls(string url)
    {
        var failures = AgentOptionsValidator.GetFailures(new AgentOptions { ServerUrl = url });
        Assert.Contains(failures, f => f.Contains("ServerUrl", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("http://localhost:5080/")]
    [InlineData("http://127.0.0.1:5080/")]
    [InlineData("http://[::1]:5080/")]
    public void Development_allows_http_for_loopback_only(string url)
    {
        var options = new AgentOptions { Environment = "Development", ServerUrl = url };
        Assert.Empty(AgentOptionsValidator.GetFailures(options));
    }

    [Fact]
    public void Development_rejects_http_for_remote_hosts()
    {
        var options = new AgentOptions { Environment = "Development", ServerUrl = "http://10.0.0.5/" };
        Assert.NotEmpty(AgentOptionsValidator.GetFailures(options));
    }

    [Theory]
    [InlineData("https://user:password@labmonitor.school.edu/")]
    [InlineData("https://labmonitor.school.edu/?token=abc")]
    public void Server_url_must_not_embed_credentials_or_query(string url)
    {
        Assert.NotEmpty(AgentOptionsValidator.GetFailures(new AgentOptions { ServerUrl = url }));
    }

    [Fact]
    public void Intervals_out_of_range_are_rejected()
    {
        var options = new AgentOptions
        {
            HeartbeatInterval = TimeSpan.FromSeconds(1),
            TelemetryInterval = TimeSpan.FromHours(5),
            RequestTimeout = TimeSpan.Zero,
        };

        var failures = AgentOptionsValidator.GetFailures(options);

        Assert.Contains(failures, f => f.StartsWith("HeartbeatInterval", StringComparison.Ordinal));
        Assert.Contains(failures, f => f.StartsWith("TelemetryInterval", StringComparison.Ordinal));
        Assert.Contains(failures, f => f.StartsWith("RequestTimeout", StringComparison.Ordinal));
    }

    [Fact]
    public void Retry_max_delay_must_not_be_less_than_base_delay()
    {
        var options = new AgentOptions
        {
            Retry = new RetryOptions { BaseDelay = TimeSpan.FromMinutes(2), MaxDelay = TimeSpan.FromMinutes(1) },
        };

        Assert.Contains(AgentOptionsValidator.GetFailures(options), f => f.Contains("Retry.MaxDelay", StringComparison.Ordinal));
    }

    [Fact]
    public void Queue_limits_must_be_bounded()
    {
        var options = new AgentOptions
        {
            Queue = new QueueOptions { MaxItems = 0, MaxTotalBytes = long.MaxValue },
        };

        var failures = AgentOptionsValidator.GetFailures(options);

        Assert.Contains(failures, f => f.StartsWith("Queue.MaxItems", StringComparison.Ordinal));
        Assert.Contains(failures, f => f.StartsWith("Queue.MaxTotalBytes", StringComparison.Ordinal));
    }

    [Fact]
    public void Unknown_log_level_and_format_are_rejected()
    {
        var options = new AgentOptions
        {
            Logging = new LogOptions { MinimumLevel = "Chatty", Format = "Xml" },
        };

        var failures = AgentOptionsValidator.GetFailures(options);

        Assert.Contains(failures, f => f.StartsWith("Logging.MinimumLevel", StringComparison.Ordinal));
        Assert.Contains(failures, f => f.StartsWith("Logging.Format", StringComparison.Ordinal));
    }

    [Fact]
    public void Missing_sections_are_reported_instead_of_throwing()
    {
        var options = new AgentOptions { Retry = null!, Queue = null!, Logging = null!, Software = null! };

        var failures = AgentOptionsValidator.GetFailures(options);

        Assert.Equal(4, failures.Count);
    }
}
