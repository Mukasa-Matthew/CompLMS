# LabMonitor Agent (V0.1)

LabMonitor Agent is a lightweight Windows 10/11 endpoint agent for school and university
computer labs. It runs as the Windows Service **LabMonitorAgent** ("Lab Monitor Agent"),
starts automatically, works with no user signed in, and reports authorized machine
inventory and health to a central LabMonitor server:

* a **heartbeat** every minute (is the PC on, is the agent healthy, is data waiting),
* **hardware/OS inventory** and **installed software** every 6 hours, with change detection
  ("Visual Studio Code installed", "RAM changed from 16 GB to 8 GB"),
* **performance telemetry** (CPU, memory, disk usage, uptime) every minute.

When the server is unreachable the agent keeps working: data is spooled to a bounded local
queue and delivered with exponential backoff and jitter once the server is back.

> **Machine management, not surveillance.** The agent does not collect documents, browser
> history, passwords, keystrokes, screenshots, clipboard contents or personal files, and has
> no remote shell, remote desktop or command execution. See [Privacy boundaries](#privacy-boundaries).

The central server, dashboard and production updater are **not** part of this repository
yet. A small [development receiver](#development-receiver) is included for testing.

---

## Contents

1. [Architecture](#architecture)
2. [Prerequisites](#prerequisites)
3. [Repository structure](#repository-structure)
4. [Development setup](#development-setup)
5. [Configuration](#configuration)
6. [Running interactively](#running-interactively)
7. [Development receiver](#development-receiver)
8. [Publishing the Windows executable](#publishing-the-windows-executable)
9. [Service installation and management](#service-installation-and-management)
10. [Telemetry collected](#telemetry-collected)
11. [Privacy boundaries](#privacy-boundaries)
12. [Troubleshooting](#troubleshooting)
13. [Testing](#testing)
14. [Future updater](#future-updater)

---

## Architecture

```
            ┌──────────────────────── LabMonitor.Agent (exe) ─────────────────────────┐
            │ Program / CLI · Generic Host · Windows Service integration · Serilog    │
            │ Workers: Heartbeat · Telemetry · Hardware inv. · Software inv. ·        │
            │          Delivery (queue drain) · Status file · Identity init           │
            └───────────────┬─────────────────────────────────────────┬───────────────┘
                            │ uses                                    │ uses
┌───────────────────────────▼───────────────┐   ┌─────────────────────▼──────────────────────┐
│ LabMonitor.Core (platform-neutral)        │   │ LabMonitor.Infrastructure (Windows + I/O)  │
│ options/validation · models · contracts   │◄──│ WMI · registry · kernel32 P/Invoke         │
│ identity logic · normalization · diffing  │   │ collectors · HTTPS client · file queue     │
│ backoff · connection health · dispatcher  │   │ identity/baseline/status files · DPAPI     │
│ interfaces (ICollector, IOutbox, ...)     │   │ ACL hardening                              │
└───────────────────────────────────────────┘   └────────────────────────────────────────────┘
```

The rule the code follows: **collectors collect, application services coordinate,
communication sends, persistence stores local state, Core stays platform-neutral.** All
business logic is in Core and is unit-tested on any OS; Windows APIs live only in
Infrastructure behind interfaces.

Details: [docs/architecture.md](docs/architecture.md).

### Identity

Each installation generates a random **Installation ID** (GUID) on first start and keeps it
in `C:\ProgramData\LabMonitor\identity\installation.json`. Hardware values (serial number,
SMBIOS UUID, MAC, hostname, IP) are inventory data, **never** the identity. A hash of the
SMBIOS UUID and BIOS serial is stored next to the ID only to detect a **cloned disk image**:
if the hardware no longer matches, a new Installation ID is generated and the old one is
reported as `previousInstallationId`. A separate, **server-issued Device ID** is reserved
for future enrollment and is `null` until then.

---

## Prerequisites

| Purpose | Requirement |
|---------|-------------|
| Build & test | .NET 10 SDK (10.0.401 or later 10.0.x feature band), Windows, Linux or macOS |
| Run on lab PCs | Windows 10 (1809+) or Windows 11, x64 (arm64 publish also possible). No .NET runtime needed with the self-contained publish. |
| Install service | Local Administrator (elevated PowerShell 5.1 or 7) |
| Server | HTTPS endpoint with a certificate trusted by Windows (or the dev receiver) |

---

## Repository structure

```
Agent Monitor/
├── LabMonitor.slnx                 solution
├── global.json                     SDK pin; Microsoft.Testing.Platform test runner
├── Directory.Build.props           shared compiler settings, warnings as errors, version
├── Directory.Packages.props        central package versions
├── src/
│   ├── LabMonitor.Core/            platform-neutral logic (no Windows APIs)
│   ├── LabMonitor.Infrastructure/  Windows collectors, HTTPS client, file storage, security
│   └── LabMonitor.Agent/           executable: host, CLI, workers, --collect diagnostics
├── tests/LabMonitor.Tests/         xUnit v3 tests (fakes for WMI, registry, HTTP, time)
├── tools/LabMonitor.DevReceiver/   local development receiver (not the production server)
├── deploy/                         install-service.ps1, uninstall-service.ps1, agent.json.example
└── docs/                           architecture, telemetry, security, updater design, plan
```

---

## Development setup

```bash
git clone <repo> && cd "Agent Monitor"
dotnet --version            # 10.0.4xx
dotnet build                # warnings are errors; expect 0 warnings
dotnet test                 # all tests; DPAPI tests are skipped on non-Windows
```

On Linux/macOS the agent builds, tests and runs, but Windows-only sources (WMI, registry,
CPU/memory counters, DPAPI, SCM) report "only available on Windows" issues instead of data.

---

## Configuration

Configuration is layered; later sources override earlier ones:

1. `appsettings.json` next to the executable (defaults)
2. `appsettings.{Environment}.json` (`Development` ships with fast intervals and `http://localhost:5080/`)
3. **`C:\ProgramData\LabMonitor\config\agent.json`** — machine configuration written by the installer
4. Environment variables prefixed `LABMONITOR_`, e.g. `LABMONITOR_Agent__ServerUrl`
5. Command line, e.g. `--Agent:ServerUrl=https://host/`

The environment is `Production` unless `--environment Development` or `DOTNET_ENVIRONMENT`
says otherwise. Invalid configuration stops the agent with exit code **3** and a clear message.

| Key (`Agent:` …) | Default | Notes |
|------------------|---------|-------|
| `ServerUrl` | *(empty)* | Base URL. Must be **https**; http only for localhost in Development. No credentials, query or fragment. Empty = collect and queue locally only. |
| `HeartbeatInterval` | `00:01:00` | 10 s – 1 h |
| `TelemetryInterval` | `00:01:00` | 10 s – 1 h |
| `HardwareInventoryInterval` | `06:00:00` | |
| `SoftwareInventoryInterval` | `06:00:00` | |
| `InventoryResendInterval` | `1.00:00:00` | Unchanged inventory is re-sent after this long |
| `StartupJitter` | `00:00:30` | Spreads a whole lab booting at once |
| `RequestTimeout` | `00:00:30` | Per HTTP request |
| `MaxRequestBodyBytes` | `4194304` | Larger payloads are refused, not sent |
| `CompressRequests` | `true` | gzip bodies ≥ 1 KB |
| `LowerProcessPriority` | `true` | BelowNormal process priority |
| `Retry:BaseDelay` / `Retry:MaxDelay` | `5 s` / `10 min` | Exponential backoff with equal jitter |
| `Queue:MaxItems` / `Queue:MaxTotalBytes` | `2000` / `20 MB` | Hard limits of the offline queue |
| `Queue:TelemetryRetention` / `Queue:InventoryRetention` | `1 day` / `14 days` | Older queued items are dropped |
| `Queue:MaxTelemetryBatchSize` | `120` | Queued samples merged per upload after an outage |
| `Logging:MinimumLevel` | `Information` | `Debug` for troubleshooting |
| `Logging:Format` | `Text` | `Json` writes CLEF for log shippers |
| `Logging:RetainedFileCount` / `FileSizeLimitBytes` | `14` / `5 MB` | |
| `Software:IncludePerUserInstalls` | `true` | Per-user installs of signed-in users (names only, no user identity) |
| `DataDirectory` | `%ProgramData%\LabMonitor` | Interactive Development runs: `%LocalAppData%\LabMonitor-Dev` (the service always uses ProgramData) |

Example machine configuration: [deploy/agent.json.example](deploy/agent.json.example).
There are **no secrets** in configuration files.

---

## Running interactively

From the repository (any OS):

```bash
# Development: fast intervals, sends to http://localhost:5080/ (start the dev receiver first)
dotnet run --project src/LabMonitor.Agent -- --environment Development

# Run on schedule but never contact a server; payloads are written to <data>/diagnostics/nosend-*.json
dotnet run --project src/LabMonitor.Agent -- --environment Development --no-send

# Collect everything once and print JSON (never sends, opens no network port)
dotnet run --project src/LabMonitor.Agent -- --collect
dotnet run --project src/LabMonitor.Agent -- --collect --output inventory.json
```

On Windows with the published exe. Production runs require an elevated ("Run as
administrator") prompt, so a standard user cannot start the agent or create its data folder;
only `--version` and `--help` work without it. The service is exempt.

```powershell
.\LabMonitor.Agent.exe --collect --output C:\Temp\inventory.json
.\LabMonitor.Agent.exe --environment Development
```

`Ctrl+C` stops gracefully. Exit codes: `0` success, `1` fatal error, `2` invalid arguments,
`3` invalid configuration, `4` administrator rights required. `--collect` also shows the inventory fingerprints and the changes
since the last inventory delivered to the server, without modifying anything.

---

## Development receiver

`tools/LabMonitor.DevReceiver` is a minimal ASP.NET Core app that implements the three agent
endpoints so you can test end to end. **It is not the production server** (no
authentication, no database).

```bash
dotnet run --project tools/LabMonitor.DevReceiver          # listens on http://localhost:5080
dotnet run --project src/LabMonitor.Agent -- --environment Development
```

* Every payload is validated (schema version, required fields, size ≤ 16 MB, gzip supported)
  and saved under `tools/LabMonitor.DevReceiver/received/<installationId>/`:
  `heartbeat-latest.json`, `inventory-{hardware|software}-latest.json`, `history/…`,
  `telemetry.jsonl`.
* The console shows one line per request, including every detected change.
* `GET http://localhost:5080/` returns a JSON summary of all agents seen.
* Duplicate `reportId`s are answered with 409 (the agent treats this as delivered).

**Simulating outages** (to watch queueing, backoff and recovery):

```bash
# At startup: every agent request gets HTTP 503
dotnet run --project tools/LabMonitor.DevReceiver -- --Simulate:StatusCode=503 --Simulate:RetryAfterSeconds=30
# At runtime (accepted from localhost only)
curl -X POST "http://localhost:5080/dev/simulate?status=503&retryAfter=30"
curl -X DELETE "http://localhost:5080/dev/simulate"
# Or simply stop and restart the receiver
```

**Testing from Windows lab PCs over the LAN.** Plain http is only accepted for localhost, so
use HTTPS with a development certificate that the PC trusts normally (the agent never
disables certificate validation):

```bash
# Linux/macOS host
tools/LabMonitor.DevReceiver/new-dev-certificate.sh 192.168.1.50 devbox.local
#   prints the exact dotnet run command and the Import-Certificate command for the lab PC
```

```powershell
# Windows host
.\tools\LabMonitor.DevReceiver\New-DevCertificate.ps1 -DnsName devbox,localhost -TrustOnThisMachine
```

Then install the agent with `-ServerUrl https://<receiver-host>:5443/`. Remove the
development certificate from the lab PC after testing.

---

## Publishing the Windows executable

From any OS with the .NET 10 SDK, in `Agent Monitor/`:

```bash
dotnet publish src/LabMonitor.Agent/LabMonitor.Agent.csproj -c Release -r win-x64 \
  --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true \
  -o publish/win-x64
```

PowerShell (same command on one line):

```powershell
dotnet publish src/LabMonitor.Agent/LabMonitor.Agent.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o publish/win-x64
```

Output in `publish/win-x64/`: `LabMonitor.Agent.exe` (≈ 38 MB, includes the .NET runtime),
`appsettings.json`, `appsettings.Development.json` and `.pdb` symbol files. For ARM64
devices use `-r win-arm64 -o publish/win-arm64`.

To deploy, copy the publish folder **and** the `deploy/` scripts to the lab PC (or a share),
e.g. put `install-service.ps1` next to `LabMonitor.Agent.exe`.

> The executable is not code-signed in V0.1. Sign it with the school's code-signing
> certificate before wide deployment (see [docs/security.md](docs/security.md)).

### Windows test package

`deploy/windows-test/build-package.sh [output-directory]` publishes the agent and builds a
self-explanatory test folder plus ZIP (default `~/Desktop/LabMonitor-Windows-Test`) for a
single test PC or VM. Each step is one double-click and asks for administrator rights itself:

| File | Does |
| --- | --- |
| `1-Collector-Test.cmd` | Runs `--collect` once and opens the JSON. Installs nothing. |
| `2-Install-Service.cmd` | Trusts the dev receiver certificate, checks the server, installs the service, then runs step 3. |
| `3-Check-Service.cmd` | Writes `C:\Temp\labmonitor-service-check.txt` (service, status, queue, logs, events) and opens it. |
| `4-Uninstall-Service.cmd` | Removes the service, its data and the dev certificate. |

The server URL is set at the top of `2-Install-Service.cmd`. The package contains the dev
receiver's public certificate (never the private key) when it has been generated with
`new-dev-certificate.sh`. This package is for testing only; production deployment uses
`install-service.ps1` with a properly issued server certificate.

---

## Service installation and management

All commands in an **elevated** PowerShell window.

### Install (or upgrade in place)

```powershell
cd "C:\path\to\Agent Monitor"
Set-ExecutionPolicy -Scope Process Bypass        # only if script execution is blocked
.\deploy\install-service.ps1 -ServerUrl https://labmonitor.school.local/
```

What it does: copies the files to `C:\Program Files\LabMonitor\Agent`, registers
**LabMonitorAgent** with automatic start and a quoted binary path, sets recovery to restart
after 1 min / 1 min / 5 min (failure count reset daily, non-zero exit counts as failure),
creates `C:\ProgramData\LabMonitor` restricted to SYSTEM and Administrators (resetting any
pre-existing ownership/permissions), writes `config\agent.json`, and starts the service.
Re-running it upgrades the binaries and keeps identity, queue and configuration.

Options:

| Parameter | Meaning |
|-----------|---------|
| `-ServerUrl <url>` | Server base URL (omit to keep the existing configuration) |
| `-SourcePath <dir>` | Folder with `LabMonitor.Agent.exe` (default: script folder, else `..\publish\win-x64`) |
| `-InstallPath <dir>` | Default `C:\Program Files\LabMonitor\Agent` |
| `-Account LocalSystem\|VirtualAccount` | Default `LocalSystem` (complete inventory). `VirtualAccount` = `NT SERVICE\LabMonitorAgent`, least privilege, but other users' per-user software and some disk-health data may be missing. |
| `-DelayedStart` | Automatic (Delayed Start) |
| `-Environment Development` | Sets `DOTNET_ENVIRONMENT=Development` for the service only (dev receiver on localhost) |
| `-NoStart` | Register but do not start |

Local test against the dev receiver on the same PC:

```powershell
dotnet run --project tools\LabMonitor.DevReceiver        # second window
.\deploy\install-service.ps1 -ServerUrl http://localhost:5080/ -Environment Development
```

### Start, stop, restart, status

```powershell
Start-Service LabMonitorAgent
Stop-Service LabMonitorAgent
Restart-Service LabMonitorAgent
Get-Service LabMonitorAgent
sc.exe qc LabMonitorAgent              # configuration (path, account, start type)
sc.exe qfailure LabMonitorAgent        # recovery actions
```

### View logs and status

```powershell
Get-ChildItem C:\ProgramData\LabMonitor\logs
Get-Content C:\ProgramData\LabMonitor\logs\agent-*.log -Tail 50 -Wait
Get-Content C:\ProgramData\LabMonitor\state\agent-status.json
```

Logs roll daily and at 5 MB; 14 files are kept. Change `Logging:MinimumLevel` to `Debug` in
`config\agent.json` and restart the service for more detail.

### Change the server URL

```powershell
.\deploy\install-service.ps1 -ServerUrl https://new-server.school.local/
# or edit C:\ProgramData\LabMonitor\config\agent.json, then:
Restart-Service LabMonitorAgent
```

### Uninstall

```powershell
.\deploy\uninstall-service.ps1                # removes service and program files, keeps data
.\deploy\uninstall-service.ps1 -RemoveData    # also deletes C:\ProgramData\LabMonitor
```

Keeping the data means a reinstall reuses the same Installation ID. `-RemoveData` deletes
identity, queue, baselines and logs; the next install gets a new Installation ID.

---

## Telemetry collected

| Data | Interval | Examples |
|------|----------|----------|
| Heartbeat | 1 min | Installation ID, hostname, agent version, uptime, Healthy/Degraded + reasons, queue depth, inventory fingerprints |
| Computer | 6 h | manufacturer, model, serial number, SMBIOS UUID, BIOS version/date, domain/workgroup, architecture |
| Operating system | 6 h | Windows edition, version (e.g. 23H2), build + UBR, install date, last boot |
| Processor | 6 h | model, sockets, cores, logical processors, max clock |
| Memory | 6 h | total/available, installed modules (slot, size, manufacturer, part number, speed) |
| Storage | 6 h | fixed volumes (size/free), physical disks (model, serial, size, SSD/HDD, bus, health when Windows reports it) |
| Network | 6 h | adapters (name, type, status, MAC, speed, IPv4/IPv6, gateways, DNS, DHCP, virtual/primary) |
| Installed software | 6 h | name, version, publisher, install date, scope (machine/user), architecture |
| Performance | 1 min | CPU %, memory %, per-volume usage, uptime |
| Changes | with inventory | installed/removed/updated software, RAM/disk/adapter/OS changes |

Field-level documentation and payload examples: [docs/telemetry.md](docs/telemetry.md).

---

## Privacy boundaries

The agent collects **machine** information only. It does **not**:

* read user documents or any personal files, browser history, e-mail or chat,
* record keystrokes, screenshots, screen contents or clipboard data,
* collect passwords or credentials,
* record which user is signed in, per-user activity, running applications or window titles,
* provide remote desktop, remote shell, file browsing or arbitrary command execution,
* listen on any network port.

Per-user installed software (from currently loaded user registry hives) is reported as an
application list only, without the user's name or SID. Hardware serial numbers and MAC
addresses are collected as asset-inventory data because asset management requires them.
Schools should still describe this processing in their acceptable-use/privacy notices.

---

## Troubleshooting

| Symptom | Check |
|---------|-------|
| Service does not start | Event Viewer → Windows Logs → System (Service Control Manager); latest file in `C:\ProgramData\LabMonitor\logs`; run `LabMonitor.Agent.exe --collect` elevated to see configuration errors (exit code 3 = invalid configuration) |
| "No ServerUrl configured" warning | Set `Agent:ServerUrl` via the installer or `config\agent.json` |
| "TLS handshake failed" | Server certificate not trusted by Windows, expired, or name mismatch. Fix the certificate; the agent will not bypass validation |
| "Connection failed" / queue growing | Server or network down. The agent backs off (max 10 min) and delivers the queue when the server returns. `agent-status.json` shows `consecutiveFailures` and `pendingQueueItems` |
| "Server rejected this device's credentials" | HTTP 401/403 from the server (future enrollment) |
| "SECURITY: … can be modified by …" | `config\agent.json` is writable by non-admins. Re-run the installer to reset permissions |
| Missing disk health / memory modules / per-user software | Running as `VirtualAccount`; some hardware/VMs do not report these values (e.g. VMware reports no DDR type). Missing values are `null`, never guessed |
| "LabMonitor Agent must be run as Administrator" (exit code 4) | Started without elevation. Use "Run as administrator", or the service |
| Clock skew warning | Fix Windows Time sync; timestamps are UTC from the PC clock |
| Too many logs | Lower `Logging:MinimumLevel`, reduce `RetainedFileCount` |

---

## Testing

```bash
dotnet test
```

The suite (233 tests: 230 run on Linux, 3 DPAPI tests run only on Windows) covers
configuration validation and shipped config files, identity persistence and clone handling,
hardware/software normalization and deduplication, WMI/registry mappings via fakes,
performance math, HTTP client behavior (status classification, gzip, size limits,
Retry-After, TLS/DNS error descriptions, response validation), backoff/jitter bounds,
connection health, queue limits/eviction/persistence, the dispatcher's offline/recovery
flows, fingerprints and change detection, baselines, DTO serialization, credential
protection and log safety.

Windows behavior that cannot be unit-tested (real WMI, registry, SCM, ACLs, DPAPI) is covered
by the acceptance checklist in [docs/implementation-plan.md](docs/implementation-plan.md#8-windows-acceptance-test).

---

## Future updater

A separate **LabMonitorUpdater** service will install new agent versions; it is designed
but not built. The agent already supports it: versioned single-folder install, data kept
outside the program folder, `state/agent-status.json` health record for post-update
verification, contract `schemaVersion`, and graceful shutdown within the SCM timeout.
Updates must be signed packages verified before installation, with automatic rollback.
See [docs/updater-design.md](docs/updater-design.md).
