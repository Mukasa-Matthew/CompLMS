using System.Text.Json;
using LabMonitor.Core.Configuration;
using LabMonitor.Core.Persistence;
using LabMonitor.Core.Serialization;

namespace LabMonitor.Infrastructure.Persistence;

public sealed class FileLocalAgentStatusStore(AgentPaths paths) : ILocalAgentStatusStore
{
    private const long MaxFileBytes = 64 * 1024;

    public string FilePath => Path.Combine(paths.StateDirectory, "agent-status.json");

    public Task WriteAsync(LocalAgentStatus status, CancellationToken cancellationToken) =>
        AtomicFile.WriteAllBytesAsync(FilePath, JsonSerializer.SerializeToUtf8Bytes(status, AgentJson.Indented), cancellationToken);

    public async Task<LocalAgentStatus?> ReadAsync(CancellationToken cancellationToken)
    {
        try
        {
            var info = new FileInfo(FilePath);
            if (!info.Exists || info.Length > MaxFileBytes)
            {
                return null;
            }

            await using var stream = info.OpenRead();
            return await JsonSerializer.DeserializeAsync<LocalAgentStatus>(stream, AgentJson.Options, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
