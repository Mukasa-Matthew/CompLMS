using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using LabMonitor.Core.Communication;

namespace LabMonitor.Core.Management;

/// <summary>An application as registered in the Windows uninstall registry ("Apps").</summary>
/// <param name="KeyName">The Uninstall subkey name; for Windows Installer products it is the product code.</param>
/// <param name="UninstallString">The registered uninstall command. Only its executable path is ever used.</param>
/// <param name="WindowsInstaller">True when Windows Installer (MSI) manages the product.</param>
public sealed record RegisteredApplication(string DisplayName, string? DisplayVersion, string? KeyName = null, string? UninstallString = null, bool WindowsInstaller = false);

public interface IInstalledApplications
{
    IReadOnlyList<RegisteredApplication> List();
}

/// <summary>Whether Windows is waiting for a restart (servicing, updates or pending file renames).</summary>
public interface IPendingRestart
{
    bool IsPending();
}

public interface ISystemDiskSpace
{
    /// <summary>Free bytes on the Windows system volume, or null when unknown.</summary>
    long? FreeBytes();
}

public sealed record ProcessRunResult(int? ExitCode, bool TimedOut);

/// <summary>Starts a program directly (no shell) with an argument list, and kills its process tree on timeout.</summary>
public interface IProcessRunner
{
    Task<ProcessRunResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken);
}

/// <summary>Private download location for installers; files are removed after use.</summary>
public interface IDeploymentStorage
{
    string PathFor(Guid taskId, string extension);
    string MsiExecPath { get; }
    /// <summary>Folders an application's own uninstaller may be run from (Program Files). Empty refuses every EXE uninstaller.</summary>
    IReadOnlyList<string> UninstallRoots => [];
}

/// <summary>Downloads the installer bound to a leased task.</summary>
public interface IArtifactDownloader
{
    Task<ApiResult> DownloadAsync(Guid taskId, Guid leaseId, Stream destination, long maxBytes, CancellationToken cancellationToken);
}

/// <summary>Parameters signed into an InstallSoftware task. Mirrors the server's deployment builder.</summary>
public sealed record InstallParameters(
    Guid DeploymentId, string Sha256, long Size, string Kind, IReadOnlyList<string> Arguments, IReadOnlyList<int> SuccessExitCodes,
    IReadOnlyList<int> RebootExitCodes, int TimeoutMinutes, int MinFreeDiskMb, string DetectionDisplayName, string DetectionVersion, string DetectionVersionMatch)
{
    private static readonly string[] Names =
    [
        "DeploymentId", "Sha256", "Size", "Kind", "Arguments", "SuccessExitCodes", "RebootExitCodes", "TimeoutMinutes", "MinFreeDiskMb",
        "DetectionDisplayName", "DetectionVersion", "DetectionVersionMatch",
    ];

    public const long MaxSize = 2L * 1024 * 1024 * 1024;

    public static InstallParameters? Parse(JsonElement parameters, out string? error)
    {
        if (!TaskParameters.TryRead(parameters, Names, out var v, out error)) return null;
        error = "Invalid installation parameters.";
        if (v.Count != Names.Length) return null;
        if (v["DeploymentId"].ValueKind != JsonValueKind.String || !v["DeploymentId"].TryGetGuid(out var deploymentId)) return null;
        if (!TaskParameters.TryString(v, "Sha256", 64, out var sha) || sha is not { Length: 64 } || !sha.All(Uri.IsHexDigit)) return null;
        if (v["Size"].ValueKind != JsonValueKind.Number || !v["Size"].TryGetInt64(out var size) || size <= 0 || size > MaxSize) return null;
        if (!TaskParameters.TryString(v, "Kind", 3, out var kind) || kind is not ("Exe" or "Msi")) return null;
        if (!Strings(v["Arguments"], 24, 260, out var arguments)) return null;
        if (!Ints(v["SuccessExitCodes"], out var success) || success.Count == 0 || !Ints(v["RebootExitCodes"], out var reboot) || success.Intersect(reboot).Any()) return null;
        if (!TaskParameters.TryInt(v, "TimeoutMinutes", 0, 1, 240, out var timeout) || timeout == 0) return null;
        if (!TaskParameters.TryInt(v, "MinFreeDiskMb", -1, 0, 1_000_000, out var disk) || disk < 0) return null;
        if (!TaskParameters.TryString(v, "DetectionDisplayName", 200, out var name) || string.IsNullOrWhiteSpace(name) || name.TrimEnd('*').Trim().Length < 2) return null;
        if (!TaskParameters.TryString(v, "DetectionVersion", 64, out var version) || string.IsNullOrWhiteSpace(version)) return null;
        if (!TaskParameters.TryString(v, "DetectionVersionMatch", 8, out var match) || match is not ("Exact" or "AtLeast")) return null;
        error = null;
        return new InstallParameters(deploymentId, sha.ToUpperInvariant(), size, kind, arguments, success, reboot, timeout, disk, name.Trim(), version.Trim(), match);
    }

    internal static bool Strings(JsonElement element, int maxCount, int maxLength, out List<string> values)
    {
        values = [];
        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() > maxCount) return false;
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || item.GetString() is not { Length: > 0 } s || s.Length > maxLength || s.Any(char.IsControl)) return false;
            values.Add(s);
        }
        return true;
    }

    internal static bool Ints(JsonElement element, out List<int> values)
    {
        values = [];
        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() > 16) return false;
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out var code)) return false;
            values.Add(code);
        }
        return true;
    }
}

/// <summary>
/// Installs one approved package version. The installer is downloaded over the authenticated agent
/// channel, accepted only if its size and SHA-256 match the signed task, started without a shell, and
/// the result is decided by checking the installed application and version afterwards: an installer
/// exit code alone is never treated as success.
/// </summary>
public sealed class InstallSoftwareHandler(
    IArtifactDownloader downloader,
    IDeploymentStorage storage,
    IProcessRunner runner,
    IInstalledApplications applications,
    IPendingRestart pendingRestart,
    ISystemDiskSpace disk,
    ActiveLease lease,
    TimeProvider time) : IManagementTaskHandler
{
    private const long Megabyte = 1024 * 1024;

    public ManagementTaskType Type => ManagementTaskType.InstallSoftware;

    /// <summary>Installer time plus a generous allowance for the download, capped at 5 hours.</summary>
    public TimeSpan? MaxDuration(TaskEnvelope task) =>
        InstallParameters.Parse(task.Parameters, out _) is { } p ? TimeSpan.FromMinutes(Math.Min(p.TimeoutMinutes + 30, 300)) : null;

    public async Task<TaskOutcome> ExecuteAsync(TaskEnvelope task, Func<int, string, CancellationToken, Task> progress, CancellationToken cancellationToken)
    {
        if (InstallParameters.Parse(task.Parameters, out var error) is not { } p)
            return new TaskOutcome(TaskOutcome.Rejected, "InvalidParameters", error);

        await progress(5, "Checking readiness", cancellationToken).ConfigureAwait(false);
        if (Detect(p) is { } existing)
            return new TaskOutcome(TaskOutcome.Succeeded, "AlreadyInstalled", $"{existing.DisplayName} {existing.DisplayVersion} is already installed; nothing was run.");
        if (pendingRestart.IsPending())
            return new TaskOutcome(TaskOutcome.Failed, "PendingRestart", "Windows is waiting for a restart. Restart the computer, then deploy again.");
        var free = disk.FreeBytes();
        var needed = p.MinFreeDiskMb * Megabyte + p.Size * 2;
        if (free is null || free < needed)
            return new TaskOutcome(TaskOutcome.Failed, "LowDiskSpace", free is null ? "Free disk space could not be determined." : $"{free / Megabyte} MB free; {needed / Megabyte} MB required.");

        var path = storage.PathFor(task.TaskId, p.Kind == "Msi" ? ".msi" : ".exe");
        try
        {
            await progress(15, "Downloading installer", cancellationToken).ConfigureAwait(false);
            if (await DownloadAsync(task, p, path, cancellationToken).ConfigureAwait(false) is { } failed) return failed;

            await progress(40, "Running installer", cancellationToken).ConfigureAwait(false);
            var (file, arguments) = p.Kind == "Msi"
                ? (storage.MsiExecPath, (IReadOnlyList<string>)["/i", path, "/qn", "/norestart", .. p.Arguments])
                : (path, p.Arguments);
            var result = await ProcessHeartbeat.RunAsync(runner, file, arguments, TimeSpan.FromMinutes(p.TimeoutMinutes), "Installer", progress, time, cancellationToken).ConfigureAwait(false);
            if (result.TimedOut)
                return new TaskOutcome(TaskOutcome.Failed, "InstallerTimedOut", $"Stopped after {p.TimeoutMinutes} min.");
            var code = result.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "none";
            var reboot = result.ExitCode is { } r && p.RebootExitCodes.Contains(r);
            if (result.ExitCode is not { } exit || (!p.SuccessExitCodes.Contains(exit) && !reboot))
                return new TaskOutcome(TaskOutcome.Failed, "InstallerFailed", $"Exit code {code}.");

            await progress(90, "Verifying installation", cancellationToken).ConfigureAwait(false);
            var found = Detect(p);
            if (found is null)
            {
                var candidates = applications.List().Where(a => NameMatches(a.DisplayName, p.DetectionDisplayName)).Select(a => $"{a.DisplayName} {a.DisplayVersion}").Take(3).ToList();
                return new TaskOutcome(TaskOutcome.Failed, "VerificationFailed",
                    $"Exit code {code}, but {p.DetectionDisplayName} {p.DetectionVersion} was not found" + (candidates.Count > 0 ? $"; found {string.Join(", ", candidates)}." : "."));
            }
            return new TaskOutcome(TaskOutcome.Succeeded, reboot ? "InstalledRestartRequired" : "Installed", $"Exit code {code}; verified {found.DisplayName} {found.DisplayVersion}.");
        }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (IOException) { /* Removed on the next run; the file is in a private directory. */ }
            catch (UnauthorizedAccessException) { }
        }
    }

    private async Task<TaskOutcome?> DownloadAsync(TaskEnvelope task, InstallParameters p, string path, CancellationToken ct)
    {
        if (lease.For(task.TaskId) is not { } leaseId) return new TaskOutcome(TaskOutcome.Failed, "DownloadFailed", "No active lease for this task.");
        ApiResult result;
        await using (var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous))
        {
            result = await downloader.DownloadAsync(task.TaskId, leaseId, file, p.Size, ct).ConfigureAwait(false);
        }
        if (!result.IsSuccess) return new TaskOutcome(TaskOutcome.Failed, "DownloadFailed", result.Detail);
        // The signed task carries the hash: a tampered or substituted download is never executed.
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length != p.Size) return new TaskOutcome(TaskOutcome.Failed, "ChecksumMismatch", $"Expected {p.Size} bytes, received {stream.Length}.");
        var digest = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return CryptographicOperations.FixedTimeEquals(digest, Convert.FromHexString(p.Sha256))
            ? null : new TaskOutcome(TaskOutcome.Failed, "ChecksumMismatch", "The downloaded installer does not match the approved checksum.");
    }

    private RegisteredApplication? Detect(InstallParameters p) =>
        applications.List().FirstOrDefault(a => NameMatches(a.DisplayName, p.DetectionDisplayName) && VersionMatches(a.DisplayVersion, p.DetectionVersion, p.DetectionVersionMatch));

    public static bool NameMatches(string name, string pattern) => pattern.EndsWith('*')
        ? name.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase)
        : string.Equals(name.Trim(), pattern, StringComparison.OrdinalIgnoreCase);

    public static bool VersionMatches(string? installed, string expected, string match)
    {
        if (string.IsNullOrWhiteSpace(installed)) return false;
        if (match == "Exact") return string.Equals(installed.Trim(), expected, StringComparison.OrdinalIgnoreCase);
        return Version.TryParse(installed.Trim(), out var have) && Version.TryParse(expected, out var want) && have >= want;
    }
}

/// <summary>Runs an installer or uninstaller while reporting progress, which keeps the server lease alive.</summary>
internal static class ProcessHeartbeat
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);

    public static async Task<ProcessRunResult> RunAsync(IProcessRunner runner, string file, IReadOnlyList<string> arguments, TimeSpan timeout, string what,
        Func<int, string, CancellationToken, Task> progress, TimeProvider time, CancellationToken cancellationToken)
    {
        var run = runner.RunAsync(file, arguments, timeout, cancellationToken);
        var started = time.GetUtcNow();
        try
        {
            while (!run.IsCompleted)
            {
                var finished = await Task.WhenAny(run, Task.Delay(Interval, time, cancellationToken)).ConfigureAwait(false);
                if (finished != run)
                    await progress(50, $"{what} running for {(int)(time.GetUtcNow() - started).TotalMinutes} min", cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            // The processor cancels the token on a lost lease. Give the process runner a
            // bounded opportunity to stop its child before files are removed.
            if (cancellationToken.IsCancellationRequested)
            {
                try { await run.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                catch (TimeoutException) { }
            }
            throw;
        }
        return await run.ConfigureAwait(false);
    }
}
