using System.Text.Json;
using LabMonitor.Core.Configuration;
using LabMonitor.Core.Inventory;
using LabMonitor.Core.Serialization;
using Microsoft.Extensions.Logging;

namespace LabMonitor.Infrastructure.Persistence;

/// <summary>
/// <c>state\hardware-baseline.json</c> and <c>state\software-baseline.json</c>. A missing or
/// corrupt file only means the next report is a full one without change entries.
/// </summary>
public sealed class FileInventoryBaselineStore(AgentPaths paths, ILogger<FileInventoryBaselineStore> logger) : IInventoryBaselineStore
{
    private const long MaxFileBytes = 32L * 1024 * 1024;

    public string HardwarePath => Path.Combine(paths.StateDirectory, "hardware-baseline.json");

    public string SoftwarePath => Path.Combine(paths.StateDirectory, "software-baseline.json");

    public Task<InventoryBaseline<HardwareProfile>?> LoadHardwareAsync(CancellationToken cancellationToken) =>
        LoadAsync<HardwareProfile>(HardwarePath, cancellationToken);

    public Task<InventoryBaseline<SoftwareProfile>?> LoadSoftwareAsync(CancellationToken cancellationToken) =>
        LoadAsync<SoftwareProfile>(SoftwarePath, cancellationToken);

    public Task SaveHardwareAsync(InventoryBaseline<HardwareProfile> baseline, CancellationToken cancellationToken) =>
        SaveAsync(HardwarePath, baseline, cancellationToken);

    public Task SaveSoftwareAsync(InventoryBaseline<SoftwareProfile> baseline, CancellationToken cancellationToken) =>
        SaveAsync(SoftwarePath, baseline, cancellationToken);

    private async Task<InventoryBaseline<T>?> LoadAsync<T>(string path, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return null;
            }

            if (info.Length > MaxFileBytes)
            {
                throw new InvalidDataException($"file is larger than {MaxFileBytes} bytes");
            }

            await using var stream = info.OpenRead();
            var baseline = await JsonSerializer.DeserializeAsync<InventoryBaseline<T>>(stream, AgentJson.Options, cancellationToken).ConfigureAwait(false);
            return baseline is { Profile: not null, Fingerprint: not null } ? baseline : throw new InvalidDataException("incomplete baseline");
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Inventory baseline {File} unusable ({Reason}); the next report will be a full snapshot.", Path.GetFileName(path), ex.Message);
            return null;
        }
    }

    private static Task SaveAsync<T>(string path, InventoryBaseline<T> baseline, CancellationToken cancellationToken)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(baseline, AgentJson.Options);
        return AtomicFile.WriteAllBytesAsync(path, bytes, cancellationToken);
    }
}
