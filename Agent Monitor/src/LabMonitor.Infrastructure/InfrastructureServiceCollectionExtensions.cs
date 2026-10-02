using System.Runtime.Versioning;
using LabMonitor.Core.Collectors;
using LabMonitor.Core.Identity;
using LabMonitor.Core.Inventory;
using LabMonitor.Core.Models;
using LabMonitor.Core.Persistence;
using LabMonitor.Core.Security;
using LabMonitor.Infrastructure.Collectors;
using LabMonitor.Infrastructure.Communication;
using LabMonitor.Infrastructure.Identity;
using LabMonitor.Infrastructure.Persistence;
using LabMonitor.Infrastructure.Security;
using LabMonitor.Infrastructure.Windows.Native;
using LabMonitor.Infrastructure.Windows.Registry;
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
            services.AddSingleton<IRegistryReader, WindowsRegistryReader>();
            services.AddSingleton<ISystemMetrics, WindowsSystemMetrics>();
            AddProtectedCredentialStore(services);
        }
        else
        {
            // Development/test hosts only: Windows-specific sources report "unsupported".
            services.AddSingleton<IWmiClient, UnsupportedWmiClient>();
            services.AddSingleton<IRegistryReader, UnsupportedRegistryReader>();
            services.AddSingleton<ISystemMetrics, UnsupportedSystemMetrics>();
            services.AddSingleton<InMemoryDeviceCredentialStore>();
            services.AddSingleton<IDeviceCredentialStore>(sp => sp.GetRequiredService<InMemoryDeviceCredentialStore>());
            services.AddSingleton<IDeviceCredentialProvider>(sp => sp.GetRequiredService<InMemoryDeviceCredentialStore>());
            services.AddSingleton<IEnrollmentCodeStore, EnvironmentEnrollmentCodeStore>();
        }

        services.AddSingleton<IVolumeProvider, DriveVolumeProvider>();

        services.AddSingleton<IIdentityStore, FileIdentityStore>();
        services.AddSingleton<IOutbox, FileOutbox>();
        services.AddSingleton<IInventoryBaselineStore, FileInventoryBaselineStore>();
        services.AddSingleton<ILocalAgentStatusStore, FileLocalAgentStatusStore>();
        services.AddSingleton<IHardwareIdentifierSource, WmiHardwareIdentifierSource>();

        services.AddSingleton<ICollector<ComputerInfo>, ComputerCollector>();
        services.AddSingleton<ICollector<OperatingSystemInfo>, OperatingSystemCollector>();
        services.AddSingleton<ICollector<ProcessorInfo>, ProcessorCollector>();
        services.AddSingleton<ICollector<MemoryInfo>, MemoryCollector>();
        services.AddSingleton<ICollector<StorageInfo>, StorageCollector>();
        services.AddSingleton<ICollector<NetworkInfo>, NetworkCollector>();

        services.AddSingleton(SystemArchitectureInfo.Current);
        services.AddSingleton<ICollector<SoftwareInventory>, InstalledSoftwareCollector>();

        services.AddAgentCommunication();
        return services;
    }

    [SupportedOSPlatform("windows")]
    private static void AddProtectedCredentialStore(IServiceCollection services)
    {
        services.AddSingleton<DpapiDeviceCredentialStore>();
        services.AddSingleton<IDeviceCredentialStore>(sp => sp.GetRequiredService<DpapiDeviceCredentialStore>());
        services.AddSingleton<IDeviceCredentialProvider>(sp => sp.GetRequiredService<DpapiDeviceCredentialStore>());
        services.AddSingleton<IEnrollmentCodeStore, DpapiEnrollmentCodeStore>();
    }
}
