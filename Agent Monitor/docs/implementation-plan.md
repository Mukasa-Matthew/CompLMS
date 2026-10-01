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
| Consequence | The solution is built and unit-tested on Linux. Windows-only code (WMI, registry, SCM, DPAPI, ACLs) compiles everywhere but can only be *executed* on Windows. Windows runtime behaviour must be verified on a Windows 10/11 test machine (see the acceptance test in the README). |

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
| System.Security.Cryptography.ProtectedData | 10.0.12 | DPAPI (machine scope) for future device credentials |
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
      Collectors/                collector interfaces + result types
      Software/                  installed-software normalisation & dedup
      Changes/                   fingerprints + inventory diff
      Communication/             API client abstraction, backoff, connection health
      Persistence/               outbox / state store abstractions
      Services/                  orchestration (inventory, telemetry, dispatch)
      Serialization/             shared JSON options
    LabMonitor.Infrastructure/   Windows + I/O implementations
      Windows/                   WMI client, P/Invoke, privilege helpers
      Collectors/                WMI/registry/.NET-API based collectors
      Identity/                  file-backed persistent device identity
      Persistence/               file outbox, atomic JSON store
      Communication/             HttpClient-based API client
      Security/                  ProgramData ACL hardening, DPAPI protector
    LabMonitor.Agent/            executable: host, CLI, workers, diagnostics
      Hosting/ Workers/ Diagnostics/ CommandLine/
  tests/
    LabMonitor.Tests/
  tools/
    LabMonitor.DevServer/        tiny local receiver for development only
  deploy/
    install-service.ps1, uninstall-service.ps1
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

`--collect` run from a non-elevated prompt works but shows less data.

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
- [ ] **Phase 2** — Persistent device identity (atomic file, ACL, clone detection).
- [ ] **Phase 3** — Computer / OS / processor / memory / storage / network collectors; `--collect`.
- [ ] **Phase 4** — Installed software collector with normalisation and dedup.
- [ ] **Phase 5** — Performance telemetry sampler.
- [ ] **Phase 6** — DTOs, HTTP API client, heartbeat worker, dev server.
- [ ] **Phase 7** — Bounded file outbox, backoff with jitter, connection health, delivery worker.
- [ ] **Phase 8** — Inventory fingerprints, baselines, change detection.
- [ ] **Phase 9** — Tests and hardening (DPAPI credential store, payload limits, response validation).
- [ ] **Phase 10** — README, docs, install/uninstall scripts.

Each phase: build, run tests, fix, commit with a conventional commit message.
