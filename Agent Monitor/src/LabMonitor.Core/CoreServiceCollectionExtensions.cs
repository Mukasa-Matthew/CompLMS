using LabMonitor.Core.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace LabMonitor.Core;

public static class CoreServiceCollectionExtensions
{
    /// <summary>Registers platform-neutral application services.</summary>
    public static IServiceCollection AddLabMonitorCore(this IServiceCollection services)
    {
        services.AddSingleton<IAgentIdentityProvider, AgentIdentityService>();
        return services;
    }
}
