using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LabMonitor.Core.Management;

/// <summary>Parameters signed into an UninstallSoftware task. Mirrors the server's deployment builder.</summary>
public sealed record UninstallParameters(
    Guid DeploymentId, string Kind, IReadOnlyList<string> Arguments, IReadOnlyList<int> SuccessExitCodes, IReadOnlyList<int> RebootExitCodes,
    int TimeoutMinutes, string DetectionDisplayName, string DetectionVersion, string DetectionVersionMatch)
{
    private static readonly string[] Names =
    [
        "DeploymentId", "Kind", "Arguments", "SuccessExitCodes", "RebootExitCodes", "TimeoutMinutes",
        "DetectionDisplayName", "DetectionVersion", "DetectionVersionMatch",
    ];

    public static UninstallParameters? Parse(JsonElement parameters, out string? error)
    {
        if (!TaskParameters.TryRead(parameters, Names, out var v, out error)) return null;
        error = "Invalid uninstall parameters.";
        if (v.Count != Names.Length) return null;
        if (v["DeploymentId"].ValueKind != JsonValueKind.String || !v["DeploymentId"].TryGetGuid(out var deploymentId)) return null;
        if (!TaskParameters.TryString(v, "Kind", 3, out var kind) || kind is not ("Exe" or "Msi")) return null;
        if (!InstallParameters.Strings(v["Arguments"], 24, 260, out var arguments)) return null;
        if (!InstallParameters.Ints(v["SuccessExitCodes"], out var success) || success.Count == 0 || !InstallParameters.Ints(v["RebootExitCodes"], out var reboot) || success.Intersect(reboot).Any()) return null;
        if (!TaskParameters.TryInt(v, "TimeoutMinutes", 0, 1, 240, out var timeout) || timeout == 0) return null;
        if (!TaskParameters.TryString(v, "DetectionDisplayName", 200, out var name) || string.IsNullOrWhiteSpace(name) || name.TrimEnd('*').Trim().Length < 2) return null;
        if (!TaskParameters.TryString(v, "DetectionVersion", 64, out var version) || string.IsNullOrWhiteSpace(version)) return null;
        if (!TaskParameters.TryString(v, "DetectionVersionMatch", 8, out var match) || match is not ("Exact" or "AtLeast")) return null;
        error = null;
        return new UninstallParameters(deploymentId, kind, arguments, success, reboot, timeout, name.Trim(), version.Trim(), match);
    }
}

/// <summary>
/// Removes one approved application version using the application's own registered uninstaller.
/// What runs is deliberately narrow: either Windows Installer for a validated product code, or an
/// existing .exe under Program Files. The registry's command text is never executed: only the
/// executable path is taken from it, and the arguments are the approved ones from the signed task.
/// Success is decided by checking that the application is gone afterwards, never by exit code alone.
/// </summary>
public sealed partial class UninstallSoftwareHandler(
    IProcessRunner runner,
    IInstalledApplications applications,
    IPendingRestart pendingRestart,
    IDeploymentStorage storage,
    TimeProvider time,
    TimeSpan? verifyInterval = null,
    int verifyAttempts = 24) : IManagementTaskHandler
{
    // Some uninstallers (for example Inno Setup) hand over to a copy of themselves and exit early,
    // so removal is checked for up to two minutes after a successful exit.
    private readonly TimeSpan _verifyInterval = verifyInterval ?? TimeSpan.FromSeconds(5);

    public ManagementTaskType Type => ManagementTaskType.UninstallSoftware;

    public TimeSpan? MaxDuration(TaskEnvelope task) =>
        UninstallParameters.Parse(task.Parameters, out _) is { } p ? TimeSpan.FromMinutes(Math.Min(p.TimeoutMinutes + 10, 300)) : null;

    public async Task<TaskOutcome> ExecuteAsync(TaskEnvelope task, Func<int, string, CancellationToken, Task> progress, CancellationToken cancellationToken)
    {
        if (UninstallParameters.Parse(task.Parameters, out var error) is not { } p)
            return new TaskOutcome(TaskOutcome.Rejected, "InvalidParameters", error);

        await progress(5, "Finding the installed application", cancellationToken).ConfigureAwait(false);
        var named = applications.List().Where(a => InstallSoftwareHandler.NameMatches(a.DisplayName, p.DetectionDisplayName)).ToList();
        var matches = named.Where(a => InstallSoftwareHandler.VersionMatches(a.DisplayVersion, p.DetectionVersion, p.DetectionVersionMatch)).ToList();
        if (matches.Count == 0)
            return new TaskOutcome(TaskOutcome.Succeeded, "NotInstalled", named.Count == 0
                ? $"{p.DetectionDisplayName} is not installed; nothing was run."
                : $"{p.DetectionDisplayName} {p.DetectionVersion} is not installed; left alone: {Describe(named)}.");
        if (matches.Count > 1)
            return new TaskOutcome(TaskOutcome.Failed, "AmbiguousApplication", $"Several installed entries match: {Describe(matches)}. Nothing was run.");
        var target = matches[0];
        if (pendingRestart.IsPending())
            return new TaskOutcome(TaskOutcome.Failed, "PendingRestart", "Windows is waiting for a restart. Restart the computer, then try again.");
        if (Command(target, p) is not { } command)
            return new TaskOutcome(TaskOutcome.Failed, "UninstallerNotAllowed",
                $"The registered uninstaller for {target.DisplayName} is not a Windows Installer product or an .exe under Program Files. Nothing was run.");

        await progress(30, "Running uninstaller", cancellationToken).ConfigureAwait(false);
        ProcessRunResult result;
        try
        {
            result = await ProcessHeartbeat.RunAsync(runner, command.File, command.Arguments, TimeSpan.FromMinutes(p.TimeoutMinutes), "Uninstaller", progress, time, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new TaskOutcome(TaskOutcome.Failed, "UninstallerFailed", $"The uninstaller could not be started ({ex.GetType().Name}).");
        }
        if (result.TimedOut) return new TaskOutcome(TaskOutcome.Failed, "UninstallerTimedOut", $"Stopped after {p.TimeoutMinutes} min.");
        var code = result.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "none";
        var reboot = result.ExitCode is { } r && p.RebootExitCodes.Contains(r);
        if (result.ExitCode is not { } exit || (!p.SuccessExitCodes.Contains(exit) && !reboot))
            return new TaskOutcome(TaskOutcome.Failed, "UninstallerFailed", $"Exit code {code}.");

        await progress(85, "Verifying removal", cancellationToken).ConfigureAwait(false);
        for (var attempt = 1; ; attempt++)
        {
            if (!applications.List().Any(a => Same(a, target)))
                return new TaskOutcome(TaskOutcome.Succeeded, reboot ? "UninstalledRestartRequired" : "Uninstalled", $"Exit code {code}; {target.DisplayName} {target.DisplayVersion} is no longer installed.");
            if (attempt >= verifyAttempts) break;
            if (_verifyInterval > TimeSpan.Zero) await Task.Delay(_verifyInterval, time, cancellationToken).ConfigureAwait(false);
        }
        return new TaskOutcome(TaskOutcome.Failed, "VerificationFailed", $"Exit code {code}, but {target.DisplayName} {target.DisplayVersion} is still installed.");
    }

    private (string File, IReadOnlyList<string> Arguments)? Command(RegisteredApplication app, UninstallParameters p)
    {
        if (app.WindowsInstaller)
        {
            // Approved arguments are written for the package kind; EXE switches are never passed to msiexec.
            if (app.KeyName is null || !ProductCode().IsMatch(app.KeyName)) return null;
            return (storage.MsiExecPath, ["/x", app.KeyName, "/qn", "/norestart", .. p.Kind == "Msi" ? p.Arguments : []]);
        }
        return ExecutablePath(app.UninstallString, storage.UninstallRoots) is { } path ? (path, p.Arguments) : null;
    }

    /// <summary>The executable at the start of a registered uninstall command, if it is a plain .exe under an allowed folder.</summary>
    public static string? ExecutablePath(string? uninstallString, IReadOnlyList<string> roots)
    {
        var s = uninstallString?.Trim();
        if (string.IsNullOrEmpty(s)) return null;
        string path;
        if (s[0] == '"')
        {
            var end = s.IndexOf('"', 1);
            if (end < 0) return null;
            path = s[1..end];
        }
        else
        {
            var end = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (end < 0) return null;
            path = s[..(end + 4)];
        }
        if (!LocalExe().IsMatch(path)) return null;
        var segments = path.Split('\\');
        if (segments.Any(x => x is "." or ".." || x.Length == 0 || x.EndsWith(' ') || x.EndsWith('.'))) return null;
        return roots.Any(root => path.StartsWith(root.TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase)) ? path : null;
    }

    private static bool Same(RegisteredApplication a, RegisteredApplication target) =>
        string.Equals(a.KeyName, target.KeyName, StringComparison.OrdinalIgnoreCase) && string.Equals(a.DisplayName, target.DisplayName, StringComparison.OrdinalIgnoreCase);

    private static string Describe(IEnumerable<RegisteredApplication> apps) =>
        string.Join(", ", apps.Take(3).Select(a => $"{a.DisplayName} {a.DisplayVersion}".Trim()));

    [GeneratedRegex(@"^\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}$")]
    private static partial Regex ProductCode();

    [GeneratedRegex(@"^[A-Za-z]:\\[^""<>|?*/:\x00-\x1F]+\.[Ee][Xx][Ee]$")]
    private static partial Regex LocalExe();
}
