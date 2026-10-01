using LabMonitor.Core.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LabMonitor.Core.Communication;

/// <summary>
/// Shared view of server reachability. Every sender consults <see cref="CanAttempt"/>, so
/// after a failure the whole agent (heartbeat, telemetry, inventory, queue) backs off together.
/// Logs one warning when an outage starts and one information entry when it ends,
/// instead of an error per attempt.
/// </summary>
public sealed class ConnectionHealth
{
    private const int ReminderEveryFailures = 20;

    private readonly ExponentialBackoff _backoff;
    private readonly TimeSpan _maxDelay;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ConnectionHealth> _logger;
    private readonly Lock _gate = new();

    private int _consecutiveFailures;
    private DateTimeOffset _nextAttemptUtc = DateTimeOffset.MinValue;
    private DateTimeOffset? _outageStartedUtc;
    private DateTimeOffset? _lastSuccessUtc;

    public ConnectionHealth(IOptions<AgentOptions> options, TimeProvider timeProvider, ILogger<ConnectionHealth> logger)
        : this(options, timeProvider, logger, random: null)
    {
    }

    internal ConnectionHealth(IOptions<AgentOptions> options, TimeProvider timeProvider, ILogger<ConnectionHealth> logger, Func<double>? random)
    {
        var retry = options.Value.Retry;
        _backoff = new ExponentialBackoff(retry.BaseDelay, retry.MaxDelay, random);
        _maxDelay = retry.MaxDelay;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>Raised (outside the lock) when the first success follows one or more failures.</summary>
    public event Action? Restored;

    public int ConsecutiveFailures
    {
        get
        {
            lock (_gate)
            {
                return _consecutiveFailures;
            }
        }
    }

    public bool IsOnline => ConsecutiveFailures == 0;

    public DateTimeOffset? LastSuccessUtc
    {
        get
        {
            lock (_gate)
            {
                return _lastSuccessUtc;
            }
        }
    }

    public bool CanAttempt()
    {
        lock (_gate)
        {
            return _timeProvider.GetUtcNow() >= _nextAttemptUtc;
        }
    }

    public TimeSpan TimeUntilNextAttempt()
    {
        lock (_gate)
        {
            var remaining = _nextAttemptUtc - _timeProvider.GetUtcNow();
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }
    }

    public void RecordSuccess()
    {
        bool restored;
        lock (_gate)
        {
            restored = _consecutiveFailures > 0;
            if (restored)
            {
                var outage = _timeProvider.GetUtcNow() - (_outageStartedUtc ?? _timeProvider.GetUtcNow());
                _logger.LogInformation(
                    "Server communication restored after {Outage} and {Failures} failed attempt(s). Sending queued data.",
                    outage,
                    _consecutiveFailures);
            }

            _consecutiveFailures = 0;
            _lastSuccessUtc = _timeProvider.GetUtcNow();
            _nextAttemptUtc = DateTimeOffset.MinValue;
            _outageStartedUtc = null;
        }

        if (restored)
        {
            Restored?.Invoke();
        }
    }

    public void RecordFailure(ApiResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Outcome is ApiOutcome.Success or ApiOutcome.NotConfigured or ApiOutcome.Rejected)
        {
            return; // Not a connectivity problem.
        }

        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow();
            _consecutiveFailures++;
            _outageStartedUtc ??= now;

            var delay = _backoff.GetDelay(_consecutiveFailures);
            if (result.RetryAfter is { } retryAfter && retryAfter > delay)
            {
                delay = retryAfter > _maxDelay ? _maxDelay : retryAfter;
            }

            _nextAttemptUtc = now + delay;

            if (_consecutiveFailures == 1)
            {
                if (result.Outcome == ApiOutcome.AuthenticationFailure)
                {
                    _logger.LogError("Server rejected this device's credentials ({Detail}). Data is kept locally; retrying in {Delay}.", result.Detail, delay);
                }
                else
                {
                    _logger.LogWarning("Server communication failed: {Detail}. Data is queued locally; retrying in {Delay}.", result.Detail, delay);
                }
            }
            else if (_consecutiveFailures % ReminderEveryFailures == 0)
            {
                _logger.LogWarning(
                    "Server still unreachable after {Failures} attempts since {OutageStartedUtc:o}: {Detail}. Next attempt in {Delay}.",
                    _consecutiveFailures,
                    _outageStartedUtc,
                    result.Detail,
                    delay);
            }
            else
            {
                _logger.LogDebug("Attempt {Failures} failed: {Detail}. Next attempt in {Delay}.", _consecutiveFailures, result.Detail, delay);
            }
        }
    }
}
