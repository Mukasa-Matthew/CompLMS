namespace LabMonitor.DevReceiver;

/// <summary>
/// Makes the receiver answer agent requests with an error, to exercise the agent's
/// queueing, backoff and recovery. Set at startup (--Simulate:StatusCode=503) or at
/// runtime through the loopback-only /dev/simulate endpoint.
/// </summary>
internal sealed class FailureSimulation
{
    private readonly Lock _gate = new();
    private int _statusCode;
    private int? _retryAfterSeconds;

    public FailureSimulation(IConfiguration configuration)
    {
        Set(configuration.GetValue("Simulate:StatusCode", 0), configuration.GetValue<int?>("Simulate:RetryAfterSeconds"));
    }

    public (int StatusCode, int? RetryAfterSeconds) Current
    {
        get
        {
            lock (_gate)
            {
                return (_statusCode, _retryAfterSeconds);
            }
        }
    }

    public bool IsActive => Current.StatusCode != 0;

    public void Set(int statusCode, int? retryAfterSeconds)
    {
        if (statusCode != 0 && statusCode is < 400 or > 599)
        {
            throw new ArgumentOutOfRangeException(nameof(statusCode), "Simulated status must be 400-599 (or 0 to disable).");
        }

        lock (_gate)
        {
            _statusCode = statusCode;
            _retryAfterSeconds = statusCode == 0 ? null : retryAfterSeconds;
        }
    }
}
