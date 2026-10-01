using System.Text.Json;
using LabMonitor.Core.Configuration;
using LabMonitor.Core.Identity;
using LabMonitor.Core.Inventory;
using LabMonitor.Core.Models;
using LabMonitor.Core.Serialization;
using LabMonitor.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LabMonitor.Agent.Diagnostics;

/// <summary>
/// <c>--collect</c>: runs every collector once and prints the result as JSON. Never
/// contacts the server and opens no network listener; output goes only to stdout or a file.
/// </summary>
internal static class CollectCommand
{
    public static async Task<int> RunAsync(IHost host, string? outputPath, CancellationToken cancellationToken)
    {
        var services = host.Services;
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("LabMonitor.Agent.Collect");
        var runtime = services.GetRequiredService<AgentRuntimeInfo>();

        var identity = await TryGetIdentityAsync(services, logger, cancellationToken).ConfigureAwait(false);

        var sampler = services.GetRequiredService<PerformanceSampler>();
        sampler.Prime();
        var hardware = await services.GetRequiredService<HardwareInventoryService>()
            .CollectAsync(cancellationToken).ConfigureAwait(false);
        var software = await services.GetRequiredService<SoftwareInventoryService>()
            .CollectAsync(cancellationToken).ConfigureAwait(false);

        var changes = await CompareWithBaselinesAsync(services, identity.InstallationId, hardware, software, cancellationToken).ConfigureAwait(false);

        var report = new DiagnosticReport
        {
            GeneratedAtUtc = DateTimeOffset.UtcNow,
            AgentVersion = runtime.AgentVersion,
            Environment = runtime.Environment,
            Identity = identity,
            Hardware = hardware.Inventory,
            Software = software.Inventory,
            // Inventory collection takes well over a second, so the CPU average is meaningful.
            Performance = sampler.Sample(),
            ChangeDetection = changes,
            Issues = [.. hardware.Issues, .. software.Issues],
        };

        var json = JsonSerializer.Serialize(report, AgentJson.Indented);
        if (outputPath is null)
        {
            await Console.Out.WriteLineAsync(json).ConfigureAwait(false);
        }
        else
        {
            var fullPath = Path.GetFullPath(outputPath);
            await File.WriteAllTextAsync(fullPath, json, cancellationToken).ConfigureAwait(false);
            logger.LogInformation("Diagnostic inventory written to {OutputPath}", fullPath);
        }

        return ExitCodes.Success;
    }

    /// <summary>Read-only: shows what the next inventory reports would contain without changing any baseline.</summary>
    private static async Task<DiagnosticChangeDetection> CompareWithBaselinesAsync(
        IServiceProvider services,
        Guid? installationId,
        HardwareCollectionResult hardware,
        SoftwareCollectionResult software,
        CancellationToken cancellationToken)
    {
        var store = services.GetRequiredService<IInventoryBaselineStore>();
        var hardwareBaseline = await store.LoadHardwareAsync(cancellationToken).ConfigureAwait(false);
        var softwareBaseline = await store.LoadSoftwareAsync(cancellationToken).ConfigureAwait(false);
        if (hardwareBaseline?.InstallationId != installationId)
        {
            hardwareBaseline = null;
        }

        if (softwareBaseline?.InstallationId != installationId)
        {
            softwareBaseline = null;
        }

        var hardwareProfile = InventoryProjection.WithFallback(InventoryProjection.ToProfile(hardware.Inventory), hardwareBaseline?.Profile);
        var softwareProfile = software.Inventory is null ? null : InventoryProjection.ToProfile(software.Inventory);

        return new DiagnosticChangeDetection(
            InventoryFingerprint.Compute(hardwareProfile),
            softwareProfile is null ? null : InventoryFingerprint.Compute(softwareProfile),
            hardwareBaseline?.DeliveredAtUtc,
            softwareBaseline?.DeliveredAtUtc,
            [
                .. InventoryDiffer.Compare(hardwareBaseline?.Profile, hardwareProfile),
                .. softwareProfile is null ? [] : InventoryDiffer.Compare(softwareBaseline?.Profile, softwareProfile),
            ]);
    }

    private static async Task<DiagnosticIdentity> TryGetIdentityAsync(
        IServiceProvider services, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            var identity = await services.GetRequiredService<IAgentIdentityProvider>()
                .InitializeAsync(cancellationToken).ConfigureAwait(false);
            return new DiagnosticIdentity(identity.InstallationId, identity.DeviceId, identity.CreatedAtUtc, identity.PreviousInstallationId, null);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            logger.LogWarning("Installation identity unavailable: {Reason}", ex.Message);
            return new DiagnosticIdentity(null, null, null, null, "Identity not accessible by the current user. Run elevated, or start the service once.");
        }
    }
}

internal sealed record DiagnosticIdentity(
    Guid? InstallationId,
    string? DeviceId,
    DateTimeOffset? CreatedAtUtc,
    Guid? PreviousInstallationId,
    string? Note);

internal sealed record DiagnosticReport
{
    public required DateTimeOffset GeneratedAtUtc { get; init; }

    public required string AgentVersion { get; init; }

    public required string Environment { get; init; }

    public required DiagnosticIdentity Identity { get; init; }

    public HardwareInventory? Hardware { get; init; }

    public SoftwareInventory? Software { get; init; }

    public PerformanceSample? Performance { get; init; }

    public DiagnosticChangeDetection? ChangeDetection { get; init; }

    public IReadOnlyList<CollectionIssue> Issues { get; init; } = [];
}

/// <summary>Changes relative to the last inventory the server acknowledged (empty when there is no baseline yet).</summary>
internal sealed record DiagnosticChangeDetection(
    string HardwareFingerprint,
    string? SoftwareFingerprint,
    DateTimeOffset? HardwareBaselineDeliveredAtUtc,
    DateTimeOffset? SoftwareBaselineDeliveredAtUtc,
    IReadOnlyList<InventoryChange> ChangesSinceLastDelivery);
