using LabMonitor.Core.Identity;
using Microsoft.Extensions.Hosting;

namespace LabMonitor.Agent.Workers;

/// <summary>
/// Establishes the installation identity before any worker starts. Registered first;
/// hosted services start sequentially, so a failure here prevents the agent from
/// running without a persistent identity (the service then fails and SCM recovers it).
/// </summary>
internal sealed class IdentityInitializer(IAgentIdentityProvider identityProvider) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => identityProvider.InitializeAsync(cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
