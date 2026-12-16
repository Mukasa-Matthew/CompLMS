using System.Diagnostics;
using LabMonitor.Core.Collectors;
using LabMonitor.Core.Configuration;
using LabMonitor.Core.Management;
using LabMonitor.Infrastructure.Windows.Registry;

namespace LabMonitor.Infrastructure.Deployment;

// AWAITING WINDOWS VERIFICATION: the registry, disk and process behaviour below is covered by tests with
// fakes on Linux; real installation must be verified on a Windows computer (docs/windows-test-guide.md).

/// <summary>Machine-wide applications from the 64-bit and 32-bit Uninstall keys.</summary>
public sealed class RegistryInstalledApplications(IRegistryReader registry) : IInstalledApplications
{
    private const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private static readonly string[] Values = ["DisplayName", "DisplayVersion", "UninstallString", "WindowsInstaller"];

    public IReadOnlyList<RegisteredApplication> List()
    {
        var found = new List<RegisteredApplication>();
        foreach (var view in new[] { RegistryViewKind.Registry64, RegistryViewKind.Registry32 })
        {
            foreach (var key in registry.GetSubKeyNames(RegistryRoot.LocalMachine, view, UninstallPath))
            {
                var values = registry.GetValues(RegistryRoot.LocalMachine, view, $@"{UninstallPath}\{key}", Values);
                if (values?.GetValueOrDefault("DisplayName") is string { Length: > 0 } name)
                    found.Add(new RegisteredApplication(name, values.GetValueOrDefault("DisplayVersion") as string, key,
                        values.GetValueOrDefault("UninstallString") as string, values.GetValueOrDefault("WindowsInstaller") is int and 1));
            }
        }
        return found;
    }
}

/// <summary>The three standard indicators that Windows needs a restart before more changes are made.</summary>
public sealed class RegistryPendingRestart(IRegistryReader registry) : IPendingRestart
{
    public bool IsPending() =>
        registry.GetValues(RegistryRoot.LocalMachine, RegistryViewKind.Registry64, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending", []) is not null ||
        registry.GetValues(RegistryRoot.LocalMachine, RegistryViewKind.Registry64, @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired", []) is not null ||
        registry.GetValues(RegistryRoot.LocalMachine, RegistryViewKind.Registry64, @"SYSTEM\CurrentControlSet\Control\Session Manager", ["PendingFileRenameOperations"])
            ?.GetValueOrDefault("PendingFileRenameOperations") is string[] { Length: > 0 };
}

public sealed class SystemDiskSpace(IVolumeProvider volumes) : ISystemDiskSpace
{
    public long? FreeBytes()
    {
        var root = Path.GetPathRoot(Environment.SystemDirectory);
        if (string.IsNullOrEmpty(root)) return null;
        var volume = volumes.GetFixedVolumes().FirstOrDefault(v => string.Equals(v.Name.TrimEnd('\\', '/'), root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase));
        return volume is null ? null : (long)Math.Min(volume.FreeBytes, long.MaxValue);
    }
}

/// <summary>Runs a program directly: no shell, arguments passed as a list, process tree killed on timeout.</summary>
public sealed class ProcessRunner : IProcessRunner
{
    public async Task<ProcessRunResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(fileName) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(fileName) ?? "" };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("The installer could not be started.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            return new ProcessRunResult(process.ExitCode, false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            if (cancellationToken.IsCancellationRequested) throw;
            return new ProcessRunResult(null, true);
        }
    }
}

/// <summary>Installers are kept under the agent's protected state directory and deleted after use.</summary>
public sealed class FileDeploymentStorage(AgentPaths paths) : IDeploymentStorage
{
    public string PathFor(Guid taskId, string extension)
    {
        if (extension is not (".exe" or ".msi")) throw new ArgumentOutOfRangeException(nameof(extension));
        var directory = Path.Combine(paths.StateDirectory, "downloads");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, taskId.ToString("N") + extension);
    }

    public string MsiExecPath => Path.Combine(Environment.SystemDirectory, "msiexec.exe");

    /// <summary>Only administrators can write here, so an uninstaller found in these folders was placed by an installation.</summary>
    public IReadOnlyList<string> UninstallRoots { get; } =
        new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
            .Select(Environment.GetFolderPath).Where(p => p.Length > 3).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
}
