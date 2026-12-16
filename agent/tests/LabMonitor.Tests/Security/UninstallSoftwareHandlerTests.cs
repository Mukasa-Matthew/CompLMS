using System.Text.Json;
using LabMonitor.Core.Management;
using LabMonitor.Infrastructure.Deployment;
using LabMonitor.Infrastructure.Windows.Registry;
using Microsoft.Extensions.Time.Testing;

namespace LabMonitor.Tests.Security;

public sealed class UninstallSoftwareHandlerTests
{
    private const string MsiExec = @"C:\Windows\System32\msiexec.exe";
    private const string ProductCode = "{23170F69-40C1-2702-2606-000001000000}";

    private sealed class Storage : IDeploymentStorage
    {
        public string PathFor(Guid taskId, string extension) => throw new InvalidOperationException("Uninstall never downloads.");
        public string MsiExecPath => MsiExec;
        public IReadOnlyList<string> UninstallRoots => [@"C:\Program Files", @"C:\Program Files (x86)"];
    }

    private sealed class Apps : IInstalledApplications
    {
        public List<RegisteredApplication> Installed { get; } = [];
        public int Reads { get; private set; }
        /// <summary>Removes the application after this many reads following the run (an uninstaller that finishes in the background).</summary>
        public int? RemoveAfterReads { get; set; }
        public IReadOnlyList<RegisteredApplication> List()
        {
            Reads++;
            if (RemoveAfterReads is { } n && Reads >= n) Installed.Clear();
            return Installed.ToList();
        }
    }

    private sealed class Runner(Func<ProcessRunResult> result, Action? onRun = null) : IProcessRunner
    {
        public List<(string File, IReadOnlyList<string> Args)> Runs { get; } = [];
        public Task<ProcessRunResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct)
        {
            Runs.Add((fileName, arguments));
            onRun?.Invoke();
            return Task.FromResult(result());
        }
    }

    private sealed class Restart(bool pending) : IPendingRestart { public bool IsPending() => pending; }

    private static readonly RegisteredApplication Git = new("Git", "2.56.1.2", "Git_is1", "\"C:\\Program Files\\Git\\unins000.exe\" /SILENT /EVIL", false);

    private static (UninstallSoftwareHandler Handler, Runner Runner, Apps Apps) Create(
        RegisteredApplication[] installed, Func<ProcessRunResult>? result = null, bool removes = true, bool pendingRestart = false)
    {
        var apps = new Apps();
        apps.Installed.AddRange(installed);
        var runner = new Runner(result ?? (() => new ProcessRunResult(0, false)), () => { if (removes) apps.Installed.Clear(); });
        var handler = new UninstallSoftwareHandler(runner, apps, new Restart(pendingRestart), new Storage(), new FakeTimeProvider(), TimeSpan.Zero, verifyAttempts: 3);
        return (handler, runner, apps);
    }

    private static TaskEnvelope Envelope(string kind = "Exe", string name = "Git", string version = "2.56.1.2", string match = "Exact", string args = "[\"/VERYSILENT\",\"/NORESTART\"]", string extra = "")
    {
        var json = $$"""
        {"DeploymentId":"{{Guid.NewGuid()}}","Kind":"{{kind}}","Arguments":{{args}},"SuccessExitCodes":[0],"RebootExitCodes":[3010],"TimeoutMinutes":30,
         "DetectionDisplayName":"{{name}}","DetectionVersion":"{{version}}","DetectionVersionMatch":"{{match}}"{{extra}}}
        """;
        using var document = JsonDocument.Parse(json);
        var now = DateTimeOffset.UtcNow;
        return new TaskEnvelope(3, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, ManagementTaskType.UninstallSoftware, document.RootElement.Clone(), now, now.AddHours(1));
    }

    private static Task NoProgress(int p, string m, CancellationToken ct) => Task.CompletedTask;

    [Fact]
    public async Task Runs_the_applications_own_uninstaller_with_only_the_approved_arguments_and_verifies_removal()
    {
        var (handler, runner, _) = Create([Git]);
        var outcome = await handler.ExecuteAsync(Envelope(), NoProgress, CancellationToken.None);
        Assert.Equal((TaskOutcome.Succeeded, "Uninstalled"), (outcome.Outcome, outcome.Code));
        var run = Assert.Single(runner.Runs);
        Assert.Equal(@"C:\Program Files\Git\unins000.exe", run.File);
        // The registry's own arguments (/SILENT /EVIL) are never used.
        Assert.Equal(["/VERYSILENT", "/NORESTART"], run.Args);
    }

    [Fact]
    public async Task Nothing_runs_when_the_application_is_not_installed()
    {
        var (handler, runner, _) = Create([]);
        var outcome = await handler.ExecuteAsync(Envelope(), NoProgress, CancellationToken.None);
        Assert.Equal((TaskOutcome.Succeeded, "NotInstalled"), (outcome.Outcome, outcome.Code));
        Assert.Empty(runner.Runs);
    }

    [Fact]
    public async Task A_different_installed_version_is_left_alone()
    {
        var (handler, runner, _) = Create([Git with { DisplayVersion = "2.57.0" }]);
        var outcome = await handler.ExecuteAsync(Envelope(), NoProgress, CancellationToken.None);
        Assert.Equal("NotInstalled", outcome.Code);
        Assert.Contains("2.57.0", outcome.Detail);
        Assert.Empty(runner.Runs);
    }

    [Fact]
    public async Task Several_matching_entries_are_refused_rather_than_guessed()
    {
        var (handler, runner, _) = Create([Git, Git with { KeyName = "Git_is2" }]);
        var outcome = await handler.ExecuteAsync(Envelope(), NoProgress, CancellationToken.None);
        Assert.Equal((TaskOutcome.Failed, "AmbiguousApplication"), (outcome.Outcome, outcome.Code));
        Assert.Empty(runner.Runs);
    }

    [Theory]
    [InlineData("\"C:\\Users\\Public\\evil.exe\"")]
    [InlineData("\"C:\\Program Files\\..\\Users\\Public\\evil.exe\"")]
    [InlineData("\"C:\\Program FilesX\\evil.exe\"")]
    [InlineData("\\\\server\\share\\Program Files\\evil.exe")]
    [InlineData("cmd.exe /c del C:\\")]
    [InlineData("\"C:\\Program Files\\Git\\uninstall.bat\"")]
    [InlineData("rundll32.exe C:\\Program Files\\x.dll,Uninstall")]
    [InlineData("")]
    public async Task Uninstallers_outside_program_files_or_not_plain_executables_are_never_run(string uninstallString)
    {
        var (handler, runner, _) = Create([Git with { UninstallString = uninstallString }]);
        var outcome = await handler.ExecuteAsync(Envelope(), NoProgress, CancellationToken.None);
        Assert.Equal((TaskOutcome.Failed, "UninstallerNotAllowed"), (outcome.Outcome, outcome.Code));
        Assert.Empty(runner.Runs);
    }

    [Fact]
    public async Task Unquoted_paths_with_spaces_are_read_up_to_the_executable()
    {
        var (handler, runner, _) = Create([Git with { UninstallString = @"C:\Program Files (x86)\Tool\uninst.exe /S" }]);
        await handler.ExecuteAsync(Envelope(), NoProgress, CancellationToken.None);
        Assert.Equal(@"C:\Program Files (x86)\Tool\uninst.exe", Assert.Single(runner.Runs).File);
    }

    [Fact]
    public async Task Windows_installer_products_are_removed_by_product_code_through_msiexec()
    {
        var product = new RegisteredApplication("7-Zip 26.06 (x64 edition)", "26.06.00.0", ProductCode, "MsiExec.exe /X" + ProductCode, true);
        var (handler, runner, _) = Create([product]);
        var outcome = await handler.ExecuteAsync(Envelope(kind: "Msi", name: "7-Zip*", version: "26.06", match: "AtLeast", args: "[\"REBOOT=ReallySuppress\"]"), NoProgress, CancellationToken.None);
        Assert.Equal("Uninstalled", outcome.Code);
        var run = Assert.Single(runner.Runs);
        Assert.Equal(MsiExec, run.File);
        Assert.Equal(["/x", ProductCode, "/qn", "/norestart", "REBOOT=ReallySuppress"], run.Args);
    }

    [Fact]
    public async Task Approved_exe_arguments_are_not_passed_to_msiexec()
    {
        var product = new RegisteredApplication("Tool", "1.0", ProductCode, "MsiExec.exe /X" + ProductCode, true);
        var (handler, runner, _) = Create([product]);
        await handler.ExecuteAsync(Envelope(kind: "Exe", name: "Tool", version: "1.0", args: "[\"/S\"]"), NoProgress, CancellationToken.None);
        Assert.Equal(["/x", ProductCode, "/qn", "/norestart"], Assert.Single(runner.Runs).Args);
    }

    [Theory]
    [InlineData("NotAGuid")]
    [InlineData("{23170F69-40C1-2702-2606-000001000000} /qn")]
    public async Task Windows_installer_entries_without_a_valid_product_code_are_refused(string key)
    {
        var (handler, runner, _) = Create([new RegisteredApplication("Tool", "1.0", key, "MsiExec.exe /X" + key, true)]);
        var outcome = await handler.ExecuteAsync(Envelope(kind: "Msi", name: "Tool", version: "1.0"), NoProgress, CancellationToken.None);
        Assert.Equal("UninstallerNotAllowed", outcome.Code);
        Assert.Empty(runner.Runs);
    }

    [Fact]
    public async Task A_clean_exit_code_is_not_proof_the_application_was_removed()
    {
        var (handler, _, apps) = Create([Git], removes: false);
        var outcome = await handler.ExecuteAsync(Envelope(), NoProgress, CancellationToken.None);
        Assert.Equal((TaskOutcome.Failed, "VerificationFailed"), (outcome.Outcome, outcome.Code));
        Assert.Contains("still installed", outcome.Detail);
        Assert.True(apps.Reads >= 3);
    }

    [Fact]
    public async Task Removal_that_finishes_after_the_uninstaller_exits_is_waited_for()
    {
        var (handler, _, apps) = Create([Git], removes: false);
        apps.RemoveAfterReads = 3;
        var outcome = await handler.ExecuteAsync(Envelope(), NoProgress, CancellationToken.None);
        Assert.Equal("Uninstalled", outcome.Code);
    }

    [Fact]
    public async Task Restart_exit_codes_are_reported_and_unknown_codes_fail()
    {
        var restart = await Create([Git], () => new ProcessRunResult(3010, false)).Handler.ExecuteAsync(Envelope(), NoProgress, CancellationToken.None);
        Assert.Equal("UninstalledRestartRequired", restart.Code);

        var failed = await Create([Git], () => new ProcessRunResult(5, false), removes: false).Handler.ExecuteAsync(Envelope(), NoProgress, CancellationToken.None);
        Assert.Equal((TaskOutcome.Failed, "UninstallerFailed"), (failed.Outcome, failed.Code));

        var timedOut = await Create([Git], () => new ProcessRunResult(null, true), removes: false).Handler.ExecuteAsync(Envelope(), NoProgress, CancellationToken.None);
        Assert.Equal("UninstallerTimedOut", timedOut.Code);
    }

    [Fact]
    public async Task Pending_restart_stops_before_anything_runs()
    {
        var (handler, runner, _) = Create([Git], pendingRestart: true);
        Assert.Equal("PendingRestart", (await handler.ExecuteAsync(Envelope(), NoProgress, CancellationToken.None)).Code);
        Assert.Empty(runner.Runs);
    }

    [Theory]
    [InlineData(",\"Extra\":1")]
    [InlineData(",\"Command\":\"cmd.exe\"")]
    public async Task Unknown_parameters_are_rejected(string extra)
    {
        var (handler, runner, _) = Create([Git]);
        Assert.Equal("InvalidParameters", (await handler.ExecuteAsync(Envelope(extra: extra), NoProgress, CancellationToken.None)).Code);
        Assert.Empty(runner.Runs);
    }

    [Fact]
    public async Task A_one_character_name_pattern_is_rejected()
    {
        var (handler, runner, _) = Create([Git]);
        Assert.Equal("InvalidParameters", (await handler.ExecuteAsync(Envelope(name: "G*"), NoProgress, CancellationToken.None)).Code);
        Assert.Empty(runner.Runs);
    }

    private sealed class FakeRegistry : IRegistryReader
    {
        public Dictionary<string, Dictionary<string, object?>> Keys { get; } = new(StringComparer.OrdinalIgnoreCase);
        public IReadOnlyList<string> GetSubKeyNames(RegistryRoot root, RegistryViewKind view, string path) =>
            Keys.Keys.Where(k => k.StartsWith($"{view}|{path}\\", StringComparison.OrdinalIgnoreCase)).Select(k => k[($"{view}|{path}\\").Length..]).ToList();
        public IReadOnlyDictionary<string, object?>? GetValues(RegistryRoot root, RegistryViewKind view, string path, IReadOnlyCollection<string> valueNames) =>
            Keys.GetValueOrDefault($"{view}|{path}");
    }

    [Fact]
    public void Registry_adapter_reports_the_key_uninstall_command_and_windows_installer_flag()
    {
        var registry = new FakeRegistry();
        const string uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        registry.Keys[$@"Registry64|{uninstall}\{ProductCode}"] = new() { ["DisplayName"] = "7-Zip", ["DisplayVersion"] = "26.06", ["UninstallString"] = "MsiExec.exe /X" + ProductCode, ["WindowsInstaller"] = 1 };
        var app = Assert.Single(new RegistryInstalledApplications(registry).List());
        Assert.Equal(new RegisteredApplication("7-Zip", "26.06", ProductCode, "MsiExec.exe /X" + ProductCode, true), app);
    }
}
