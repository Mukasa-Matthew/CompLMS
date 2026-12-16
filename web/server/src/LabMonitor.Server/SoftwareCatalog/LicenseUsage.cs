using System.Text.Json;
using LabMonitor.Server.Data;
using LabMonitor.Server.Management;
using Microsoft.EntityFrameworkCore;

namespace LabMonitor.Server.SoftwareCatalog;

/// <summary>
/// Licences in use for one package: computers whose latest software inventory lists the application
/// (any version, by the versions' "application name to verify"), plus installations already sent but not
/// finished. Counting errs on the side of "in use": a removed application frees its licence once the
/// computer's next inventory no longer lists it.
/// </summary>
public sealed record LicenseUse(int? Seats, IReadOnlyDictionary<Guid, string?> Installed, IReadOnlySet<Guid> Pending)
{
    public bool Counted => Seats is not null;
    public int Used => Installed.Keys.Union(Pending).Count();
    public bool Uses(Guid deviceId) => Installed.ContainsKey(deviceId) || Pending.Contains(deviceId);

    /// <summary>Null when the computer may take a licence; otherwise why not.</summary>
    public string? RefusalFor(Guid deviceId) =>
        Seats is { } seats && !Uses(deviceId) && Used + 1 > seats
            ? $"All licences are in use ({Used} of {seats}). Remove the application from a computer, or record more licences."
            : null;
}

public static class LicenseUsage
{
    public const int MaxSeats = 100_000;
    private static readonly string[] OpenTaskStates = [TaskStates.Queued, TaskStates.Leased, TaskStates.Running, TaskStates.NeedsReview];

    public static async Task<LicenseUse> ForPackageAsync(ServerDbContext db, Guid packageId, CancellationToken ct)
    {
        var seats = await db.SoftwarePackages.AsNoTracking().Where(p => p.Id == packageId).Select(p => p.LicenseSeats).SingleOrDefaultAsync(ct);
        if (seats is null) return new LicenseUse(null, new Dictionary<Guid, string?>(), new HashSet<Guid>());

        var patterns = await db.PackageVersions.AsNoTracking().Where(v => v.PackageId == packageId && v.DetectionDisplayName != null)
            .Select(v => v.DetectionDisplayName!).Distinct().ToListAsync(ct);
        var installed = new Dictionary<Guid, string?>();
        if (patterns.Count > 0)
        {
            var inventories = await db.Inventories.AsNoTracking().Where(i => i.Section == "software").Select(i => new { i.DeviceId, i.Data }).ToListAsync(ct);
            foreach (var inventory in inventories)
                if (Find(inventory.Data, patterns) is { } match) installed[inventory.DeviceId] = match;
        }
        var versionIds = db.PackageVersions.Where(v => v.PackageId == packageId).Select(v => v.Id);
        var pending = await db.SoftwareDeployments.AsNoTracking()
            .Where(d => d.Action == DeploymentActions.Install && d.CompletedAt == null && versionIds.Contains(d.PackageVersionId) &&
                db.DeviceTasks.Any(t => t.Id == d.TaskId && OpenTaskStates.Contains(t.State)))
            .Select(d => d.DeviceId).Distinct().ToListAsync(ct);
        return new LicenseUse(seats, installed, pending.ToHashSet());
    }

    /// <summary>"Name version" of the first matching application, or null.</summary>
    private static string? Find(string data, IReadOnlyList<string> patterns)
    {
        using var document = JsonDocument.Parse(data);
        if (!document.RootElement.TryGetProperty("applications", out var apps) || apps.ValueKind != JsonValueKind.Array) return null;
        foreach (var app in apps.EnumerateArray())
            if (app.TryGetProperty("name", out var n) && n.GetString() is { } name && patterns.Any(p => Deployments.NameMatches(name, p)))
                return $"{name} {(app.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "")}".Trim();
        return null;
    }
}
