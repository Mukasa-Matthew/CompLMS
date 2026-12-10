using LabMonitor.Core.Communication;
using LabMonitor.Core.Contracts;

namespace LabMonitor.Tests.TestSupport;

/// <summary>Scriptable API client: returns <see cref="NextResult"/> and records what was sent.</summary>
internal sealed class FakeApiClient : IAgentApiClient
{
    public Func<object, ApiResult> NextResult { get; set; } = _ => ApiResult.Success(200);

    public List<HeartbeatRequest> Heartbeats { get; } = [];

    public List<InventoryReport> Inventories { get; } = [];

    public List<TelemetryReport> Telemetry { get; } = [];

    public int Calls => Heartbeats.Count + Inventories.Count + Telemetry.Count;

    public void Online() => NextResult = _ => ApiResult.Success(200);

    public void Offline() => NextResult = _ => ApiResult.Transient("Connection failed (server unreachable or refused)");

    public Task<ApiResult> SendHeartbeatAsync(HeartbeatRequest request, CancellationToken cancellationToken)
    {
        var result = NextResult(request);
        if (result.IsSuccess)
        {
            Heartbeats.Add(request);
        }

        return Task.FromResult(result);
    }

    public Task<ApiResult> SendInventoryAsync(InventoryReport report, CancellationToken cancellationToken)
    {
        var result = NextResult(report);
        if (result.IsSuccess)
        {
            Inventories.Add(report);
        }

        return Task.FromResult(result);
    }

    public Task<ApiResult> SendTelemetryAsync(TelemetryReport report, CancellationToken cancellationToken)
    {
        var result = NextResult(report);
        if (result.IsSuccess)
        {
            Telemetry.Add(report);
        }

        return Task.FromResult(result);
    }
}
