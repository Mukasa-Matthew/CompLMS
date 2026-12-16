using System.Text;
using System.Text.Json;
using LabMonitor.Server.Data;
using LabMonitor.Server.Management;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LabMonitor.Server.SoftwareCatalog;

/// <summary>One approved package version sent to one computer. Its state follows the underlying task.</summary>
public sealed class SoftwareDeployment
{
    public Guid Id { get; set; }
    public Guid PackageVersionId { get; set; }
    public Guid DeviceId { get; set; }
    public Guid TaskId { get; set; }
    /// <summary><see cref="DeploymentActions.Install"/> or <see cref="DeploymentActions.Uninstall"/>.</summary>
    public string Action { get; set; } = DeploymentActions.Install;
    /// <summary>Set when the deployment is part of a staged rollout to several computers.</summary>
    public Guid? RolloutId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public required string CreatedBy { get; set; }
    /// <summary>The approved execution settings that were sent (proof of what ran).</summary>
    public required string ExecutionHash { get; set; }
    public string State { get; set; } = TaskStates.Queued;
    public string? ResultCode { get; set; }
    public string? ResultDetail { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}

public sealed record ReadinessCheck(string Name, string Status, string Detail)
{
    public const string Pass = "Pass";
    public const string Warn = "Warn";
    public const string Fail = "Fail";
}

public sealed record DeploymentReadiness(bool CanDeploy, IReadOnlyList<ReadinessCheck> Checks);

public static class DeploymentActions
{
    public const string Install = "Install";
    public const string Uninstall = "Uninstall";
    public static bool IsValid(string? action) => action is Install or Uninstall;
    public static string TaskTypeFor(string action) => action == Uninstall ? Deployments.UninstallTaskType : Deployments.TaskType;
}

/// <summary>
/// Single-computer deployment of an approved version. Readiness is checked here for the operator and
/// again by the agent on the computer, which is authoritative for disk space, pending restarts and
/// whether the application is already installed.
/// </summary>
public sealed class Deployments(ServerDbContext db, TimeProvider time, IOptions<ServerOptions> options, ManagementKeyStore keys)
{
    public const string TaskType = "InstallSoftware";
    public const string UninstallTaskType = "UninstallSoftware";
    public static readonly string[] TaskTypes = [TaskType, UninstallTaskType];
    public static readonly TimeSpan OnlineWindow = TimeSpan.FromMinutes(10);
    /// <summary>Offline computers install when they reconnect, within this time.</summary>
    public static readonly TimeSpan DeploymentLifetime = TimeSpan.FromHours(23);

    public async Task<DeploymentReadiness?> CheckAsync(Guid versionId, Guid deviceId, CancellationToken ct, string action = DeploymentActions.Install)
    {
        var loaded = await LoadAsync(versionId, deviceId, ct);
        return loaded is null ? null : Evaluate(loaded, await new ManagementRecovery(db, time, options, keys).GetStatusAsync(ct), action);
    }

    public async Task<DispatchResult<SoftwareDeployment>> CreateAsync(Guid versionId, Guid deviceId, string actor, CancellationToken ct, string action = DeploymentActions.Install)
    {
        if (!DeploymentActions.IsValid(action)) return DispatchResult<SoftwareDeployment>.Fail(400, "Unknown action.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, ct);
        var loaded = await LoadAsync(versionId, deviceId, ct);
        if (loaded is null) return DispatchResult<SoftwareDeployment>.Fail(404, "Package version or computer not found.");
        var status = await new ManagementRecovery(db, time, options, keys).GetStatusAsync(ct);
        var (deployment, readiness) = await QueueAsync(loaded, status, actor, action, null, ct);
        if (deployment is null)
            return DispatchResult<SoftwareDeployment>.Fail(409, string.Join(" ", readiness.Checks.Where(c => c.Status == ReadinessCheck.Fail).Select(c => c.Detail)));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return DispatchResult<SoftwareDeployment>.Ok(deployment);
    }

    /// <summary>Takes the management (shared) and package lifecycle locks, so a version cannot be revoked between the check and the insert.</summary>
    internal static async Task LockAsync(ServerDbContext db, CancellationToken ct)
    {
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock_shared(58219241530871631)", ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(58219241530871633)", ct);
    }

    /// <summary>For a rollout: loads, re-checks and queues one computer inside the caller's locked transaction. Nothing is saved here.</summary>
    internal async Task<(SoftwareDeployment? Deployment, DeploymentReadiness Readiness)> QueueForRolloutAsync(
        Guid versionId, Guid deviceId, ManagementStatus status, string actor, string action, Guid rolloutId, CancellationToken ct)
    {
        var loaded = await LoadAsync(versionId, deviceId, ct);
        if (loaded is null) return (null, new DeploymentReadiness(false, [new("Computer", ReadinessCheck.Fail, "The computer no longer exists.")]));
        return await QueueAsync(loaded, status, actor, action, rolloutId, ct);
    }

    private async Task<(SoftwareDeployment? Deployment, DeploymentReadiness Readiness)> QueueAsync(
        Loaded loaded, ManagementStatus status, string actor, string action, Guid? rolloutId, CancellationToken ct)
    {
        var readiness = Evaluate(loaded, status, action);
        if (!readiness.CanDeploy) return (null, readiness);
        var (version, artifact, device, _, _, _, _) = loaded;
        var now = time.GetUtcNow();
        var task = new DeviceTask
        {
            Id = Guid.NewGuid(), DeviceId = device.Id, Type = DeploymentActions.TaskTypeFor(action), State = TaskStates.Queued, CreatedAt = now, UpdatedAt = now,
            ExpiresAt = now + DeploymentLifetime, Generation = status.Generation!.Value, CreatedBy = actor,
        };
        var deployment = new SoftwareDeployment
        {
            Id = Guid.NewGuid(), PackageVersionId = version.Id, DeviceId = device.Id, TaskId = task.Id, Action = action, RolloutId = rolloutId,
            CreatedAt = now, CreatedBy = actor, ExecutionHash = version.ExecutionHash!,
        };
        task.Parameters = action == DeploymentActions.Uninstall ? UninstallParameters(deployment.Id, version, artifact) : Parameters(deployment.Id, version, artifact);
        db.DeviceTasks.Add(task);
        db.SoftwareDeployments.Add(deployment);
        var package = await db.SoftwarePackages.AsNoTracking().Where(p => p.Id == version.PackageId).Select(p => p.Name).SingleAsync(ct);
        db.Audit(now, actor, action == DeploymentActions.Uninstall ? "deployment.uninstall_created" : "deployment.created", device.Hostname,
            $"{package} {version.Version} ({deployment.Id})" + (rolloutId is { } r ? $" in rollout {r}" : "") + $"; settings {version.ExecutionHash}");
        return (deployment, readiness);
    }

    /// <summary>Called from the agent result path: mirrors the task outcome onto the deployment record.</summary>
    public static async Task RecordResultAsync(ServerDbContext db, Guid taskId, string state, string code, string? detail, DateTimeOffset now, string hostname, CancellationToken ct)
    {
        var deployment = await db.SoftwareDeployments.SingleOrDefaultAsync(d => d.TaskId == taskId, ct);
        if (deployment is null) return;
        deployment.State = state;
        deployment.ResultCode = code;
        deployment.ResultDetail = detail;
        deployment.CompletedAt = now;
        db.Audit(now, $"agent:{hostname}", "deployment.completed", hostname, $"{deployment.Id}: {state} ({code}) {detail}");
    }

    /// <summary>The installer may only be downloaded for an open lease of its own task, and only while still approved.</summary>
    public async Task<(string? Path, CatalogArtifact? Artifact, string? Error)> ArtifactForAsync(Device device, Guid taskId, Guid leaseId, CancellationToken ct)
    {
        if (!(await new ManagementRecovery(db, time, options, keys).GetStatusAsync(ct)).ExecutionEnabled)
            return (null, null, "Management recovery integrity is not established.");
        var now = time.GetUtcNow();
        var task = await db.DeviceTasks.AsNoTracking().SingleOrDefaultAsync(t => t.Id == taskId && t.DeviceId == device.Id && t.LeaseId == leaseId &&
            t.Type == TaskType && t.LeaseUntil > now && t.ExpiresAt > now && (t.State == TaskStates.Leased || t.State == TaskStates.Running), ct);
        if (task is null) return (null, null, "No open lease for this task.");
        var deployment = await db.SoftwareDeployments.AsNoTracking().SingleOrDefaultAsync(d => d.TaskId == taskId, ct);
        var version = deployment is null ? null : await db.PackageVersions.AsNoTracking().SingleOrDefaultAsync(v => v.Id == deployment.PackageVersionId, ct);
        var artifact = version is null ? null : await db.CatalogArtifacts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == version.ArtifactId, ct);
        if (deployment is null || version is null || artifact is null) return (null, null, "Deployment not found.");
        if (PackageLifecycle.DeploymentGate(version, artifact) is { } gate) return (null, null, gate);
        if (version.ExecutionHash != deployment.ExecutionHash) return (null, null, "The approved settings changed after this deployment was created.");
        var directory = options.Value.CatalogDirectory;
        if (directory is null || !Path.IsPathFullyQualified(directory)) return (null, null, "Catalog storage is not configured.");
        var file = new FileInfo(Path.Combine(directory, artifact.Id.ToString("N") + ".quarantine"));
        if (!file.Exists || file.LinkTarget is not null || file.Length != artifact.Size) return (null, null, "The stored installer is missing or changed.");
        db.Audit(time.GetUtcNow(), $"agent:{device.Hostname}", "deployment.artifact_delivered", device.Hostname, $"{deployment.Id}; {artifact.Sha256}");
        await db.SaveChangesAsync(ct);
        return (file.FullName, artifact, null);
    }

    private sealed record Loaded(PackageVersion Version, CatalogArtifact Artifact, Device Device, DeviceInventory? Software, DeviceInventory? Hardware, bool Pending, LicenseUse Licences);

    private async Task<Loaded?> LoadAsync(Guid versionId, Guid deviceId, CancellationToken ct)
    {
        var version = await db.PackageVersions.AsNoTracking().SingleOrDefaultAsync(v => v.Id == versionId, ct);
        var device = await db.Devices.AsNoTracking().SingleOrDefaultAsync(d => d.Id == deviceId, ct);
        if (version is null || device is null) return null;
        var artifact = await db.CatalogArtifacts.AsNoTracking().SingleAsync(a => a.Id == version.ArtifactId, ct);
        var inventories = await db.Inventories.AsNoTracking().Where(i => i.DeviceId == deviceId && (i.Section == "software" || i.Section == "hardware")).ToListAsync(ct);
        // One installation or removal at a time per computer; a task whose outcome is uncertain also blocks until reviewed.
        var pending = await db.DeviceTasks.AsNoTracking().AnyAsync(t => t.DeviceId == deviceId && (t.Type == TaskType || t.Type == UninstallTaskType) &&
            (t.State == TaskStates.Queued || t.State == TaskStates.Leased || t.State == TaskStates.Running || t.State == TaskStates.NeedsReview), ct);
        return new Loaded(version, artifact, device, inventories.FirstOrDefault(i => i.Section == "software"), inventories.FirstOrDefault(i => i.Section == "hardware"), pending,
            await LicenseUsage.ForPackageAsync(db, version.PackageId, ct));
    }

    private DeploymentReadiness Evaluate(Loaded x, ManagementStatus status, string action)
    {
        var (version, artifact, device, software, hardware, pending, licences) = x;
        var now = time.GetUtcNow();
        var checks = new List<ReadinessCheck>();
        void Add(string name, string result, string detail) => checks.Add(new(name, result, detail));
        var uninstall = action == DeploymentActions.Uninstall;
        var type = DeploymentActions.TaskTypeFor(action);
        var verb = uninstall ? "removal" : "installation";

        var gate = uninstall ? UninstallGate(version, artifact) : PackageLifecycle.DeploymentGate(version, artifact);
        Add("Approval", gate is not null ? ReadinessCheck.Fail : ReadinessCheck.Pass, gate ?? (uninstall
            ? $"Version {version.Version} was approved with a silent uninstall, and its settings are unchanged."
            : $"Version {version.Version} is approved; installer {artifact.Sha256[..12]}… and settings are unchanged."));
        var enabled = RemoteOperations.EnabledTaskTypes(options.Value).Contains(type);
        Add("Server", !enabled || !status.ExecutionEnabled ? ReadinessCheck.Fail : ReadinessCheck.Pass,
            !enabled ? $"Software {verb} is awaiting Windows verification and is not enabled on this server."
            : !status.ExecutionEnabled ? "Remote management is not active. " + string.Join(" ", status.Blockers) : "Remote management is active.");
        Add("Computer", device.IsBlocked ? ReadinessCheck.Fail : ReadinessCheck.Pass, device.IsBlocked ? "The computer is blocked." : device.Hostname);
        var allows = device.ManagementPolledAt is not null && (device.ManagementCapabilities ?? "").Split(',').Contains(type);
        Add("Agent", allows ? ReadinessCheck.Pass : ReadinessCheck.Fail, allows ? $"The agent allows software {verb}." : $"The computer's agent does not allow software {verb} (Management:AllowedTaskTypes).");
        var online = device.LastSeenAt >= now - OnlineWindow;
        Add("Connection", online ? ReadinessCheck.Pass : ReadinessCheck.Warn,
            online ? "Online." : $"Offline. It will run when it reconnects within {DeploymentLifetime.TotalHours:0} hours.");
        Add("Duplicate", pending ? ReadinessCheck.Fail : ReadinessCheck.Pass,
            pending ? "Another installation or removal is already pending or needs review on this computer." : "No other installation or removal is pending.");
        if (uninstall)
        {
            var found = InstalledEntries(version, software);
            const string rechecks = " The computer checks again and does nothing if it is not installed.";
            Add("Installed", found is { Count: > 0 } ? ReadinessCheck.Pass : ReadinessCheck.Warn,
                found is null ? "No software inventory yet." + rechecks
                : found.Count == 0 ? "Not installed according to the last inventory." + rechecks
                : $"Installed: {string.Join(", ", found)}.");
            return new DeploymentReadiness(checks.All(c => c.Status != ReadinessCheck.Fail), checks);
        }
        Add("Architecture", ArchitectureCheck(artifact, hardware, out var archDetail), archDetail);
        Add("Existing version", ExistingCheck(version, software, out var existing), existing);
        Add("Disk space", DiskCheck(version, artifact, hardware, out var diskDetail), diskDetail);
        if (licences.Seats is { } seats)
            Add("Licences", licences.RefusalFor(device.Id) is null ? ReadinessCheck.Pass : ReadinessCheck.Fail,
                licences.RefusalFor(device.Id) ?? (licences.Uses(device.Id)
                    ? $"This computer already counts as one of the licences in use ({licences.Used} of {seats})."
                    : $"{licences.Used} of {seats} licences in use; this computer will use one more."));
        if (version.RequiresLicense)
            Add("Licence", ReadinessCheck.Warn, "This application needs a licence or activation, which LabMonitor does not perform. " + (version.LicenseNote ?? ""));
        return new DeploymentReadiness(checks.All(c => c.Status != ReadinessCheck.Fail), checks);
    }

    private static string ArchitectureCheck(CatalogArtifact artifact, DeviceInventory? hardware, out string detail)
    {
        var os = Read(hardware, "operatingSystem", "architecture");
        if (artifact.Architecture is null || os is null) { detail = "Unknown; the installer checks this itself."; return ReadinessCheck.Warn; }
        var is64 = os.Contains("64", StringComparison.Ordinal);
        if (artifact.Architecture is "x64" or "ARM64" && !is64) { detail = $"The installer is {artifact.Architecture}; Windows is {os}."; return ReadinessCheck.Fail; }
        detail = $"Installer {artifact.Architecture}; Windows {os}.";
        return ReadinessCheck.Pass;
    }

    private static string ExistingCheck(PackageVersion version, DeviceInventory? software, out string detail)
    {
        var matches = InstalledEntries(version, software);
        if (matches is null) { detail = "No software inventory yet."; return ReadinessCheck.Warn; }
        if (matches.Count == 0) { detail = "Not installed according to the last inventory."; return ReadinessCheck.Pass; }
        detail = $"Installed: {string.Join(", ", matches)}. The computer verifies again and skips installation if the version already matches.";
        return ReadinessCheck.Warn;
    }

    /// <summary>Applications in the last inventory matching the version's name rule; null when unknown.</summary>
    private static List<string>? InstalledEntries(PackageVersion version, DeviceInventory? software)
    {
        if (software is null || version.DetectionDisplayName is null) return null;
        using var document = JsonDocument.Parse(software.Data);
        return document.RootElement.TryGetProperty("applications", out var apps) && apps.ValueKind == JsonValueKind.Array
            ? apps.EnumerateArray().Where(a => a.TryGetProperty("name", out var n) && n.GetString() is { } name && NameMatches(name, version.DetectionDisplayName))
                .Select(a => $"{a.GetProperty("name").GetString()} {(a.TryGetProperty("version", out var v) ? v.GetString() : "")}".Trim()).ToList()
            : [];
    }

    private static string DiskCheck(PackageVersion version, CatalogArtifact artifact, DeviceInventory? hardware, out string detail)
    {
        long? free = null;
        if (hardware is not null)
        {
            using var document = JsonDocument.Parse(hardware.Data);
            if (document.RootElement.TryGetProperty("storage", out var storage) && storage.TryGetProperty("volumes", out var volumes) && volumes.ValueKind == JsonValueKind.Array)
                foreach (var volume in volumes.EnumerateArray())
                    if (volume.TryGetProperty("name", out var name) && name.GetString()?.StartsWith("C:", StringComparison.OrdinalIgnoreCase) == true &&
                        volume.TryGetProperty("freeBytes", out var bytes) && bytes.TryGetInt64(out var value)) free = value;
        }
        var needed = version.MinFreeDiskMb * 1024L * 1024 + artifact.Size * 2;
        if (free is null) { detail = "Unknown; the computer checks before installing."; return ReadinessCheck.Warn; }
        detail = $"{free / (1024 * 1024)} MB free on C:, {needed / (1024 * 1024)} MB needed.";
        return free >= needed ? ReadinessCheck.Pass : ReadinessCheck.Warn;
    }

    private static string? Read(DeviceInventory? inventory, string section, string field)
    {
        if (inventory is null) return null;
        using var document = JsonDocument.Parse(inventory.Data);
        return document.RootElement.TryGetProperty(section, out var s) && s.ValueKind == JsonValueKind.Object && s.TryGetProperty(field, out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() : null;
    }

    internal static bool NameMatches(string name, string pattern) => pattern.EndsWith('*')
        ? name.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase)
        : string.Equals(name.Trim(), pattern, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Removal needs no installer file, so scan results do not apply; what matters is that the uninstall
    /// settings were part of an approval and have not changed since. A revoked version can still be removed.
    /// </summary>
    public static string? UninstallGate(PackageVersion version, CatalogArtifact artifact)
    {
        if (version.ApprovedAt is null || version.State is not (VersionStates.Approved or VersionStates.Revoked))
            return "Only an approved (or later revoked) version can be removed: its uninstall settings must have been reviewed.";
        if (version.UninstallArguments is null) return "The approved settings do not include a silent uninstall.";
        if (version.ApprovedExecutionHash is null || version.ApprovedExecutionHash != PackageLifecycle.ExecutionHash(version, artifact.Sha256))
            return "The settings no longer match the approval.";
        if (string.IsNullOrWhiteSpace(version.DetectionDisplayName) || string.IsNullOrWhiteSpace(version.DetectionVersion))
            return "The approved settings do not say how to find the installed application.";
        return null;
    }

    /// <summary>Exactly the agent's UninstallParameters schema.</summary>
    internal static string UninstallParameters(Guid deploymentId, PackageVersion version, CatalogArtifact artifact)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("DeploymentId", deploymentId);
            w.WriteString("Kind", artifact.ContainerType.StartsWith("Compound", StringComparison.Ordinal) ? "Msi" : "Exe");
            w.WriteStartArray("Arguments");
            foreach (var a in version.UninstallArguments ?? []) w.WriteStringValue(a);
            w.WriteEndArray();
            w.WriteStartArray("SuccessExitCodes");
            foreach (var c in version.SuccessExitCodes) w.WriteNumberValue(c);
            w.WriteEndArray();
            w.WriteStartArray("RebootExitCodes");
            foreach (var c in version.RebootExitCodes) w.WriteNumberValue(c);
            w.WriteEndArray();
            w.WriteNumber("TimeoutMinutes", version.TimeoutMinutes);
            w.WriteString("DetectionDisplayName", version.DetectionDisplayName);
            w.WriteString("DetectionVersion", version.DetectionVersion);
            w.WriteString("DetectionVersionMatch", version.DetectionVersionMatch);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>Exactly the agent's InstallParameters schema.</summary>
    internal static string Parameters(Guid deploymentId, PackageVersion version, CatalogArtifact artifact)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("DeploymentId", deploymentId);
            w.WriteString("Sha256", artifact.Sha256);
            w.WriteNumber("Size", artifact.Size);
            w.WriteString("Kind", artifact.ContainerType.StartsWith("Compound", StringComparison.Ordinal) ? "Msi" : "Exe");
            w.WriteStartArray("Arguments");
            foreach (var a in version.InstallArguments) w.WriteStringValue(a);
            w.WriteEndArray();
            w.WriteStartArray("SuccessExitCodes");
            foreach (var c in version.SuccessExitCodes) w.WriteNumberValue(c);
            w.WriteEndArray();
            w.WriteStartArray("RebootExitCodes");
            foreach (var c in version.RebootExitCodes) w.WriteNumberValue(c);
            w.WriteEndArray();
            w.WriteNumber("TimeoutMinutes", version.TimeoutMinutes);
            w.WriteNumber("MinFreeDiskMb", version.MinFreeDiskMb);
            w.WriteString("DetectionDisplayName", version.DetectionDisplayName);
            w.WriteString("DetectionVersion", version.DetectionVersion);
            w.WriteString("DetectionVersionMatch", version.DetectionVersionMatch);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}
