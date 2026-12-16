using System.Security.Cryptography;
using System.Text.Json;
using LabMonitor.Core.Configuration;
using LabMonitor.Core.Management;

namespace LabMonitor.Infrastructure.Persistence;

/// <summary>
/// Create-only files per task in the protected state directory:
/// <c>&lt;id&gt;.json</c> admission, <c>&lt;id&gt;.outcome.json</c> first recorded outcome and
/// <c>&lt;id&gt;.reported</c> once the server acknowledged it. CreateNew provides cross-process
/// exclusion; an empty or incomplete admission after a crash still prevents readmission.
/// Deleting journal files breaks replay protection, so they are never removed automatically.
/// </summary>
public sealed class FileExecutionJournal(AgentPaths paths) : IExecutionJournal
{
    private const string AdmissionSuffix = ".json";
    private const string OutcomeSuffix = ".outcome.json";
    private const string ReportedSuffix = ".reported";
    private const int MaxRecordBytes = 4096;

    private string Directory => Path.Combine(paths.StateDirectory, "execution-journal");

    private string FileFor(Guid taskId, string suffix) => Path.Combine(Directory, taskId.ToString("N") + suffix);

    public async Task<bool> TryAdmitAsync(TaskEnvelope verifiedTask, ReadOnlyMemory<byte> signedPayload, Guid leaseId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(verifiedTask);
        if (verifiedTask.TaskId == Guid.Empty || verifiedTask.DeviceId == Guid.Empty || leaseId == Guid.Empty || signedPayload.IsEmpty ||
            signedPayload.Length > TaskEnvelopeVerifier.MaxPayloadBytes)
            throw new ArgumentException("Invalid task admission.");

        cancellationToken.ThrowIfCancellationRequested();
        System.IO.Directory.CreateDirectory(Directory);
        var record = new JournalAdmission(verifiedTask.TaskId, verifiedTask.DeviceId, verifiedTask.Generation, verifiedTask.Type.ToString(),
            leaseId, Convert.ToHexString(SHA256.HashData(signedPayload.Span)), DateTimeOffset.UtcNow);
        return await CreateOnceAsync(FileFor(verifiedTask.TaskId, AdmissionSuffix), record, cancellationToken).ConfigureAwait(false);
    }

    public async Task RecordOutcomeAsync(Guid taskId, TaskOutcome outcome, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        System.IO.Directory.CreateDirectory(Directory);
        if (!File.Exists(FileFor(taskId, AdmissionSuffix))) throw new InvalidOperationException("Outcome without admission.");
        await CreateOnceAsync(FileFor(taskId, OutcomeSuffix), outcome, cancellationToken).ConfigureAwait(false);
    }

    public async Task MarkReportedAsync(Guid taskId, CancellationToken cancellationToken)
    {
        System.IO.Directory.CreateDirectory(Directory);
        await CreateOnceAsync(FileFor(taskId, ReportedSuffix), new { ReportedAtUtc = DateTimeOffset.UtcNow }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<UnreportedTask>> ListUnreportedAsync(int max, CancellationToken cancellationToken)
    {
        if (!System.IO.Directory.Exists(Directory)) return [];
        var pending = new List<(DateTime Created, string Path)>();
        foreach (var path in System.IO.Directory.EnumerateFiles(Directory, "*" + AdmissionSuffix))
        {
            var name = Path.GetFileName(path);
            if (name.EndsWith(OutcomeSuffix, StringComparison.Ordinal) || !Guid.TryParseExact(name[..^AdmissionSuffix.Length], "N", out var id)) continue;
            if (File.Exists(FileFor(id, ReportedSuffix))) continue;
            pending.Add((File.GetCreationTimeUtc(path), path));
        }

        var result = new List<UnreportedTask>();
        foreach (var (_, path) in pending.OrderBy(p => p.Created).Take(Math.Clamp(max, 1, 1000)))
        {
            var admission = await ReadAsync<JournalAdmission>(path, cancellationToken).ConfigureAwait(false);
            // An unreadable admission still blocks readmission; without its lease it cannot be reported.
            if (admission is null || admission.LeaseId == Guid.Empty) continue;
            var outcome = await ReadAsync<TaskOutcome>(FileFor(admission.TaskId, OutcomeSuffix), cancellationToken).ConfigureAwait(false);
            result.Add(new UnreportedTask(admission.TaskId, admission.LeaseId, outcome));
        }

        return result;
    }

    private static async Task<bool> CreateOnceAsync<T>(string path, T record, CancellationToken cancellationToken)
    {
        FileStream stream;
        try
        {
            stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096,
                FileOptions.Asynchronous | FileOptions.WriteThrough);
        }
        catch (IOException) when (File.Exists(path))
        {
            return false;
        }

        await using (stream)
        {
            await JsonSerializer.SerializeAsync(stream, record, cancellationToken: cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            stream.Flush(flushToDisk: true);
        }

        return true;
    }

    private static async Task<T?> ReadAsync<T>(string path, CancellationToken cancellationToken) where T : class
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length is 0 or > MaxRecordBytes) return null;
            await using var stream = info.OpenRead();
            return await JsonSerializer.DeserializeAsync<T>(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private sealed record JournalAdmission(Guid TaskId, Guid DeviceId, Guid Generation, string Type, Guid LeaseId, string PayloadSha256, DateTimeOffset AdmittedAtUtc);
}
