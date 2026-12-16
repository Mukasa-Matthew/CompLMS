using System.Security.Cryptography;
using System.Text.Json;
using LabMonitor.Core.Communication;
using LabMonitor.Core.Management;
using LabMonitor.Infrastructure.Deployment;
using LabMonitor.Infrastructure.Windows.Registry;
using Microsoft.Extensions.Time.Testing;

namespace LabMonitor.Tests.Security;

public sealed class InstallSoftwareHandlerTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("lm-install-").FullName;
    private static readonly byte[] Installer = "MZ fake installer bytes"u8.ToArray();

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private sealed class Downloader(byte[] bytes) : IArtifactDownloader
    {
        public int Calls { get; private set; }
        public async Task<ApiResult> DownloadAsync(Guid taskId, Guid leaseId, Stream destination, long maxBytes, CancellationToken ct)
        {
            Calls++;
            await destination.WriteAsync(bytes, ct);
            return ApiResult.Success(200);
        }
    }

    private sealed class Storage(string directory) : IDeploymentStorage
    {
        public string PathFor(Guid taskId, string extension) => Path.Combine(directory, taskId.ToString("N") + extension);
        public string MsiExecPath => @"C:\Windows\System32\msiexec.exe";
    }

    private sealed class Runner(Func<ProcessRunResult> result, Action? onRun = null) : IProcessRunner
    {
        public List<(string File, IReadOnlyList<string> Args, bool FileExisted)> Runs { get; } = [];
        public Task<ProcessRunResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct)
        {
            Runs.Add((fileName, arguments, File.Exists(arguments.Count > 1 && arguments[0] == "/i" ? arguments[1] : fileName)));
            onRun?.Invoke();
            return Task.FromResult(result());
        }
    }

    private sealed class CancellationRunner : IProcessRunner
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Stopped { get; private set; }
        public async Task<ProcessRunResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct)
        {
            Started.TrySetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, ct); }
            finally { Stopped = true; }
            return new ProcessRunResult(0, false);
        }
    }

    private sealed class Apps : IInstalledApplications
    {
        public List<RegisteredApplication> Installed { get; } = [];
        public IReadOnlyList<RegisteredApplication> List() => Installed;
    }

    private sealed class Restart(bool pending) : IPendingRestart { public bool IsPending() => pending; }
    private sealed class Disk(long? free) : ISystemDiskSpace { public long? FreeBytes() => free; }

    private sealed record Setup(InstallSoftwareHandler Handler, Downloader Downloader, Runner Runner, Apps Apps, ActiveLease Lease);

    private Setup Create(Func<ProcessRunResult>? result = null, bool pendingRestart = false, long? free = 10L << 30, byte[]? served = null, bool installs = true)
    {
        var apps = new Apps();
        var runner = new Runner(result ?? (() => new ProcessRunResult(0, false)), () => { if (installs) apps.Installed.Add(new("Git", "2.56.1.2")); });
        var downloader = new Downloader(served ?? Installer);
        var lease = new ActiveLease();
        var handler = new InstallSoftwareHandler(downloader, new Storage(_directory), runner, apps, new Restart(pendingRestart), new Disk(free), lease, new FakeTimeProvider());
        return new Setup(handler, downloader, runner, apps, lease);
    }

    private static TaskEnvelope Envelope(string kind = "Exe", string extra = "", string? sha = null)
    {
        var json = $$"""
        {"DeploymentId":"{{Guid.NewGuid()}}","Sha256":"{{sha ?? Convert.ToHexString(SHA256.HashData(Installer))}}","Size":{{Installer.Length}},"Kind":"{{kind}}",
         "Arguments":["/VERYSILENT","/NORESTART"],"SuccessExitCodes":[0],"RebootExitCodes":[3010],"TimeoutMinutes":30,"MinFreeDiskMb":1024,
         "DetectionDisplayName":"Git","DetectionVersion":"2.56.1.2","DetectionVersionMatch":"Exact"{{extra}}}
        """;
        using var document = JsonDocument.Parse(json);
        var now = DateTimeOffset.UtcNow;
        return new TaskEnvelope(3, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, ManagementTaskType.InstallSoftware, document.RootElement.Clone(), now, now.AddHours(1));
    }

    private static Task NoProgress(int p, string m, CancellationToken ct) => Task.CompletedTask;

    [Fact]
    public async Task Lost_lease_during_installation_cancels_and_waits_for_the_runner()
    {
        var clock = new FakeTimeProvider();
        var runner = new CancellationRunner();
        var lease = new ActiveLease();
        var task = Envelope();
        lease.Set(task.TaskId, Guid.NewGuid());
        var handler = new InstallSoftwareHandler(new Downloader(Installer), new Storage(_directory), runner,
            new Apps(), new Restart(false), new Disk(10L << 30), lease, clock);
        using var cancellation = new CancellationTokenSource();
        Task Progress(int percent, string message, CancellationToken ct)
        {
            if (percent == 50) { cancellation.Cancel(); throw new InvalidOperationException("lease lost"); }
            return Task.CompletedTask;
        }
        var execution = handler.ExecuteAsync(task, Progress, cancellation.Token);
        await runner.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        for (var i = 0; i < 20 && !execution.IsCompleted; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(61));
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => execution.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.True(runner.Stopped);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    private static async Task<TaskOutcome> RunAsync(Setup setup, TaskEnvelope task)
    {
        setup.Lease.Set(task.TaskId, Guid.NewGuid());
        return await setup.Handler.ExecuteAsync(task, NoProgress, CancellationToken.None);
    }

    [Fact]
    public async Task Installs_then_confirms_the_application_and_version_and_removes_the_download()
    {
        var setup = Create();
        var outcome = await RunAsync(setup, Envelope());
        Assert.Equal(TaskOutcome.Succeeded, outcome.Outcome);
        Assert.Equal("Installed", outcome.Code);
        Assert.Contains("verified Git 2.56.1.2", outcome.Detail);
        var run = setup.Runner.Runs.Single();
        Assert.True(run.FileExisted);
        Assert.Equal(["/VERYSILENT", "/NORESTART"], run.Args);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task A_zero_exit_code_without_the_application_present_is_a_failure()
    {
        var setup = Create(installs: false);
        var outcome = await RunAsync(setup, Envelope());
        Assert.Equal(TaskOutcome.Failed, outcome.Outcome);
        Assert.Equal("VerificationFailed", outcome.Code);
    }

    [Fact]
    public async Task A_different_version_is_not_accepted_as_installed()
    {
        var setup = Create(installs: false);
        setup.Apps.Installed.Add(new("Git", "2.50.0"));
        var outcome = await RunAsync(setup, Envelope());
        Assert.Equal("VerificationFailed", outcome.Code);
        Assert.Contains("found Git 2.50.0", outcome.Detail);
    }

    [Fact]
    public async Task Restart_required_exit_code_is_reported_after_verification()
    {
        var setup = Create(() => new ProcessRunResult(3010, false));
        var outcome = await RunAsync(setup, Envelope());
        Assert.Equal(TaskOutcome.Succeeded, outcome.Outcome);
        Assert.Equal("InstalledRestartRequired", outcome.Code);
    }

    [Theory]
    [InlineData(1, false, "InstallerFailed")]
    [InlineData(null, true, "InstallerTimedOut")]
    public async Task Failed_or_timed_out_installers_are_failures(int? exit, bool timedOut, string code)
    {
        var setup = Create(() => new ProcessRunResult(exit, timedOut));
        var outcome = await RunAsync(setup, Envelope());
        Assert.Equal(TaskOutcome.Failed, outcome.Outcome);
        Assert.Equal(code, outcome.Code);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task Existing_installation_is_not_run_again()
    {
        var setup = Create();
        setup.Apps.Installed.Add(new("Git", "2.56.1.2"));
        var outcome = await RunAsync(setup, Envelope());
        Assert.Equal("AlreadyInstalled", outcome.Code);
        Assert.Empty(setup.Runner.Runs);
        Assert.Equal(0, setup.Downloader.Calls);
    }

    [Fact]
    public async Task Pending_restart_and_low_disk_space_stop_before_download()
    {
        var restart = Create(pendingRestart: true);
        Assert.Equal("PendingRestart", (await RunAsync(restart, Envelope())).Code);
        var disk = Create(free: 100L << 20);
        Assert.Equal("LowDiskSpace", (await RunAsync(disk, Envelope())).Code);
        var unknown = Create(free: null);
        Assert.Equal("LowDiskSpace", (await RunAsync(unknown, Envelope())).Code);
        Assert.Equal(0, restart.Downloader.Calls + disk.Downloader.Calls + unknown.Downloader.Calls);
    }

    [Fact]
    public async Task A_substituted_download_is_never_executed()
    {
        var setup = Create(served: "MZ different bytes, same length!"u8.ToArray()[..Installer.Length]);
        var outcome = await RunAsync(setup, Envelope());
        Assert.Equal("ChecksumMismatch", outcome.Code);
        Assert.Empty(setup.Runner.Runs);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task Msi_packages_run_through_msiexec_quietly_without_restarting()
    {
        var setup = Create();
        await RunAsync(setup, Envelope(kind: "Msi"));
        var run = setup.Runner.Runs.Single();
        Assert.Equal(@"C:\Windows\System32\msiexec.exe", run.File);
        Assert.Equal("/i", run.Args[0]);
        Assert.EndsWith(".msi", run.Args[1]);
        Assert.Equal(["/qn", "/norestart", "/VERYSILENT", "/NORESTART"], run.Args.Skip(2));
        Assert.True(run.FileExisted);
    }

    [Theory]
    [InlineData(",\"Command\":\"cmd /c\"")]
    [InlineData("", "Cab")]
    [InlineData("", "Exe", "XYZ")]
    public async Task Unexpected_parameters_are_rejected(string extra, string kind = "Exe", string? sha = null)
    {
        var setup = Create();
        var outcome = await RunAsync(setup, Envelope(kind, extra, sha));
        Assert.Equal(TaskOutcome.Rejected, outcome.Outcome);
        Assert.Empty(setup.Runner.Runs);
    }

    [Fact]
    public async Task Without_the_active_lease_nothing_is_downloaded()
    {
        var setup = Create();
        var outcome = await setup.Handler.ExecuteAsync(Envelope(), NoProgress, CancellationToken.None);
        Assert.Equal("DownloadFailed", outcome.Code);
        Assert.Empty(setup.Runner.Runs);
    }

    [Theory]
    [InlineData("Git", "Git", true)]
    [InlineData("git", "Git", true)]
    [InlineData("Git version 2.56", "Git*", true)]
    [InlineData("GitHub Desktop", "Git", false)]
    public void Name_matching_is_exact_unless_a_prefix_is_requested(string name, string pattern, bool expected) =>
        Assert.Equal(expected, InstallSoftwareHandler.NameMatches(name, pattern));

    [Theory]
    [InlineData("2.56.1.2", "2.56.1.2", "Exact", true)]
    [InlineData("2.57.0", "2.56.1.2", "Exact", false)]
    [InlineData("2.57.0", "2.56.1.2", "AtLeast", true)]
    [InlineData("2.50.0", "2.56.1.2", "AtLeast", false)]
    [InlineData(null, "2.56.1.2", "AtLeast", false)]
    public void Version_matching(string? installed, string expected, string match, bool result) =>
        Assert.Equal(result, InstallSoftwareHandler.VersionMatches(installed, expected, match));

    private sealed class FakeRegistry : IRegistryReader
    {
        public Dictionary<string, Dictionary<string, object?>> Keys { get; } = new(StringComparer.OrdinalIgnoreCase);
        public IReadOnlyList<string> GetSubKeyNames(RegistryRoot root, RegistryViewKind view, string path) =>
            Keys.Keys.Where(k => k.StartsWith($"{view}|{path}\\", StringComparison.OrdinalIgnoreCase)).Select(k => k[($"{view}|{path}\\").Length..]).ToList();
        public IReadOnlyDictionary<string, object?>? GetValues(RegistryRoot root, RegistryViewKind view, string path, IReadOnlyCollection<string> valueNames) =>
            Keys.GetValueOrDefault($"{view}|{path}");
    }

    [Fact]
    public void Registry_adapters_read_installed_applications_and_pending_restarts()
    {
        var registry = new FakeRegistry();
        const string uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        registry.Keys[$@"Registry64|{uninstall}\Git_is1"] = new() { ["DisplayName"] = "Git", ["DisplayVersion"] = "2.56.1.2" };
        registry.Keys[$@"Registry32|{uninstall}\{{7-Zip}}"] = new() { ["DisplayName"] = "7-Zip 26.06", ["DisplayVersion"] = "26.06" };
        registry.Keys[$@"Registry64|{uninstall}\NoName"] = new() { ["DisplayVersion"] = "1" };
        Assert.Equal([new("Git", "2.56.1.2", "Git_is1"), new("7-Zip 26.06", "26.06", "{7-Zip}")], new RegistryInstalledApplications(registry).List());

        Assert.False(new RegistryPendingRestart(registry).IsPending());
        registry.Keys[@"Registry64|SYSTEM\CurrentControlSet\Control\Session Manager"] = new() { ["PendingFileRenameOperations"] = new[] { @"\??\C:\x", "" } };
        Assert.True(new RegistryPendingRestart(registry).IsPending());
    }
}
