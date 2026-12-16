using System.Diagnostics;
using System.Runtime.InteropServices;
using LabMonitor.Server.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace LabMonitor.Server.Tests;

public sealed class ManagementBootstrapProcessTests
{
    [Fact]
    public async Task Local_bootstrap_command_runs_as_a_separate_process_and_cannot_repeat()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await LabMonitorTestServer.StartAsync();
        var connection = await server.WithDbAsync(db => Task.FromResult(db.Database.GetConnectionString()!));
        var root = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));
        var host = Path.Combine(root, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        async Task<int> RunAsync()
        {
            var info = new ProcessStartInfo(host) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            info.ArgumentList.Add(typeof(Program).Assembly.Location);
            info.ArgumentList.Add("--bootstrap-management-admin");
            info.ArgumentList.Add("admin");
            info.Environment["DOTNET_ROOT"] = root;
            info.Environment["ConnectionStrings__LabMonitor"] = connection;
            using var process = Process.Start(info)!;
            var stdout = process.StandardOutput.ReadToEndAsync(ct);
            var stderr = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            await Task.WhenAll(stdout, stderr);
            return process.ExitCode;
        }
        Assert.Equal(0, await RunAsync());
        Assert.Equal(1, await RunAsync());
        Assert.Equal(1, await server.WithDbAsync(db => db.ManagementRoleGrants.CountAsync(g => g.Role == "ManagementAdministrator", ct)));
    }
}
