# LabMonitor Agent — Architecture

## Goals

* Run unattended on many lab PCs for years with minimal CPU, memory, disk and network use.
* Never lose inventory changes because of an outage; never let an outage turn into a request storm.
* Keep machine-management data separate from anything that could be user surveillance.
* Keep business logic platform-neutral and testable; isolate Windows APIs.
* Be ready for server-issued device credentials and a separate updater service.

## Projects and dependencies

```
LabMonitor.Agent  ──►  LabMonitor.Infrastructure  ──►  LabMonitor.Core
        └────────────────────────────────────────────►  LabMonitor.Core
LabMonitor.DevReceiver (tools) ──► LabMonitor.Core (contracts only)
LabMonitor.Tests ──► all three
```

| Project | Responsibility | Must not |
|---------|----------------|----------|
| **Core** | Options + validation, models, API contracts, identity logic, normalization, software dedup, inventory profiles/fingerprints/diffs, backoff, connection health, outbox policy, dispatcher, coordinators, status tracking | Reference Windows APIs, files, HTTP |
| **Infrastructure** | WMI client, registry reader, kernel32 P/Invoke, collectors, HTTPS API client, file outbox, identity/baseline/status files, DPAPI credential store, ACL hardening | Contain scheduling or business decisions |
| **Agent** | Entry point, CLI, generic host, Windows Service integration, logging setup, background workers, `--collect` | Contain collection or protocol logic |

Windows-only types carry `[SupportedOSPlatform("windows")]`; the CA1416 analyzer runs with
warnings as errors so no Windows API can be called without an `OperatingSystem.IsWindows()`
guard. On other OSes, `Unsupported*` implementations report issues instead of data, which
keeps development and CI possible on Linux.

## Runtime composition

```
Generic Host (DisableDefaults, ContentRoot = exe folder, Serilog, Windows Service lifetime)
│
├─ AgentLifecycleService   start/stop logging, process priority, config-file ACL audit
├─ IdentityInitializer     loads or creates the Installation ID before any worker runs
├─ StatusFileWorker        state/agent-status.json (running → stopped, last contact)
├─ HeartbeatWorker         every HeartbeatInterval  → HeartbeatService → IAgentApiClient
├─ TelemetryWorker         every TelemetryInterval  → PerformanceSampler → OutboundDispatcher
├─ HardwareInventoryWorker every 6 h (+5 s + jitter) → InventoryCoordinator.RunHardware
├─ SoftwareInventoryWorker every 6 h (+20 s + jitter) → InventoryCoordinator.RunSoftware
└─ DeliveryWorker          sleeps until signalled / backoff ends → OutboundDispatcher.Flush
```

`PeriodicWorker` (base class for the scheduled workers) uses `PeriodicTimer` with
`TimeProvider`, applies an initial delay with jitter so a whole lab booting at once does not
hit the server simultaneously, logs and survives failures of individual iterations, and
stops the host with exit code 1 only on unexpected fatal errors so SCM recovery restarts
the service. `BackgroundServiceExceptionBehavior.StopHost` and a 15 s shutdown timeout
(below the SCM's default 20 s) complete the picture.

The process runs at BelowNormal priority with workstation, non-concurrent GC. Collectors
run sequentially to keep peak load low on old lab hardware.

## Data flow

```
Collectors (WMI, registry, kernel32, .NET APIs)
    │ ICollector<T>  (issues reported via CollectionContext, never thrown to the caller)
    ▼
HardwareInventoryService / SoftwareInventoryService / PerformanceSampler
    ▼
InventoryCoordinator ── profile ─► fingerprint ─► diff vs. delivered baseline
    │                                              ▲
    │ InventoryReport                              │ advanced on acknowledgement
    ▼                                              │
OutboundDispatcher ──(online, queue empty)──► IAgentApiClient (HTTPS) ──► Server
    │  (offline / backlog)                         │
    ▼                                              │
IOutbox (file queue) ◄── DeliveryWorker ──flush────┘
```

Heartbeats bypass the queue: a stale heartbeat has no value, the next one replaces it.

## Identity

| Value | Origin | Purpose |
|-------|--------|---------|
| `installationId` | `Guid.NewGuid()` on first start, persisted (atomic write + backup) | Stable logical identity of this agent installation |
| `deviceId` | Reserved for server enrollment (null in V0.1) | Server-managed identity, will be paired with a per-device credential |
| `hardwareBinding` | SHA-256 of normalized SMBIOS UUID + BIOS serial | Clone detection only |
| `previousInstallationId` | Set when the ID was regenerated | Lets the server merge history |

If the stored binding does not match the current hardware (a cloned disk image booted on a
different PC) a new Installation ID is generated, the old one is kept as
`previousInstallationId` and any Device ID is dropped. Placeholder values ("To be filled by
O.E.M.", all-zero UUIDs) and transient read failures never trigger regeneration. A corrupt
identity file is restored from the backup; if both are corrupt they are quarantined and a
new identity is created (logged as a warning).

## Communication

* One named `HttpClient` on `SocketsHttpHandler`: TLS validation is never overridden, no
  redirects, no cookies, 15 s connect timeout, `RequestTimeout` overall, 5 min pooled
  connection lifetime (DNS changes are picked up), at most 2 connections.
* Requests are JSON (camelCase, string enums), gzip-compressed above 1 KB, refused locally
  above `MaxRequestBodyBytes`. `X-LabMonitor-Agent-Version` and (when enrolled)
  `Authorization` headers are added.
* Responses: at most 64 KB are read; only JSON acknowledgements are parsed and every field
  is validated and sanitized. Server clock skew over 5 minutes is logged.
* Status classification: 2xx and 409 (duplicate report) = delivered; 401/403 = credential
  problem (retry with backoff, data kept); 408/425/429/5xx, 404/405 (server not deployed
  yet) and 3xx = transient; other 4xx = rejected permanently (item dropped, error logged).

### Backoff and connection health

`ConnectionHealth` is shared by all senders. After a failure no sender contacts the server
until the backoff window ends:

```
ceiling(n) = min(MaxDelay, BaseDelay · 2^(n-1))      delay = uniform[ceiling/2, ceiling)
```

`Retry-After` extends the delay (capped at `MaxDelay`). Logging is outage-oriented: one
warning when the outage starts, a reminder every 20 failures, one information entry with
the outage duration when it ends. Restoration signals the delivery worker immediately.

## Offline queue (outbox)

* One JSON file per item in `queue\`, named `{createdTicks}-{kind}-{id}.json`, written
  atomically (temp file + flush + rename). The index is rebuilt from file names at startup;
  leftover temp files and unknown files are deleted.
* Kinds: `hardwareInventory`, `softwareInventory`, `telemetry`.
* **Coalescing**: a newer inventory snapshot replaces an older queued one of the same kind.
  This is safe because changes are always computed against the last *delivered* baseline,
  so the newest report contains all changes since then.
* **Limits** (enforced on every enqueue and peek): per-kind retention (telemetry 1 day,
  inventory 14 days), then `MaxItems` and `MaxTotalBytes`, evicting telemetry before
  inventory and oldest first.
* **Delivery order**: inventory first, then telemetry oldest first; queued telemetry is
  merged into batches of up to 120 samples.

## Inventory change detection

1. The collected inventory is projected to a stable **profile**: volatile values (free
   space, IPs, link state, uptime, utilization) and virtual adapters are excluded; for
   software only machine-wide installs count.
2. A section that failed to collect falls back to the baseline's section, so a transient
   WMI failure never reads as "all disks removed".
3. `fingerprint = "sha256:" + hex(SHA-256(canonical JSON of the profile))`.
4. The profile is diffed against the baseline into plain-language `InventoryChange`s
   (capped at 1000 per report).
5. A report is sent if there is no baseline, the fingerprint changed, or
   `InventoryResendInterval` elapsed. When the server acknowledges it, the baseline in
   `state\{hardware|software}-baseline.json` is advanced. A baseline belonging to an older
   Installation ID is ignored.

Heartbeats carry the current fingerprints so the server can detect if its copy is stale.

## Local files

| Path (under `C:\ProgramData\LabMonitor`) | Content |
|------------------------------------------|---------|
| `config\agent.json` | Machine configuration (server URL, overrides). No secrets |
| `identity\installation.json` (+ `.bak`) | Installation identity |
| `queue\*.json` | Undelivered inventory/telemetry |
| `state\hardware-baseline.json`, `software-baseline.json` | Last delivered inventory profiles |
| `state\agent-status.json` | Local health record for administrators and the future updater |
| `secrets\device-credential.bin` | Future per-device credential, DPAPI-encrypted |
| `logs\agent-YYYYMMDD.log` | Rolling logs |
| `diagnostics\nosend-*.json` | Payloads written by `--no-send` runs |

The whole tree is owned by Administrators and accessible only to SYSTEM and Administrators
(plus the service SID with `-Account VirtualAccount`).

## Extending

* **New collector**: implement `ICollector<T>` in Infrastructure, add the section to the
  model and (if stable) to `HardwareProfile` and `InventoryDiffer`, register it in
  `InfrastructureServiceCollectionExtensions`, and add tests with `FakeWmiClient` /
  `FakeRegistryReader`.
* **New payload field**: add it to the Core model/contract as nullable; increment
  `ContractVersion.Current` only for breaking changes.
* **Enrollment**: implement the enrollment exchange, store the credential through
  `IDeviceCredentialStore`, and set `deviceId` in the identity; the HTTP client already sends
  the credential when present.
