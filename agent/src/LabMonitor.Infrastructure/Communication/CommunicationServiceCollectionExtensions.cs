using System.Net;
using System.Net.Http.Headers;
using LabMonitor.Core.Communication;
using LabMonitor.Core.Configuration;
using LabMonitor.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace LabMonitor.Infrastructure.Communication;

internal static class CommunicationServiceCollectionExtensions
{
    public static IServiceCollection AddAgentCommunication(this IServiceCollection services)
    {
        services
            .AddHttpClient(HttpAgentApiClient.HttpClientName, (sp, client) =>
            {
                var options = sp.GetRequiredService<IOptions<AgentOptions>>().Value;
                var runtime = sp.GetRequiredService<AgentRuntimeInfo>();
                client.Timeout = options.RequestTimeout;
                client.MaxResponseContentBufferSize = HttpAgentApiClient.MaxResponseBytes;
                client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("LabMonitorAgent", runtime.AgentVersion));
                client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                // TLS certificate validation is intentionally left at the platform default.
                AllowAutoRedirect = false,
                UseCookies = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                ConnectTimeout = TimeSpan.FromSeconds(15),
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                PooledConnectionIdleTimeout = TimeSpan.FromSeconds(90),
                MaxConnectionsPerServer = 2,
                MaxResponseHeadersLength = 64,
            });

        services.AddSingleton<HttpAgentApiClient>();
        services.AddSingleton<IEnrollmentClient>(sp => sp.GetRequiredService<HttpAgentApiClient>());
        services.AddSingleton<LabMonitor.Core.Management.IManagementApiClient>(sp => sp.GetRequiredService<HttpAgentApiClient>());
        services.AddSingleton<LabMonitor.Core.Management.IArtifactDownloader>(sp => sp.GetRequiredService<HttpAgentApiClient>());
        services.AddSingleton<IAgentApiClient>(sp => sp.GetRequiredService<AgentRuntimeInfo>().NoSend
            ? ActivatorUtilities.CreateInstance<NoSendApiClient>(sp)
            : ActivatorUtilities.CreateInstance<EnrollingApiClient>(sp, sp.GetRequiredService<HttpAgentApiClient>()));

        return services;
    }
}
