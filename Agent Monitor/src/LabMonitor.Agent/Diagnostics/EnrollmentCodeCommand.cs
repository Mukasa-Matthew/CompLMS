using LabMonitor.Core.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LabMonitor.Agent.Diagnostics;

/// <summary>
/// <c>--set-enrollment-code</c>: stores the site enrollment code given by the installer.
/// The code is read from standard input so it never appears in process listings or shell history.
/// </summary>
internal static class EnrollmentCodeCommand
{
    public static async Task<int> RunAsync(IHost host, TextReader input, CancellationToken cancellationToken)
    {
        if (!Console.IsInputRedirected)
        {
            Console.Write("Enrollment code: ");
        }

        var code = EnrollmentCode.Normalize(await input.ReadLineAsync(cancellationToken));
        if (code is null)
        {
            Console.Error.WriteLine(
                $"Invalid enrollment code. Expected {EnrollmentCode.MinLength}-{EnrollmentCode.MaxLength} letters, digits or dashes, e.g. K7QM-2XRP-9TWD-HC4B.");
            return ExitCodes.InvalidArguments;
        }

        await host.Services.GetRequiredService<IEnrollmentCodeStore>().SaveAsync(code, cancellationToken);
        host.Services.GetRequiredService<ILoggerFactory>()
            .CreateLogger(typeof(EnrollmentCodeCommand))
            .LogInformation("Enrollment code updated by the installer.");
        Console.WriteLine("Enrollment code stored (protected). The service uses it the next time it starts.");
        return ExitCodes.Success;
    }
}
