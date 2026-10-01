namespace LabMonitor.Core.Communication;

/// <summary>
/// Bounded exponential backoff with "equal jitter": for the n-th consecutive failure the
/// ceiling is min(max, base * 2^(n-1)) and the delay is uniformly random in [ceiling/2, ceiling).
/// The random half spreads hundreds of agents apart after a shared outage; the fixed half
/// guarantees a minimum wait so the server is never hammered.
/// </summary>
public sealed class ExponentialBackoff
{
    private readonly TimeSpan _baseDelay;
    private readonly TimeSpan _maxDelay;
    private readonly Func<double> _random;

    public ExponentialBackoff(TimeSpan baseDelay, TimeSpan maxDelay, Func<double>? random = null)
    {
        if (baseDelay <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(baseDelay), "Base delay must be positive.");
        }

        if (maxDelay < baseDelay)
        {
            throw new ArgumentOutOfRangeException(nameof(maxDelay), "Max delay must be at least the base delay.");
        }

        _baseDelay = baseDelay;
        _maxDelay = maxDelay;
        _random = random ?? Random.Shared.NextDouble;
    }

    public TimeSpan GetCeiling(int consecutiveFailures)
    {
        if (consecutiveFailures <= 0)
        {
            return TimeSpan.Zero;
        }

        var exponent = Math.Min(consecutiveFailures - 1, 30);
        var ceilingMs = Math.Min(_maxDelay.TotalMilliseconds, _baseDelay.TotalMilliseconds * Math.Pow(2, exponent));
        return TimeSpan.FromMilliseconds(ceilingMs);
    }

    public TimeSpan GetDelay(int consecutiveFailures)
    {
        var ceiling = GetCeiling(consecutiveFailures);
        if (ceiling == TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        var random = Math.Clamp(_random(), 0.0, 1.0);
        return TimeSpan.FromMilliseconds((ceiling.TotalMilliseconds / 2) + (random * ceiling.TotalMilliseconds / 2));
    }
}
