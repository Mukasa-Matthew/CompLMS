using System.Text.Json;
using LabMonitor.Core.Configuration;
using LabMonitor.Core.Identity;
using LabMonitor.Core.Serialization;
using LabMonitor.Infrastructure.Persistence;
using Microsoft.Extensions.Logging;

namespace LabMonitor.Infrastructure.Identity;

/// <summary>
/// Stores the identity as JSON in <c>identity\installation.json</c> with a backup copy.
/// The directory inherits the SYSTEM/Administrators-only ACL of the data directory.
/// </summary>
public sealed class FileIdentityStore(AgentPaths paths, ILogger<FileIdentityStore> logger) : IIdentityStore
{
    private const int MaxFileBytes = 64 * 1024;

    public string PrimaryPath => Path.Combine(paths.IdentityDirectory, "installation.json");

    public string BackupPath => PrimaryPath + ".bak";

    public async Task<AgentIdentity?> LoadAsync(CancellationToken cancellationToken)
    {
        var primary = await TryReadAsync(PrimaryPath, cancellationToken).ConfigureAwait(false);
        if (primary.Identity is not null)
        {
            return primary.Identity;
        }

        var backup = await TryReadAsync(BackupPath, cancellationToken).ConfigureAwait(false);
        if (backup.Identity is not null)
        {
            logger.LogWarning("Primary identity file unreadable ({Reason}); restored from backup.", primary.Problem ?? "missing");
            await SaveAsync(backup.Identity, cancellationToken).ConfigureAwait(false);
            return backup.Identity;
        }

        if (primary.Problem is not null || backup.Problem is not null)
        {
            // Keep the damaged files for investigation rather than silently overwriting them.
            Quarantine(PrimaryPath);
            Quarantine(BackupPath);
            logger.LogError(
                "Identity files are corrupt (primary: {PrimaryProblem}; backup: {BackupProblem}). A new identity will be generated.",
                primary.Problem ?? "missing",
                backup.Problem ?? "missing");
        }

        return null;
    }

    public async Task SaveAsync(AgentIdentity identity, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(identity);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(identity, AgentJson.Indented);
        await AtomicFile.WriteAllBytesAsync(PrimaryPath, bytes, cancellationToken).ConfigureAwait(false);
        await AtomicFile.WriteAllBytesAsync(BackupPath, bytes, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<(AgentIdentity? Identity, string? Problem)> TryReadAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return (null, null);
        }

        try
        {
            var info = new FileInfo(path);
            if (info.Length is 0 or > MaxFileBytes)
            {
                return (null, $"invalid size {info.Length} bytes");
            }

            var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            var identity = JsonSerializer.Deserialize<AgentIdentity>(bytes, AgentJson.Options);
            if (identity is null || identity.InstallationId == Guid.Empty)
            {
                return (null, "missing installation id");
            }

            return (identity, null);
        }
        catch (JsonException ex)
        {
            return (null, $"invalid JSON: {ex.Message}");
        }
        catch (IOException ex)
        {
            return (null, $"I/O error: {ex.Message}");
        }
    }

    private static void Quarantine(string path)
    {
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            File.Move(path, $"{path}.corrupt-{DateTime.UtcNow:yyyyMMddHHmmss}", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // If it cannot be moved, the next save overwrites it.
        }
    }
}
