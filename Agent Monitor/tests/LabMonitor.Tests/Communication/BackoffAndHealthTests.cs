using LabMonitor.Core.Communication;
using LabMonitor.Core.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace LabMonitor.Tests.Communication;

public class BackoffAndHealthTests
{
    private static readonly TimeSpan Base = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Max = TimeSpan.FromMinutes(10);

    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 10)]
    [InlineData(3, 20)]
    [InlineData(5, 80)]
    [InlineData(8, 600)]   // 640 capped at 600
    [InlineData(50, 600)]  // no overflow for long outages
    public void Ceiling_grows_exponentially_and_is_capped(int failures, int expectedSeconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), new ExponentialBackoff(Base, Max).GetCeiling(failures));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.5)]
    [InlineData(0.999999)]
    public void Delay_is_jittered_within_half_ceiling_and_ceiling(double random)
    {
        var backoff = new ExponentialBackoff(Base, Max, () => random);

        for (var failures = 1; failures <= 12; failures++)
        {
            var ceiling = backoff.GetCeiling(failures);
            var delay = backoff.GetDelay(failures);
            Assert.InRange(delay, ceiling / 2, ceiling);
        }
    }

    [Fact]
    public void Jitter_spreads_agents_apart()
    {
        var random = new Random(42);
        var backoff = new ExponentialBackoff(Base, Max, random.NextDouble);

        var delays = Enumerable.Range(0, 200).Select(_ => backoff.GetDelay(6)).Distinct().Count();

        Assert.True(delays > 150, "Delays for many agents should differ.");
    }

    [Fact]
    public void No_failures_means_no_delay()
    {
        Assert.Equal(TimeSpan.Zero, new ExponentialBackoff(Base, Max).GetDelay(0));
    }

    [Fact]
    public void Invalid_configuration_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ExponentialBackoff(TimeSpan.Zero, Max));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ExponentialBackoff(Max, Base));
    }

    [Fact]
    public void Health_blocks_attempts_until_backoff_elapses_then_allows_retry()
    {
        var time = new FakeTimeProvider();
        var health = CreateHealth(time, random: 0.0); // delay = ceiling / 2

        Assert.True(health.CanAttempt());
        health.RecordFailure(ApiResult.Transient("down"));   // ceiling 5 s => 2.5 s

        Assert.False(health.CanAttempt());
        time.Advance(TimeSpan.FromSeconds(2));
        Assert.False(health.CanAttempt());
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(health.CanAttempt());

        health.RecordFailure(ApiResult.Transient("down"));   // ceiling 10 s => 5 s
        Assert.Equal(TimeSpan.FromSeconds(5), health.TimeUntilNextAttempt());
    }

    [Fact]
    public void Retry_after_extends_backoff_but_never_beyond_max_delay()
    {
        var time = new FakeTimeProvider();
        var health = CreateHealth(time, random: 0.0);

        health.RecordFailure(ApiResult.Transient("busy", 503, TimeSpan.FromMinutes(2)));
        Assert.Equal(TimeSpan.FromMinutes(2), health.TimeUntilNextAttempt());

        health.RecordSuccess();
        health.RecordFailure(ApiResult.Transient("busy", 503, TimeSpan.FromHours(1)));
        Assert.Equal(Max, health.TimeUntilNextAttempt());
    }

    [Fact]
    public void Success_resets_state_and_raises_restored_once()
    {
        var time = new FakeTimeProvider();
        var health = CreateHealth(time, random: 0.5);
        var restoredCount = 0;
        health.Restored += () => restoredCount++;

        health.RecordSuccess();
        Assert.Equal(0, restoredCount);

        health.RecordFailure(ApiResult.Transient("down"));
        health.RecordFailure(ApiResult.Transient("down"));
        Assert.Equal(2, health.ConsecutiveFailures);

        health.RecordSuccess();
        Assert.Equal(1, restoredCount);
        Assert.True(health.IsOnline);
        Assert.True(health.CanAttempt());
    }

    [Fact]
    public void Rejections_and_missing_configuration_are_not_connectivity_failures()
    {
        var health = CreateHealth(new FakeTimeProvider(), random: 0.5);

        health.RecordFailure(ApiResult.Rejected("bad request", 400));
        health.RecordFailure(ApiResult.NotConfigured());

        Assert.True(health.IsOnline);
        Assert.True(health.CanAttempt());
    }

    internal static ConnectionHealth CreateHealth(TimeProvider time, double random) =>
        new(
            Options.Create(new AgentOptions { Retry = new RetryOptions { BaseDelay = Base, MaxDelay = Max } }),
            time,
            NullLogger<ConnectionHealth>.Instance,
            () => random);
}
