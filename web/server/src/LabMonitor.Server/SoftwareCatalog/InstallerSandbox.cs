using System.Diagnostics;

namespace LabMonitor.Server.SoftwareCatalog;

public enum SandboxRunStatus { Completed, Unavailable, Failed }

public sealed record SandboxResult(SandboxRunStatus Status, byte[] Output, string? Reason = null)
{
    public bool Succeeded => Status == SandboxRunStatus.Completed;
}

/// <summary>
/// Runs the system 7-Zip against one quarantined file inside a Bubblewrap sandbox. The uploaded
/// file is only ever data passed to 7-Zip's parsers; nothing from the upload is executed.
/// <list type="bullet">
/// <item>All namespaces are unshared, so there is no network interface except an unconfigured loopback.</item>
/// <item>The filesystem is a read-only root containing only <c>/usr</c> and the one file, bound read-only.</item>
/// <item>All capabilities are dropped, the environment is cleared and the session is detached.</item>
/// <item>prlimit bounds address space, CPU seconds, processes, open files and file writes; cores are disabled.</item>
/// <item>Wall-clock timeout, bounded stdout/stderr, and process-tree kill on any failure.</item>
/// </list>
/// Missing tools or a host that cannot create the namespaces yields <see cref="SandboxRunStatus.Unavailable"/>:
/// analysis then fails closed and reports that metadata is unavailable instead of running unsandboxed.
/// </summary>
public static class InstallerSandbox
{
    public const string Bwrap = "/usr/bin/bwrap";
    public const string Prlimit = "/usr/bin/prlimit";
    public const string SevenZip = "/usr/bin/7z";
    public const string SandboxedFile = "/input/artifact";
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);
    private const int MaxErrorBytes = 8 * 1024;

    private static readonly object ProbeLock = new();
    private static bool? probeResult;

    /// <summary>Tool paths are fixed absolute paths; PATH is never consulted.</summary>
    public static bool ToolsPresent() =>
        OperatingSystem.IsLinux() && File.Exists(Bwrap) && File.Exists(Prlimit) && File.Exists(SevenZip);

    /// <summary>The exact sandbox arguments. Tests run probe commands through this same list.</summary>
    public static IReadOnlyList<string> BuildArguments(string hostPath, IEnumerable<string> command) =>
    [
        "--unshare-all", "--die-with-parent", "--new-session", "--clearenv", "--cap-drop", "ALL",
        "--setenv", "LANG", "C.UTF-8", "--setenv", "PATH", "/usr/bin",
        "--ro-bind", "/usr", "/usr", "--symlink", "usr/bin", "/bin", "--symlink", "usr/lib", "/lib",
        "--symlink", "usr/lib64", "/lib64", "--dir", "/input", "--ro-bind", hostPath, SandboxedFile,
        "--proc", "/proc", "--dev", "/dev", "--dir", "/tmp", "--chdir", "/tmp", "--remount-ro", "/",
        "--", Prlimit, "--as=536870912", "--cpu=10", "--nproc=512", "--nofile=64", "--fsize=0", "--core=0", "--",
        .. command,
    ];

    /// <summary>
    /// 7-Zip arguments: technical listing ("l") or extraction to stdout ("e"), no wildcard matching,
    /// no progress, explicit format, and the fixed input path and member names after "--".
    /// </summary>
    public static string[] SevenZipCommand(string verb, string format, params string[] members) => verb switch
    {
        "l" => [SevenZip, "l", "-slt", "-bd", "-spd", "-sccUTF-8", "-t" + format, "--", SandboxedFile, .. members],
        "e" => [SevenZip, "e", "-so", "-bd", "-spd", "-sccUTF-8", "-t" + format, "--", SandboxedFile, .. members],
        _ => throw new ArgumentOutOfRangeException(nameof(verb)),
    };

    /// <summary>Confirms once per process that the host can create the sandbox (user namespaces may be disabled).</summary>
    public static async Task<bool> IsAvailableAsync(CancellationToken ct)
    {
        lock (ProbeLock) { if (probeResult is { } known) return known; }
        if (!ToolsPresent()) return Remember(false);
        var probe = Path.GetTempFileName();
        try
        {
            var result = await RunAsync(probe, ["/usr/bin/true"], 1024, TimeSpan.FromSeconds(10), ct, skipProbe: true);
            return Remember(result.Succeeded);
        }
        finally { File.Delete(probe); }

        static bool Remember(bool value) { lock (ProbeLock) probeResult = value; return value; }
    }

    public static Task<SandboxResult> RunSevenZipAsync(string hostPath, string[] sevenZipCommand, int maxOutputBytes, CancellationToken ct) =>
        RunAsync(hostPath, sevenZipCommand, maxOutputBytes, DefaultTimeout, ct);

    public static async Task<SandboxResult> RunAsync(string hostPath, IEnumerable<string> command, int maxOutputBytes,
        TimeSpan timeout, CancellationToken ct, bool skipProbe = false)
    {
        if (!skipProbe && !await IsAvailableAsync(ct)) return new(SandboxRunStatus.Unavailable, [], "Sandbox unavailable");
        if (!Path.IsPathFullyQualified(hostPath) || !File.Exists(hostPath)) return new(SandboxRunStatus.Failed, [], "Input missing");

        var info = new ProcessStartInfo(Bwrap)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var arg in BuildArguments(hostPath, command)) info.ArgumentList.Add(arg);
        // Nothing from the server's environment (connection strings, keys) reaches the sandbox.
        info.Environment.Clear();

        using var process = new Process { StartInfo = info };
        try
        {
            if (!process.Start()) return new(SandboxRunStatus.Unavailable, [], "Sandbox did not start");
            process.StandardInput.Close();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(timeout);
            var output = ReadBoundedAsync(process.StandardOutput.BaseStream, maxOutputBytes, deadline.Token);
            var error = ReadBoundedAsync(process.StandardError.BaseStream, MaxErrorBytes, deadline.Token);
            await Task.WhenAll(output, error, process.WaitForExitAsync(deadline.Token));
            return process.ExitCode == 0
                ? new(SandboxRunStatus.Completed, output.Result)
                : new(SandboxRunStatus.Failed, [], $"Exit code {process.ExitCode}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return new(SandboxRunStatus.Failed, [], "Timed out"); }
        catch (OutputLimitException) { return new(SandboxRunStatus.Failed, [], "Output limit exceeded"); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return new(SandboxRunStatus.Unavailable, [], ex.GetType().Name);
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        }
    }

    private static async Task<byte[]> ReadBoundedAsync(Stream stream, int max, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > max) throw new OutputLimitException();
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    private sealed class OutputLimitException : Exception;
}
