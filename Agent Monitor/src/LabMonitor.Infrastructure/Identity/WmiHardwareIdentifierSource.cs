using LabMonitor.Core.Identity;
using LabMonitor.Infrastructure.Windows.Wmi;
using Microsoft.Extensions.Logging;

namespace LabMonitor.Infrastructure.Identity;

public sealed class WmiHardwareIdentifierSource(IWmiClient wmi, ILogger<WmiHardwareIdentifierSource> logger)
    : IHardwareIdentifierSource
{
    public Task<HardwareIdentifiers?> TryGetAsync(CancellationToken cancellationToken)
    {
        try
        {
            var uuid = wmi.Query("SELECT UUID FROM Win32_ComputerSystemProduct").FirstOrDefault()?.GetString("UUID");
            var serial = wmi.Query("SELECT SerialNumber FROM Win32_BIOS").FirstOrDefault()?.GetString("SerialNumber");
            return Task.FromResult<HardwareIdentifiers?>(new HardwareIdentifiers(uuid, serial));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug("Hardware identifiers unavailable: {Reason}", ex.Message);
            return Task.FromResult<HardwareIdentifiers?>(null);
        }
    }
}
