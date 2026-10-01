# LabMonitor Agent — Implementation Plan

This document records the initial workspace assessment, the technology decisions,
and the phased implementation checklist for the first production-minded prototype
of the Windows endpoint agent.

## 1. Workspace assessment (start of project)

| Item | Finding |
|------|---------|
| Repository | No Git repository existed. Workspace contained only an empty `Agent Monitor/` folder. |
| Existing code | None. |
| Build machine | Ubuntu 26.04 (Linux). No .NET SDK installed; .NET 10 SDK 10.0.401 installed user-locally (`~/.dotnet`). |
| Consequence | The solution is built and unit-tested on Linux. Windows-only code (WMI, registry, SCM, DPAPI, ACLs) compiles everywhere but can only be *executed* on Windows. Windows runtime behaviour must be verified on a Windows 10/11 test machine (see [section 8](#8-windows-acceptance-test)). |

The agent solution lives in `Agent Monitor/`; the Git repository root is the
workspace root so the future server/dashboard can live alongside it.

## 2. Platform and dependency decisions

Verified against the official .NET release index
(`https://dotnetcli.blob.core.windows.net/dotnet/release-metadata/releases-index.json`)
and nuget.org on 2026-10-01.

| Channel | Type | Phase | End of support |
|---------|------|-------|----------------|
| .NET 11 | STS | RC (go-live) — not GA | — |
| **.NET 10** | **LTS** | **Active** | **2028-11-14** |
| .NET 9 | STS | Maintenance | 2026-11-10 |
| .NET 8 | LTS | Maintenance | 2026-11-10 |

**Decision: .NET 10 (LTS), SDK 10.0.401, runtime 10.0.12.** .NET 8/9 leave support
in six weeks; .NET 11 is not GA.

| Package | Version | Purpose |
|---------|---------|---------|
| Microsoft.Extensions.Hosting | 10.0.12 | Generic host, DI, configuration, options |
| Microsoft.Extensions.Hosting.WindowsServices | 10.0.12 | SCM integration (`AddWindowsService`) |
| Microsoft.Extensions.Http | 10.0.12 | `IHttpClientFactory`, handler lifetime management |
| System.Management | 10.0.12 | WMI/CIM queries (Windows only at runtime) |
| System.Security.Cryptography.ProtectedData | 10.0.12 | DPAPI (service-account user scope + entropy) for future device credentials |
| Serilog | 4.4.0 | Structured logging |
| Serilog.Extensions.Hosting | 10.0.0 | Serilog ↔ Microsoft.Extensions.Logging bridge |
| Serilog.Sinks.File | 7.0.0 | Rolling, size-capped, retained log files |
| Serilog.Sinks.Console | 6.1.1 | Console output in interactive mode |
| Serilog.Formatting.Compact | 3.0.0 | Optional JSON (CLEF) log format |
| xunit.v3 | 4.0.1 | Tests, run on Microsoft.Testing.Platform (`global.json` opts `dotnet test` in, as required by the .NET 10 SDK) |
| Microsoft.Extensions.TimeProvider.Testing | 10.10.0 | `FakeTimeProvider` for deterministic time tests |

Deliberately **not** used:

* **Win32_Product** — triggers MSI consistency checks/repairs; slow.
* **PerformanceCounter** — slow to initialise, extra package; `GetSystemTimes` /
  `GlobalMemoryStatusEx` are cheaper.
* **Polly / Http.Resilience** — the retry needs are small; a tested in-house bounded
  exponential backoff keeps the dependency surface small.
* **SQLite** — a bounded file spool (one JSON file per item, atomic rename) is
  sufficient for a few hundred small items and has no native dependency.
* **Moq / FluentAssertions** — hand-written fakes and xUnit asserts.

## 3. Solution structure

```
Agent Monitor/
  LabMonitor.slnx
  global.json                    SDK pin (10.0.x, latestFeature roll-forward)
  Directory.Build.props          shared compiler settings, version
  Directory.Packages.props       central package versions
  src/
    LabMonitor.Core/             platform-neutral logic, no Windows APIs
      Configuration/             options model + validation, path resolution
      Models/                    inventory, telemetry, identity models
      Contracts/                 API DTOs (heartbeat, inventory, telemetry)
      Collectors/                collector interfaces, WMI/disk/network mappings
      Identity/                  installation identity + clone detection logic
      Normalization/             text and hardware value sanitizers
      Software/                  installed-software normalisation & dedup
      Inventory/                 stable profiles, fingerprints, diff, baselines
      Communication/             API client abstraction, backoff, connection health
      Persistence/               outbox policy, local status abstractions
      Security/                  device credential abstractions
      Services/                  orchestration (inventory, telemetry, heartbeat, dispatch)
      Serialization/             shared JSON options
    LabMonitor.Infrastructure/   Windows + I/O implementations
      Windows/                   WMI client, registry reader, P/Invoke, privilege helpers
      Collectors/                WMI/registry/.NET-API based collectors
      Identity/                  file-backed identity store, SMBIOS identifier source
      Persistence/               atomic files, file outbox, baselines, status file
      Communication/             HttpClient-based API client, no-send client
      Security/                  ProgramData ACL hardening, DPAPI store, config audit
    LabMonitor.Agent/            executable: host, CLI, workers, diagnostics
      Hosting/ Workers/ Diagnostics/ CommandLine/
  tests/
    LabMonitor.Tests/
  tools/
    LabMonitor.DevReceiver/      local development receiver (never deployed)
  deploy/
    install-service.ps1, uninstall-service.ps1, agent.json.example
  docs/
```

Core targets `net10.0` and has no Windows dependency, so all business logic is
unit-tested on any OS. Windows-only classes are annotated
`[SupportedOSPlatform("windows")]` and the CA1416 analyzer (warnings as errors)
prevents unguarded calls.

## 4. Data sources per collector

| Collector | Source | Notes |
|-----------|--------|-------|
| Computer | `Win32_ComputerSystem`, `Win32_BIOS`, `Win32_ComputerSystemProduct`, `Environment.MachineName`, `RuntimeInformation` | Serial from BIOS, SMBIOS UUID used only for clone detection |
| Operating system | `Win32_OperatingSystem`, `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion` (DisplayVersion, UBR, EditionID), `Environment.TickCount64` | `ProductName` in registry says "Windows 10" on Windows 11, so `Caption` is preferred |
| Processor | `Win32_Processor`; utilisation from `GetSystemTimes` (kernel32) deltas | |
| Memory | `GlobalMemoryStatusEx` (kernel32); modules from `Win32_PhysicalMemory` | Module info optional |
| Storage | `DriveInfo` (fixed volumes); `MSFT_PhysicalDisk` (`root\Microsoft\Windows\Storage`) with `Win32_DiskDrive` fallback | Health reported only when the provider returns it |
| Network | `System.Net.NetworkInformation.NetworkInterface` | No WMI needed; virtual adapters flagged, primary chosen by state + gateway |
| Installed software | Registry `...\CurrentVersion\Uninstall` in 64-bit and 32-bit views (HKLM), plus loaded user hives in `HKEY_USERS` (per-user installs) | Never `Win32_Product` |
| Performance | `GetSystemTimes`, `GlobalMemoryStatusEx`, `DriveInfo`, `TickCount64` | No WMI on the hot path |

## 5. Privileges

| Capability | Requirement |
|------------|-------------|
| Register / start / stop service | Administrator |
| Write `C:\ProgramData\LabMonitor`, harden ACLs | Administrator or LocalSystem |
| `MSFT_PhysicalDisk` health, physical disk serials | Typically Administrator/LocalSystem |
| Per-user installed software (other users' loaded hives) | LocalSystem/Administrator |
| WMI `root\cimv2` basics, HKLM uninstall keys, `NetworkInterface` | Standard user is enough |

The service runs as **LocalSystem** by default in this prototype because complete
inventory needs it. It opens no listening ports and accepts no remote commands.
The install script also supports the least-privilege virtual account
`NT SERVICE\LabMonitorAgent`; collectors degrade gracefully (fields reported as
unavailable) under that account.

Interactive Production runs (including `--collect`) require an elevated prompt and exit
with code 4 otherwise, so a standard user cannot create the machine-wide data folder with
permissions they control. The service and `--version`/`--help` are exempt.

## 6. Assumptions

1. Windows 10 (1809+) / Windows 11, x64 (arm64 publish also supported).
2. Clocks are roughly correct; all timestamps are UTC.
3. The central server will speak HTTPS with a certificate trusted by Windows.
4. Lab machines are often deployed from disk images. A cloned identity file would
   cause duplicate device IDs, so the identity is bound to a hardware fingerprint
   (SMBIOS UUID + BIOS serial). If the binding no longer matches, a new ID is
   generated and the previous ID is reported so the server can link records.
5. Per-user installed software is reported without the user's name or SID.
6. Microsoft Store (MSIX) apps are out of scope for this phase.
7. Self-contained publishing is recommended, so lab PCs need no separate .NET
   runtime installation.

## 7. Implementation checklist

- [x] **Phase 1** — Solution structure, Windows Service host, CLI, configuration + validation, Serilog rolling logs, data directory.
- [x] **Phase 2** — Persistent installation identity (atomic file + backup, clone detection, Device ID reserved for the server).
- [x] **Phase 3** — Computer / OS / processor / memory / storage / network collectors; `--collect`.
- [x] **Phase 4** — Installed software collector with normalisation and dedup.
- [x] **Phase 5** — Performance telemetry sampler.
- [x] **Phase 6** — DTOs, HTTP API client, heartbeat worker, development receiver (`tools/LabMonitor.DevReceiver`).
- [x] **Phase 7** — Bounded file outbox, backoff with jitter, connection health, delivery worker.
- [x] **Phase 8** — Inventory profiles, fingerprints, acknowledged baselines, plain-language change detection.
- [x] **Phase 9** — Hardening: DPAPI credential store, config-file ACL audit, local status file, log-safety tests.
- [x] **Phase 10** — README, docs, install/uninstall scripts, shipped-configuration tests.

Each phase: build, run tests, fix, commit with a conventional commit message.

All phases were built and tested on Ubuntu only. Everything that needs Windows at
runtime (WMI, registry, kernel32, SCM, ACLs, DPAPI, PowerShell scripts) compiles and
is covered by fakes, but is **not validated** until section 8 has been completed on
Windows 10 and Windows 11.

## 8. Windows acceptance test

Run on one **Windows 10 22H2** and one **Windows 11 23H2/24H2** machine (physical lab PC
preferred; a VM is acceptable for everything except disk health and SMBIOS values). Record
pass/fail and notes for each step. Use an elevated PowerShell unless stated otherwise.

### 8.1 Preparation

1. On the build machine: `dotnet publish src/LabMonitor.Agent/LabMonitor.Agent.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o publish/win-x64`.
2. Copy `publish\win-x64\*` and `deploy\*.ps1` into one folder on the test PC, e.g. `C:\Temp\LabMonitor`. Do **not** install the .NET runtime (self-contained must work without it).
3. Copy `tools\LabMonitor.DevReceiver` sources to the test PC (needs the .NET 10 SDK) **or** run the receiver on another machine with HTTPS (see README "Development receiver"); note which.
4. If the files came from a download/share: `Get-ChildItem C:\Temp\LabMonitor | Unblock-File`.
5. `Set-ExecutionPolicy -Scope Process Bypass` in the elevated window.

### 8.2 Diagnostic collection (no service, no network)

| # | Step | Expected |
|---|------|----------|
| 1 | `.\LabMonitor.Agent.exe --version` | Prints version 0.1.0, exit code 0 (`$LASTEXITCODE`) |
| 2 | `.\LabMonitor.Agent.exe --help` | Usage text, exit code 0 |
| 3 | `.\LabMonitor.Agent.exe --bogus` | Error message, exit code 2 |
| 4 | Elevated: `.\LabMonitor.Agent.exe --collect --output C:\Temp\inv.json` | Completes in < 30 s, exit 0; no network traffic (check with `Get-NetTCPConnection -OwningProcess` while running, or Resource Monitor) |
| 5 | Open `inv.json`: `computer` | Manufacturer, model, serial (or `null` for OEM placeholder), BIOS version/date, domain/workgroup match `msinfo32` |
| 6 | `operatingSystem` | Caption says Windows 10/11 correctly (Windows 11 not reported as 10); `displayVersion` (e.g. 23H2), `buildNumber` + `updateBuildRevision` match `winver` |
| 7 | `processor`, `memory` | Core/thread counts match Task Manager; RAM total and per-module capacity, speed and type (DDR4/DDR5) match Task Manager → Memory |
| 8 | `storage` | Every fixed volume present with correct size/free space; USB sticks absent; physical disks show model, `mediaType` (SSD/HDD), `busType` (NVMe/SATA), `healthStatus` matching `Get-PhysicalDisk` |
| 9 | `network` | Physical adapters with correct MAC and speed; Hyper-V/VMware/VPN adapters `isVirtual: true`; exactly one `isPrimary`; IPv4/gateway/DNS match `ipconfig /all` |
| 10 | `software` | Compare to Settings → Apps / `appwiz.cpl`: 64-bit and 32-bit programs present, no duplicates, no "Security Update for…" KB entries; a per-user install (e.g. VS Code user installer) appears with `scope: user` and no user name |
| 11 | `issues` | Empty, or each issue is understandable (e.g. a VM without SMBIOS serial) |
| 12 | Check Event Viewer → Application/MSI events during step 4 | **No** MSI "reconfiguration"/consistency events (proves `Win32_Product` is not used) |
| 13 | Non-elevated prompt: `.\LabMonitor.Agent.exe --collect`; also double-click `LabMonitor.Agent.exe` in Explorer | "must be run as Administrator" message, exit code 4; the double-clicked window waits for a key; `C:\ProgramData\LabMonitor` is **not** created |
| 14 | Search `inv.json` and the logs for your user name, document names, browser data | Nothing found (user names may appear only in `installLocation` paths of per-user apps — note if so) |

### 8.3 Interactive run against the development receiver

| # | Step | Expected |
|---|------|----------|
| 1 | Window 1: `dotnet run --project tools\LabMonitor.DevReceiver` | Listening on `http://localhost:5080` |
| 2 | Window 2: `.\LabMonitor.Agent.exe --environment Development` | Startup log shows Installation ID, environment, data folder `%LocalAppData%\LabMonitor-Dev`; heartbeats every 15 s in both windows |
| 3 | Within ~30 s | Receiver logs a hardware and a software inventory report and telemetry; files under `tools\LabMonitor.DevReceiver\received\<installationId>\` |
| 4 | Ctrl+C in window 2 | Clean shutdown within a few seconds; `state\agent-status.json` has `"state": "stopped"`, `"cleanShutdown": true` |
| 5 | Start the agent again | Same Installation ID; inventory logged as unchanged (not resent) |

### 8.4 Service installation (production mode, LocalSystem)

| # | Step | Expected |
|---|------|----------|
| 1 | Start the receiver as in 8.3 (or use an HTTPS test server and its URL below) |  |
| 2 | `.\install-service.ps1 -ServerUrl http://localhost:5080/ -Environment Development` (or `-ServerUrl https://<test-server>/` without `-Environment`) | Completes without errors; prints binary path and account |
| 3 | `Get-Service LabMonitorAgent` | Status Running, StartType Automatic |
| 4 | `Get-CimInstance Win32_Service -Filter "Name='LabMonitorAgent'" \| Select PathName, StartName` | PathName is **quoted** `"C:\Program Files\LabMonitor\Agent\LabMonitor.Agent.exe"`; StartName `LocalSystem` |
| 5 | `sc.exe qfailure LabMonitorAgent` and `sc.exe qfailureflag LabMonitorAgent` | Restart 60000 / 60000 / 300000 ms, reset 86400 s; failure flag 1 |
| 6 | `sc.exe qdescription LabMonitorAgent` | Description set |
| 7 | `Get-ChildItem C:\ProgramData\LabMonitor` | `config`, `identity`, `logs`, `queue`, `state`, `secrets` exist; log `logs\agent-YYYYMMDD.log` shows "WindowsService" host mode |
| 8 | `icacls C:\ProgramData\LabMonitor` and `icacls C:\ProgramData\LabMonitor\config\agent.json` | Only `NT AUTHORITY\SYSTEM:(OI)(CI)(F)` and `BUILTIN\Administrators:(OI)(CI)(F)` (inherited on children); no `Users`/`Everyone`/`CREATOR OWNER`; owner Administrators (`Get-Acl ... \| Select Owner`) |
| 9 | As a **standard user**: `Get-Content C:\ProgramData\LabMonitor\config\agent.json` and try to create a file in `C:\ProgramData\LabMonitor\queue` | Access denied for both |
| 10 | Log contains no `SECURITY:` warning | Pass |
| 11 | Receiver shows heartbeats, inventory, telemetry from the service | Pass |
| 12 | Task Manager → Details → LabMonitor.Agent.exe | Base priority Below normal (Normal when installed with `-Environment Development`); memory typically < 80 MB working set; CPU ≈ 0 % between collections |

### 8.5 Reboot and no-user operation

| # | Step | Expected |
|---|------|----------|
| 1 | Restart Windows and **do not log on** for 5 minutes | Receiver keeps getting heartbeats before anyone logs on |
| 2 | Log on, check the log | One clean stop before the reboot (`state` file `cleanShutdown: true` at that time) and a new start; Installation ID unchanged |
| 3 | Shutdown timing: `Restart-Service LabMonitorAgent` | Completes in well under 20 s; no SCM timeout event 7011 |

### 8.6 Outage, backoff and offline queue

| # | Step | Expected |
|---|------|----------|
| 1 | Stop the receiver for 10 minutes | Agent log: one warning when the outage starts, no per-request error spam; `queue\` fills with telemetry files; `state\agent-status.json` shows `consecutiveFailures` rising |
| 2 | Restart the receiver | Within the current backoff delay (max 1 min in Development, 10 min in Production) the log reports the outage ended and queued telemetry is delivered in batches; `queue\` empties |
| 3 | Restart receiver with `--Simulate:StatusCode=503 --Simulate:RetryAfterSeconds=30` | Agent waits at least 30 s between attempts |
| 4 | Disconnect the network cable / disable Wi-Fi for 5 minutes, reconnect | Same behaviour as 1–2; no crash |
| 5 | Stop the receiver, `Restart-Service LabMonitorAgent`, wait, start the receiver | Items queued before the restart are delivered after it |

### 8.7 TLS (with an HTTPS test server)

| # | Step | Expected |
|---|------|----------|
| 1 | Point the agent at an HTTPS server whose certificate is **not** trusted by Windows | Log reports a TLS/certificate failure; nothing delivered; data queued |
| 2 | Import the test CA into `LocalMachine\Root` (or use a properly issued certificate), restart the service | Delivery succeeds; queue drains |
| 3 | Use a URL whose host name does not match the certificate | Rejected |
| 4 | Set `ServerUrl` to `http://<non-localhost>/` in `agent.json` and restart (Production) | Service fails to start with exit code 3; log/event explains `ServerUrl must use https` |

### 8.8 Inventory change detection

| # | Step | Expected |
|---|------|----------|
| 1 | Install a small application (e.g. 7-Zip) machine-wide | Next software inventory (≤ 5 min in Development, else restart the service) reports `"7-Zip … installed"` |
| 2 | Uninstall it | `"… removed"` reported |
| 3 | Upgrade an application | `"… version changed from A to B"` |
| 4 | If possible: add/remove a USB-attached disk (should **not** appear), change a RAM module or internal disk | RAM/disk change reported with plain-language summary |
| 5 | Stop the receiver, install an app, wait for the inventory, start the receiver | The change is delivered after recovery (baseline advanced only after acknowledgement) |

### 8.9 Identity and cloning

| # | Step | Expected |
|---|------|----------|
| 1 | Note `installationId` in `identity\installation.json`; reboot | Unchanged |
| 2 | Change the hostname, reboot | Same `installationId`; inventory change "Hostname changed from A to B" |
| 3 | Copy `C:\ProgramData\LabMonitor\identity\` from PC A to PC B (stop the service on B first), start B | B logs the warning "Installation identity … belongs to different hardware. Generated new identity …" and reports the old ID as `previousInstallationId` in heartbeats and inventory |
| 4 | Corrupt `installation.json` (write random text), restart | Restored from `installation.json.bak`, same ID |

### 8.10 Virtual account and DPAPI

| # | Step | Expected |
|---|------|----------|
| 1 | `.\install-service.ps1 -Account VirtualAccount` | Service runs as `NT SERVICE\LabMonitorAgent`; `icacls` shows that SID with Modify on the data folder |
| 2 | Compare inventory with 8.2 | Missing data is reported as `issues`, never as fake values; service keeps running |
| 3 | Run `dotnet test` from the repo on the Windows machine | The 3 DPAPI tests run (not skipped) and pass |

### 8.11 Configuration audit

| # | Step | Expected |
|---|------|----------|
| 1 | `icacls C:\ProgramData\LabMonitor\config\agent.json /grant "*S-1-5-32-545:(M)"`, restart the service | Log contains a `SECURITY:` warning naming `BUILTIN\Users` |
| 2 | Re-run `install-service.ps1` | ACL reset; warning gone after restart |

### 8.12 Upgrade and uninstall

| # | Step | Expected |
|---|------|----------|
| 1 | Re-run `install-service.ps1` with a newer build | Service restarted with new binary; Installation ID, queue and baselines preserved |
| 2 | `.\install-service.ps1 -InstallPath D:\LabMonitor\Agent` (if a D: drive exists) | Service re-registered with the new quoted path |
| 3 | `.\uninstall-service.ps1` | Service removed (`Get-Service LabMonitorAgent` fails); `C:\Program Files\LabMonitor\Agent` removed; `C:\ProgramData\LabMonitor` kept |
| 4 | `.\uninstall-service.ps1 -RemoveData` (re-install first) | Data folder removed as well |
| 5 | `.\uninstall-service.ps1 -WhatIf` | Describes actions, changes nothing |

### 8.13 Sign-off

The agent is accepted for a pilot lab when every step above passes on both Windows 10 and
Windows 11 (or deviations are documented and accepted), and the resulting payloads have
been reviewed for privacy by the responsible staff member.
