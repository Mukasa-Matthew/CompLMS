# LabMonitor Agent — Telemetry and API Payloads

All payloads are JSON (UTF-8, camelCase property names, enums as camelCase strings, explicit
`null` for unknown values, timestamps ISO 8601 UTC). Bodies of 1 KB or more are sent with
`Content-Encoding: gzip`. Every request carries `User-Agent: LabMonitorAgent/<version>` and
`X-LabMonitor-Agent-Version`; enrolled devices (future) also send `Authorization`.

| Endpoint (relative to `ServerUrl`) | Payload | Default interval | Queued when offline |
|------------------------------------|---------|------------------|---------------------|
| `POST api/v1/agents/heartbeat` | `HeartbeatRequest` | 60 s | No (next heartbeat replaces it) |
| `POST api/v1/agents/inventory` | `InventoryReport` (section `hardware` or `software`) | 6 h, only when changed or every 24 h | Yes (newest snapshot per section) |
| `POST api/v1/agents/telemetry` | `TelemetryReport` | 60 s | Yes (1 day retention, batched on recovery) |

**Unknown values are `null`, never guessed.** For example a disk whose health Windows does
not report has `"healthStatus": null`. Anything that could not be collected appears in the
report's `issues` list.

`schemaVersion` is `1`. It changes only for breaking changes; new optional fields may be
added at any time, so servers must ignore unknown properties.

## Expected server responses

| Response | Agent behavior |
|----------|----------------|
| `2xx` (optionally JSON `{"accepted":true,"serverTimeUtc":"…","message":"…"}`) | Delivered. Inventory baseline advances. |
| `409 Conflict` | Treated as delivered (the `reportId` was already stored). |
| `401` / `403` | Credential problem; data kept, retried with backoff, error logged once. |
| `408`, `425`, `429`, `5xx`, `404`, `405`, `3xx` | Transient; retried with backoff, `Retry-After` honored (max 10 min). |
| Other `4xx` | Rejected permanently; the item is discarded and an error logged. |

Inventory and telemetry `reportId`s make retries idempotent: the server should store each
`reportId` once.

The examples below are illustrative values for a typical lab PC, not captured output.

## Heartbeat

```json
{
  "schemaVersion": 1,
  "installationId": "6cbb5c94-01b3-4012-8d71-572c89ffa33f",
  "deviceId": null,
  "previousInstallationId": null,
  "hostname": "LAB1-PC-017",
  "agentVersion": "0.1.0",
  "timestampUtc": "2026-10-01T08:15:00.512+00:00",
  "uptimeSeconds": 10842,
  "status": "healthy",
  "statusReasons": [],
  "pendingQueueItems": 0,
  "oldestPendingItemUtc": null,
  "hardwareFingerprint": "sha256:17d4f86e04854cf4e0f9d086c9c1cd4c2cb9f54ba83fca408e21f3fed1b02e1c",
  "softwareFingerprint": "sha256:9b0c1f6e1f3a4d2c8e7b5a6d4c3b2a1908f7e6d5c4b3a29180f7e6d5c4b3a291"
}
```

| Field | Meaning |
|-------|---------|
| `installationId` | Locally generated, persistent agent installation ID |
| `deviceId` | Server-issued ID; `null` until enrollment exists |
| `previousInstallationId` | Set after the ID was regenerated (cloned image detected) |
| `status` | `healthy` or `degraded` |
| `statusReasons` | `collector-issues` (last inventory had issues), `low-disk-space` (a volume ≥ 95 % full), `queue-backlog` (> 100 queued items) |
| `pendingQueueItems`, `oldestPendingItemUtc` | Offline queue state |
| `hardwareFingerprint`, `softwareFingerprint` | Fingerprints of the latest collected inventory; if they differ from the server's last stored report, the server knows a report is pending |

## Inventory report

```json
{
  "schemaVersion": 1,
  "reportId": "0d8f3c1e-7a42-4f5e-9a51-3c2b1d0e9f87",
  "installationId": "6cbb5c94-01b3-4012-8d71-572c89ffa33f",
  "deviceId": null,
  "previousInstallationId": null,
  "hostname": "LAB1-PC-017",
  "agentVersion": "0.1.0",
  "collectedAtUtc": "2026-10-01T08:00:05.120+00:00",
  "section": "software",
  "fingerprint": "sha256:9b0c…a291",
  "baselineFingerprint": "sha256:51aa…77e0",
  "hardware": null,
  "software": { "applications": [ { "…": "see below" } ] },
  "changes": [
    {
      "category": "software",
      "changeType": "added",
      "subject": "Visual Studio Code",
      "previousValue": null,
      "currentValue": "1.94.0",
      "summary": "Visual Studio Code installed"
    },
    {
      "category": "software",
      "changeType": "removed",
      "subject": "Cisco Packet Tracer",
      "previousValue": "8.2.1",
      "currentValue": null,
      "summary": "Cisco Packet Tracer removed"
    }
  ],
  "issues": []
}
```

* `section` is `hardware` (then `hardware` is set) or `software` (then `software` is set).
  Every report is a **full snapshot** of its section plus the `changes` since
  `baselineFingerprint`, the last report the server acknowledged. `baselineFingerprint` is
  `null` for the first report, which then has no change entries.
* `changes[].category`: `computer`, `operatingSystem`, `processor`, `memory`, `storage`,
  `network`, `software`. `changeType`: `added`, `removed`, `changed`.
  Example summaries: `RAM changed from 16 GB to 8 GB`,
  `Google Chrome version changed from 128.0 to 129.0.6668.90`,
  `Disk added: WDC WD10EZEX-08WN4A0 931.5 GB (HDD)`,
  `Disk Samsung SSD 870 EVO 500GB health changed from Healthy to Warning`,
  `Windows version changed from 23H2 (build 22631.4317) to 23H2 (build 22631.4391)`,
  `Hostname changed from LAB1-PC-017 to LAB1-PC-018`,
  `Network adapter added: Intel(R) Wi-Fi 6 AX201 (DE:AD:BE:EF:00:01)`.
  Sizes use binary units (1 GB = 1024³ bytes) like Windows Explorer. At most 1000 changes
  per report.
* `issues[]`: `{ "component": "storage", "message": "MSFT_PhysicalDisk unavailable, using Win32_DiskDrive: …" }`.

### What counts as a change

Fingerprints and changes ignore values that change on their own: free space, memory in
use, IP addresses, link status/speed, uptime, CPU utilization, virtual adapters, and
per-user software. Values that become unavailable (e.g. BIOS version could not be read)
are not reported as changes.

## Hardware section

### `computer`

| Field | Source | Notes |
|-------|--------|-------|
| `hostname` | `Environment.MachineName` | |
| `domainOrWorkgroup`, `partOfDomain` | `Win32_ComputerSystem` | |
| `manufacturer`, `model`, `systemFamily`, `systemType` | `Win32_ComputerSystem` | |
| `serialNumber` | `Win32_BIOS.SerialNumber` (fallback `Win32_ComputerSystemProduct.IdentifyingNumber`) | Inventory only, not identity. OEM placeholders → `null` |
| `systemUuid` | `Win32_ComputerSystemProduct.UUID` | All-zero/all-F → `null` |
| `biosManufacturer`, `biosVersion`, `biosReleaseDate` | `Win32_BIOS` | |
| `architecture` | `RuntimeInformation.OSArchitecture` | `x64`, `arm64`, `x86` |

### `operatingSystem`

| Field | Source |
|-------|--------|
| `name` | `Win32_OperatingSystem.Caption` (e.g. "Microsoft Windows 11 Education") |
| `edition` | Registry `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\EditionID` |
| `version`, `buildNumber` | `Win32_OperatingSystem` |
| `displayVersion` | Registry `DisplayVersion` (fallback `ReleaseId`), e.g. `23H2` |
| `updateBuildRevision` | Registry `UBR` (monthly patch level) |
| `architecture` | `RuntimeInformation.OSArchitecture` |
| `installDateUtc` | `Win32_OperatingSystem.InstallDate` (reset by feature upgrades) |
| `lastBootUtc`, `uptimeSeconds` | `LastBootUpTime`, `Environment.TickCount64` |

### `processor`

`name`, `manufacturer`, `socketCount`, `physicalCores`, `logicalProcessors`,
`maxClockSpeedMhz` from `Win32_Processor` (summed across sockets);
`utilizationPercent` measured over 1 s with `GetSystemTimes`.

### `memory`

`totalBytes`, `availableBytes`, `usedBytes`, `usagePercent` from `GlobalMemoryStatusEx`;
`installedBytes` = sum of modules; `modules[]` from `Win32_PhysicalMemory`: `slot`,
`bankLabel`, `capacityBytes`, `manufacturer` (JEDEC IDs mapped to names), `partNumber`,
`serialNumber`, `speedMhz`, `configuredSpeedMhz`, `memoryType` (DDR3/DDR4/DDR5/LPDDR…).

### `storage`

* `volumes[]` — fixed, ready drives from `DriveInfo`: `name` (`C:\`), `label`, `fileSystem`,
  `totalBytes`, `freeBytes`, `usedBytes`, `usagePercent`. Removable/USB drives are excluded.
* `physicalDisks[]` — `MSFT_PhysicalDisk` (`root\Microsoft\Windows\Storage`), falling back to
  `Win32_DiskDrive`: `model`, `serialNumber`, `sizeBytes`, `mediaType` (`HDD`, `SSD`, `SCM`
  or `null`), `busType` (`SATA`, `NVMe`, `SAS`, …), `healthStatus` (`Healthy`, `Warning`,
  `Unhealthy` or `null`), `operationalStatus`, `source`. USB, SD/MMC and file-backed virtual
  disks are excluded. Health is never inferred: when Windows does not report it, it is `null`.

### `network`

`adapters[]` from `System.Net.NetworkInformation` (loopback, tunnel, not-present interfaces,
WAN Miniports, the kernel debugger adapter and NDIS filter bindings such as
"…-QoS Packet Scheduler-0000" skipped):
`name`, `description`, `interfaceType`, `status`, `macAddress` (`AA:BB:CC:DD:EE:FF`),
`speedMbps` (`null` when unknown), `isVirtual` (Hyper-V, VMware, VirtualBox, VPN clients,
WSL, Docker, Bluetooth PAN, …), `isPrimary` (at most one: up, physical, IPv4 gateway,
wired preferred), `dhcpEnabled`, `ipv4Addresses[]`/`ipv6Addresses[]` (`{address,
prefixLength}`, IPv6 link-local excluded), `gateways`, `dnsServers`.

## Software section

```json
{
  "applications": [
    {
      "name": "Visual Studio Code",
      "version": "1.94.0",
      "publisher": "Microsoft Corporation",
      "installDate": "2026-09-30",
      "installLocation": "C:\\Program Files\\Microsoft VS Code\\",
      "uninstallKey": "{EA457B21-F73E-494C-ACAB-524FDE069978}_is1",
      "scope": "machine",
      "architecture": "x64",
      "estimatedSizeBytes": 391168000
    }
  ]
}
```

Sources: `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall` in the 64-bit and
32-bit registry views, plus the same key in loaded user hives under `HKEY_USERS\S-1-5-21-…`
(scope `user`, no user identity recorded). `Win32_Product` is never used.

Filtering and normalization: entries without `DisplayName`, system components, updates
with a `ParentKeyName`, hidden release types and KB hotfixes are skipped; control characters
are removed and whitespace collapsed; install dates are parsed from `yyyyMMdd` and common
formats; duplicates (same name, version and publisher) are merged, preferring machine over
user and 64-bit over 32-bit entries. At most 5000 applications are reported. Malformed
entries are skipped individually.

## Telemetry report

```json
{
  "schemaVersion": 1,
  "reportId": "2f6c0b4a-9e1d-4c7b-8a3f-5d2e1c0b9a87",
  "installationId": "6cbb5c94-01b3-4012-8d71-572c89ffa33f",
  "deviceId": null,
  "hostname": "LAB1-PC-017",
  "agentVersion": "0.1.0",
  "samples": [
    {
      "timestampUtc": "2026-10-01T08:15:00.004+00:00",
      "cpuPercent": 7.4,
      "memoryTotalBytes": 17179869184,
      "memoryAvailableBytes": 9663676416,
      "memoryUsagePercent": 43.8,
      "uptimeSeconds": 10842,
      "disks": [
        { "name": "C:\\", "totalBytes": 510770802688, "freeBytes": 214748364800, "usagePercent": 58 }
      ]
    }
  ]
}
```

`cpuPercent` is the average since the previous sample (from `GetSystemTimes` deltas), not
an instantaneous spike. Normally `samples` has one entry; after an outage queued samples
are merged into batches of up to 120, ordered by time. Samples older than 1 day are
dropped from the queue.

## Local-only data

Never sent to the server: logs, `state\agent-status.json`, inventory baselines, the
identity file's `hardwareBinding` hash, and the device credential.
