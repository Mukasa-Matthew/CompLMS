using LabMonitor.Core.Collectors;
using LabMonitor.Core.Models;
using LabMonitor.Core.Services;
using LabMonitor.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace LabMonitor.Tests.Telemetry;

public class PerformanceSamplerTests
{
    [Fact]
    public void First_sample_without_prime_has_no_cpu_value_rather_than_a_fake_one()
    {
        var metrics = new FakeSystemMetrics().EnqueueCpu(new CpuTimes(0, 0, 0));

        var sample = CreateSampler(metrics).Sample();

        Assert.Null(sample.CpuPercent);
    }

    [Fact]
    public void Cpu_is_averaged_between_consecutive_samples()
    {
        var metrics = new FakeSystemMetrics().EnqueueCpu(
            new CpuTimes(0, 1000, 0),
            new CpuTimes(500, 2000, 0),     // 1000 elapsed, 500 idle  => 50%
            new CpuTimes(1400, 3000, 0));   // 1000 elapsed, 900 idle  => 10%
        var sampler = CreateSampler(metrics);

        sampler.Prime();
        var first = sampler.Sample();
        var second = sampler.Sample();

        Assert.Equal(50.0, first.CpuPercent);
        Assert.Equal(10.0, second.CpuPercent);
    }

    [Fact]
    public void Memory_disk_and_uptime_are_included()
    {
        var metrics = new FakeSystemMetrics { Memory = new MemoryStatus(8UL << 30, 2UL << 30), Uptime = TimeSpan.FromMinutes(90) };
        var volumes = new FakeVolumeProvider(new VolumeInfo { Name = "C:\\", TotalBytes = 1000, FreeBytes = 250, UsedBytes = 750, UsagePercent = 75 });
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.Zero));

        var sample = new PerformanceSampler(metrics, volumes, time, NullLogger<PerformanceSampler>.Instance).Sample();

        Assert.Equal(75.0, sample.MemoryUsagePercent);
        Assert.Equal(2UL << 30, sample.MemoryAvailableBytes);
        Assert.Equal(5400, sample.UptimeSeconds);
        Assert.Equal(time.GetUtcNow(), sample.TimestampUtc);
        var disk = Assert.Single(sample.Disks);
        Assert.Equal(250UL, disk.FreeBytes);
    }

    [Fact]
    public void Unavailable_counters_produce_nulls_not_exceptions()
    {
        var metrics = new FakeSystemMetrics { Memory = null };

        var sample = CreateSampler(metrics).Sample();

        Assert.Null(sample.MemoryTotalBytes);
        Assert.Null(sample.MemoryUsagePercent);
        Assert.Null(sample.CpuPercent);
    }

    private static PerformanceSampler CreateSampler(FakeSystemMetrics metrics) =>
        new(metrics, new FakeVolumeProvider(), TimeProvider.System, NullLogger<PerformanceSampler>.Instance);
}
