using System.Text.Json;
using LabMonitor.Core.Communication;
using LabMonitor.Core.Configuration;
using LabMonitor.Core.Contracts;
using LabMonitor.Core.Serialization;
using LabMonitor.Infrastructure.Persistence;
using Microsoft.Extensions.Logging;

namespace LabMonitor.Infrastructure.Communication;

/// <summary>
/// <c>--no-send</c> transport: never opens a network connection. The latest payload of each
/// kind is written to <c>diagnostics\nosend-*.json</c> for inspection and reported as delivered.
/// </summary>
public sealed class NoSendApiClient(AgentPaths paths, ILogger<NoSendApiClient> logger) : IAgentApiClient
{
    public Task<ApiResult> SendHeartbeatAsync(HeartbeatRequest request, CancellationToken cancellationToken) =>
        WriteAsync("heartbeat", request, cancellationToken);

    public Task<ApiResult> SendInventoryAsync(InventoryReport report, CancellationToken cancellationToken) =>
        WriteAsync($"inventory-{report.Section.ToString().ToLowerInvariant()}", report, cancellationToken);

    public Task<ApiResult> SendTelemetryAsync(TelemetryReport report, CancellationToken cancellationToken) =>
        WriteAsync("telemetry", report, cancellationToken);

    private async Task<ApiResult> WriteAsync<T>(string kind, T payload, CancellationToken cancellationToken)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, AgentJson.Indented);
        var path = Path.Combine(paths.DiagnosticsDirectory, $"nosend-{kind}.json");
        await AtomicFile.WriteAllBytesAsync(path, bytes, cancellationToken).ConfigureAwait(false);
        logger.LogInformation("NoSend: {Kind} payload ({Bytes} bytes) written to {Path}; nothing was transmitted.", kind, bytes.Length, path);
        return ApiResult.Success();
    }
}
