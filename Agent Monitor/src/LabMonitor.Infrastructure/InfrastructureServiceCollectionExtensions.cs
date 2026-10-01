using LabMonitor.Core.Identity;
using LabMonitor.Infrastructure.Identity;
using LabMonitor.Infrastructure.Windows.Wmi;
using Microsoft.Extensions.DependencyInjection;

namespace LabMonitor.Infrastructure;

public static class InfrastructureServiceCollectionExtensions
{
    /// <summary>Registers Windows collectors, local persistence and communication.</summary>
    public static IServiceCollection AddLabMonitorInfrastructure(this IServiceCollection services)
    {
        if (OperatingSystem.IsWindows())
        {
            services.AddSingleton<IWmiClient, WmiClient>();
        }
        else
        {
            services.AddSingleton<IWmiClient, UnsupportedWmiClient>();
        }

        services.AddSingleton<IIdentityStore, FileIdentityStore>();
        services.AddSingleton<IHardwareIdentifierSource, WmiHardwareIdentifierSource>();
        return services;
    }
}
