using System.Net;
using System.Text;
using System.Text.Json;
using LabMonitor.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LabMonitor.Server.Management;

/// <summary>A group of tasks created together for several computers or a lab.</summary>
public sealed class ManagementBatch
{
    public Guid Id { get; set; }
    public required string Operation { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public required string CreatedBy { get; set; }
    public DateTimeOffset? NotBefore { get; set; }
    public string Parameters { get; set; } = "{}";
    public string? Lab { get; set; }
    public int TargetCount { get; set; }
    public int QueuedCount { get; set; }
}

public sealed record OperationRequest(
    string? Operation, List<Guid>? DeviceIds, string? Lab, int? DelaySeconds, string? Message, string? WhenUserActive, DateTimeOffset? NotBefore, int ConfirmCount);

public sealed record OperationTarget(Guid DeviceId, string Hostname, string Status, Guid? TaskId, string? Reason);

public sealed record OperationResult(Guid BatchId, string Operation, IReadOnlyList<OperationTarget> Targets);

/// <summary>
/// Typed power and session operations for one computer, several computers or a lab. There is no
/// command text: each operation maps to one allowlisted task type with server-built parameters,
/// signed into the task envelope. A type is only available once it has passed Windows verification
/// (<see cref="ServerOptions.WindowsVerifiedTaskTypes"/>), and each agent must also allow it locally.
/// </summary>
public sealed class RemoteOperations(ServerDbContext db, TimeProvider time, IOptions<ServerOptions> options, ManagementKeyStore keys)
{
    public const int MaxTargets = 500;
    public static readonly TimeSpan RelayFreshness = TimeSpan.FromMinutes(3);

    public static readonly IReadOnlyDictionary<string, string> Operations = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["RestartDevice"] = "RestartDevice",
        ["ShutdownDevice"] = "ShutdownDevice",
        ["SleepDevice"] = "SleepDevice",
        ["LockWorkstation"] = "LockWorkstation",
        ["WakeOnLan"] = "WakeOnLanRelay",
    };

    /// <summary>Task types that are allowed once verified on Windows. Nothing else can be enabled by configuration.
    /// InstallSoftware and UninstallSoftware are created by <see cref="SoftwareCatalog.Deployments"/>, never by an operation request.</summary>
    public static readonly IReadOnlySet<string> PrivilegedTaskTypes = new HashSet<string>(StringComparer.Ordinal)
        { "RestartDevice", "ShutdownDevice", "SleepDevice", "LockWorkstation", "WakeOnLanRelay", "InstallSoftware", "UninstallSoftware" };

    public static IReadOnlySet<string> EnabledTaskTypes(ServerOptions settings) =>
        ManagementRecovery.EnabledTaskTypes.Concat(settings.WindowsVerifiedTaskTypes.Where(PrivilegedTaskTypes.Contains)).ToHashSet(StringComparer.Ordinal);

    public async Task<DispatchResult<OperationResult>> CreateAsync(OperationRequest request, string actor, CancellationToken ct)
    {
        if (request.Operation is null || !Operations.TryGetValue(request.Operation, out var taskType))
            return DispatchResult<OperationResult>.Fail(400, "Unknown operation.");
        if (!EnabledTaskTypes(options.Value).Contains(taskType))
            return DispatchResult<OperationResult>.Fail(409, "This operation is awaiting Windows verification and is not enabled on this server.");
        if (BuildParameters(request, out var parameters) is { } invalid) return DispatchResult<OperationResult>.Fail(400, invalid);
        var now = time.GetUtcNow();
        if (request.NotBefore is { } notBefore && (notBefore < now.AddMinutes(-1) || notBefore > now.AddDays(7)))
            return DispatchResult<OperationResult>.Fail(400, "A scheduled time must be within the next 7 days.");
        if ((request.DeviceIds is { Count: > 0 }) == !string.IsNullOrWhiteSpace(request.Lab))
            return DispatchResult<OperationResult>.Fail(400, "Choose either computers or a lab.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock_shared(58219241530871631)", ct);
        var status = await new ManagementRecovery(db, time, options, keys).GetStatusAsync(ct);
        if (!status.ExecutionEnabled) return DispatchResult<OperationResult>.Fail(409, "Management is not active. " + string.Join(" ", status.Blockers));

        var lab = request.Lab?.Trim();
        var ids = request.DeviceIds?.Distinct().ToList() ?? [];
        if (ids.Count > MaxTargets) return DispatchResult<OperationResult>.Fail(400, $"At most {MaxTargets} computers per operation.");
        var targets = lab is null
            ? await db.Devices.AsNoTracking().Where(d => ids.Contains(d.Id)).ToListAsync(ct)
            : await db.Devices.AsNoTracking().Where(d => d.Location == lab).OrderBy(d => d.Hostname).Take(MaxTargets + 1).ToListAsync(ct);
        if (lab is null && targets.Count != ids.Count) return DispatchResult<OperationResult>.Fail(404, "One or more computers were not found.");
        if (targets.Count == 0) return DispatchResult<OperationResult>.Fail(404, "No computers in this lab.");
        if (targets.Count > MaxTargets) return DispatchResult<OperationResult>.Fail(400, $"At most {MaxTargets} computers per operation.");
        // The operator confirms how many computers are affected; a stale or mistaken selection is refused.
        if (request.ConfirmCount != targets.Count)
            return DispatchResult<OperationResult>.Fail(400, $"Confirmation does not match: this operation affects {targets.Count} computer(s).");

        var batch = new ManagementBatch
        {
            Id = Guid.NewGuid(), Operation = request.Operation, CreatedAt = now, CreatedBy = actor, NotBefore = request.NotBefore,
            Parameters = request.Operation == "WakeOnLan" ? "{}" : parameters, Lab = lab, TargetCount = targets.Count,
        };
        var pending = await db.DeviceTasks.AsNoTracking()
            .Where(t => t.Type == taskType && (t.State == TaskStates.Queued || t.State == TaskStates.Leased || t.State == TaskStates.Running))
            .Select(t => t.TargetDeviceId ?? t.DeviceId).ToListAsync(ct);
        var relays = taskType == "WakeOnLanRelay"
            ? await db.Devices.AsNoTracking().Where(d => !d.IsBlocked && d.ManagementPolledAt >= now - RelayFreshness && d.ManagementCapabilities != null && d.PrimaryIpAddress != null).ToListAsync(ct)
            : [];
        var expires = (request.NotBefore ?? now) + ManagementDispatch.TaskLifetime;
        var results = new List<OperationTarget>();
        foreach (var device in targets)
        {
            string? skip = device.IsBlocked ? "The computer is blocked."
                : pending.Contains(device.Id) ? "The same operation is already pending for this computer."
                : null;
            var runOn = device;
            var taskParameters = parameters;
            if (skip is null && taskType == "WakeOnLanRelay")
                (runOn, taskParameters, skip) = WakeTarget(device, relays);
            else if (skip is null && (device.ManagementPolledAt is null || !Capabilities(device).Contains(taskType)))
                skip = "The computer's agent does not allow this operation.";
            if (skip is not null || runOn is null)
            {
                results.Add(new(device.Id, device.Hostname, "Skipped", null, skip));
                continue;
            }

            var task = new DeviceTask
            {
                Id = Guid.NewGuid(), DeviceId = runOn.Id, TargetDeviceId = runOn.Id == device.Id ? null : device.Id, Type = taskType, State = TaskStates.Queued,
                CreatedAt = now, UpdatedAt = now, ExpiresAt = expires, NotBefore = request.NotBefore, Generation = status.Generation!.Value,
                CreatedBy = actor, Parameters = taskParameters, BatchId = batch.Id,
            };
            db.DeviceTasks.Add(task);
            db.Audit(now, actor, "management.task.created", device.Hostname, $"{taskType} {task.Id}" + (runOn.Id != device.Id ? $" via {runOn.Hostname}" : ""));
            results.Add(new(device.Id, device.Hostname, "Queued", task.Id, runOn.Id != device.Id ? $"Sent through {runOn.Hostname}." : null));
        }

        batch.QueuedCount = results.Count(r => r.Status == "Queued");
        db.ManagementBatches.Add(batch);
        db.Audit(now, actor, "management.operation.created", lab ?? $"{targets.Count} computer(s)",
            $"{request.Operation} {batch.Id}: {batch.QueuedCount} queued, {targets.Count - batch.QueuedCount} skipped" + (request.NotBefore is { } at ? $"; scheduled {at:u}" : ""));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return DispatchResult<OperationResult>.Ok(new OperationResult(batch.Id, request.Operation, results));
    }

    /// <summary>Strictly typed parameters, matching the agent handlers' schemas.</summary>
    public static string? BuildParameters(OperationRequest request, out string json)
    {
        json = "{}";
        var delay = request.DelaySeconds ?? 300;
        var whenActive = request.WhenUserActive ?? "Skip";
        var message = string.IsNullOrWhiteSpace(request.Message) ? null : request.Message.Trim();
        if (request.Operation is "RestartDevice" or "ShutdownDevice")
        {
            if (delay is < 30 or > 3600) return "The warning delay must be between 30 seconds and 1 hour.";
            if (message is { Length: > 200 } || message?.Any(char.IsControl) == true) return "The message must be one line of up to 200 characters.";
        }
        if (request.Operation is "RestartDevice" or "ShutdownDevice" or "SleepDevice" && whenActive is not ("Skip" or "Proceed"))
            return "Choose what happens when someone is signed in: Skip or Proceed.";

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            if (request.Operation is "RestartDevice" or "ShutdownDevice")
            {
                writer.WriteNumber("DelaySeconds", delay);
                if (message is not null) writer.WriteString("Message", message);
            }
            if (request.Operation is "RestartDevice" or "ShutdownDevice" or "SleepDevice") writer.WriteString("WhenUserActive", whenActive);
            writer.WriteEndObject();
        }
        json = Encoding.UTF8.GetString(buffer.ToArray());
        return null;
    }

    /// <summary>
    /// Picks an online computer on the same /24 network that allows relaying, and builds the packet
    /// parameters. The relay only ever sends to the subnet broadcast address.
    /// </summary>
    private static (Device? Relay, string Parameters, string? Skip) WakeTarget(Device target, List<Device> relays)
    {
        var mac = target.PrimaryMacAddress?.Replace(":", "-").ToUpperInvariant();
        if (mac is null || !System.Text.RegularExpressions.Regex.IsMatch(mac, "^[0-9A-F]{2}(-[0-9A-F]{2}){5}$"))
            return (null, "{}", "The computer's network adapter address is not known.");
        if (!IPAddress.TryParse(target.PrimaryIpAddress, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            return (null, "{}", "The computer's IPv4 address is not known.");
        var prefix = ip.GetAddressBytes()[..3];
        var relay = relays.Where(r => r.Id != target.Id && Capabilities(r).Contains("WakeOnLanRelay") &&
                IPAddress.TryParse(r.PrimaryIpAddress, out var rip) && rip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && rip.GetAddressBytes()[..3].SequenceEqual(prefix))
            .OrderByDescending(r => r.ManagementPolledAt).FirstOrDefault();
        if (relay is null) return (null, "{}", "No online computer on the same network can relay the wake-up signal.");
        var broadcast = $"{prefix[0]}.{prefix[1]}.{prefix[2]}.255";
        return (relay, JsonSerializer.Serialize(new { MacAddress = mac, BroadcastAddress = broadcast }), null);
    }

    private static string[] Capabilities(Device device) => (device.ManagementCapabilities ?? "").Split(',');
}
