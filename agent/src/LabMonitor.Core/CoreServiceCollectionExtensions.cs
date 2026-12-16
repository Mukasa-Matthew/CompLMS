using LabMonitor.Core.Communication;
using LabMonitor.Core.Identity;
using LabMonitor.Core.Inventory;
using LabMonitor.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace LabMonitor.Core;

public static class CoreServiceCollectionExtensions
{
    /// <summary>Registers platform-neutral application services.</summary>
    public static IServiceCollection AddLabMonitorCore(this IServiceCollection services)
    {
        services.AddSingleton<IAgentIdentityProvider, AgentIdentityService>();
        services.AddSingleton<HardwareInventoryService>();
        services.AddSingleton<SoftwareInventoryService>();
        services.AddSingleton<PerformanceSampler>();
        services.AddSingleton<AgentStatusTracker>();
        services.AddSingleton<PayloadFactory>();
        services.AddSingleton<LabMonitor.Core.Configuration.SoftwareScanPolicy>();
        services.AddSingleton<HeartbeatService>();
        services.AddSingleton<ConnectionHealth>();
        services.AddSingleton<DeviceEnrollmentService>();
        services.AddSingleton<DeliverySignal>();
        services.AddSingleton<OutboundDispatcher>();
        services.AddSingleton<InventoryCoordinator>();
        services.AddSingleton<IInventoryDeliveryListener, InventoryBaselineUpdater>();
        // Only allowlisted, typed handlers exist. RefreshInventory is read-only.
        services.AddSingleton<LabMonitor.Core.Management.IManagementTaskHandler, LabMonitor.Core.Management.RefreshInventoryHandler>();
        // Power and session handlers only run when listed in Management:AllowedTaskTypes (none by default).
        foreach (var type in new[] { LabMonitor.Core.Management.ManagementTaskType.RestartDevice, LabMonitor.Core.Management.ManagementTaskType.ShutdownDevice, LabMonitor.Core.Management.ManagementTaskType.SleepDevice })
            services.AddSingleton<LabMonitor.Core.Management.IManagementTaskHandler>(sp => new LabMonitor.Core.Management.PowerTaskHandler(type,
                sp.GetRequiredService<LabMonitor.Core.Management.IPowerControl>(), sp.GetRequiredService<LabMonitor.Core.Management.IInteractiveSessions>()));
        services.AddSingleton<LabMonitor.Core.Management.IManagementTaskHandler, LabMonitor.Core.Management.LockWorkstationHandler>();
        services.AddSingleton<LabMonitor.Core.Management.IManagementTaskHandler, LabMonitor.Core.Management.WakeOnLanRelayHandler>();
        services.AddSingleton<LabMonitor.Core.Management.ActiveLease>();
        services.AddSingleton<LabMonitor.Core.Management.IManagementTaskHandler, LabMonitor.Core.Management.InstallSoftwareHandler>();
        services.AddSingleton<LabMonitor.Core.Management.IManagementTaskHandler, LabMonitor.Core.Management.UninstallSoftwareHandler>();
        services.AddSingleton<LabMonitor.Core.Management.ManagementTaskProcessor>();
        return services;
    }
}
