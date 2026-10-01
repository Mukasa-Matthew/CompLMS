# LabMonitor Agent — Security and Privacy

LabMonitor is a **machine-management** agent. It reports what a computer *is* and how
healthy it is, never what a person *does* on it. This document describes the threat model
and the controls in V0.1.

## Scope boundaries (by design)

The agent has **no inbound network surface and no remote control capability**:

* No listening sockets, named pipes or RPC endpoints. Diagnostic modes (`--collect`,
  `--no-send`, interactive console runs) are local command-line options only.
* No remote shell, remote PowerShell, arbitrary command execution, remote desktop, file
  browsing or file transfer.
* Server responses are treated as acknowledgements only. Nothing in a response can cause
  the agent to run code, change configuration, download files or collect additional data.
* No automatic updater in V0.1. The future updater design ([updater-design.md](updater-design.md))
  requires signed packages and runs as a separate service.

## Privacy

Never collected: user documents or files, file names, browser history, passwords or
credentials, keystrokes, screenshots, clipboard, window titles, running processes or
applications in use, logged-on user names, user SIDs, e-mail, chat, or location.

Collected: hardware, operating system, machine-wide and per-user **installed** software
(name, version, publisher, install date and location, size — per-user entries are never
attributed to a user), volume capacity and usage, network adapter configuration, and
aggregate CPU/memory/disk utilization. See [telemetry.md](telemetry.md) for every field.

Hardware serial numbers, UUID and MAC addresses are sent as inventory attributes for asset
management. They are not used as the device identity. Locally only a SHA-256 hash of
UUID + BIOS serial is kept, for clone detection.

## Threat model

| Asset | Threat | Mitigation |
|-------|--------|------------|
| Data in transit | Interception, tampering, impersonated server | HTTPS required (validator rejects `http://` except loopback in Development); default OS certificate validation, never overridden; no redirects followed |
| Agent configuration | A standard user redirects the agent to a rogue server | `C:\ProgramData\LabMonitor` restricted to SYSTEM + Administrators; config ACL audit logs a `SECURITY:` warning at every start if non-admins can write `agent.json` |
| Agent binaries | Replacing the exe to gain SYSTEM | Installed under `C:\Program Files\LabMonitor\Agent` (admin-only by default); service path always quoted |
| Future device credential | Theft, reuse on another PC | DPAPI encryption bound to the service account, admin-only `secrets\` folder, per-device credential design (no shared secret) |
| Server availability | Thousands of agents retrying at once after an outage | Shared backoff with jitter, startup jitter, heartbeats suppressed during outages, batched delivery |
| Agent availability | Malicious or broken server responses | 64 KB response cap, strict JSON parsing, fields validated, timeouts, permanent errors drop items instead of looping |
| Lab PC resources | Agent consuming disk/CPU | Bounded queue (items, bytes, age), bounded logs, BelowNormal priority, sequential collection, payload size limits |
| Logs | Secret leakage, log injection | No secrets are ever logged; server- and system-provided text is sanitized (control characters removed, truncated) before logging |
| Privacy | Function creep into surveillance | Explicit scope boundaries above; collectors are a fixed compiled set; no generic query capability |

## Transport security

* `ServerUrl` must be absolute, `https`, without embedded credentials, query or fragment.
  Plain `http` is accepted only for `localhost` / loopback with `Environment=Development`.
* TLS uses the Windows certificate store and normal chain and hostname validation.
  There is no "accept all certificates" option anywhere in the code, and none must be added.
  For test servers, trust the test CA on the client instead (see the README).
* Timeouts: 15 s connect, `RequestTimeout` (default 30 s) per request.
* Request bodies are limited by `MaxRequestBodyBytes` (default 4 MB) before sending.
  Responses are read up to 64 KB.
* Redirects are not followed (a redirect would otherwise leak payloads or credentials to
  another host). Cookies are disabled.

## Local data protection

`DataDirectoryInitializer` hardens `C:\ProgramData\LabMonitor` when running as SYSTEM or an
elevated administrator, and the install script enforces the same recursively:

* Owner: `BUILTIN\Administrators`.
* Inheritance from `C:\ProgramData` removed (by default it grants Users write access to
  new subfolders).
* `NT AUTHORITY\SYSTEM` and `BUILTIN\Administrators`: Full Control, inherited by all
  children. With `-Account VirtualAccount`, `NT SERVICE\LabMonitorAgent` gets Modify.

All state files are written atomically (temp file, flush, rename) so a power cut cannot
leave a half-written identity, queue item or baseline. Corrupt files are quarantined or
ignored with a warning, never trusted.

## Credentials

V0.1 does not use credentials and contains no hard-coded secrets, API keys or passwords.
The groundwork for per-device credentials is in place:

* `IDeviceCredentialProvider` supplies an optional `Authorization` header value. With no
  credential stored, no header is sent.
* `DpapiDeviceCredentialStore` stores the credential in `secrets\device-credential.bin`,
  encrypted with DPAPI in the **service account's user scope** (LocalSystem or the
  virtual service account) with application-specific entropy. Other accounts on the
  machine, including standard users, cannot decrypt it; administrators can, as they can
  for any locally stored secret. The plaintext buffer is zeroed after use, and the value is
  never logged; failures log only the exception type.
* The planned enrollment flow: an administrator-approved, short-lived enrollment token
  is exchanged once for a unique credential per device (preferably a client certificate with a
  non-exportable key, or a server-issued token). A compromised PC then exposes only its own
  credential, which the server can revoke individually. A single shared secret across all
  agents must not be introduced.
* Configuration files must never contain secrets: `agent.json` is readable by administrators
  and is copied around by imaging tools.

## Service hardening

* Runs as LocalSystem by default (required to read all user hives for per-user software
  and the full WMI storage namespace). `-Account VirtualAccount` runs it as
  `NT SERVICE\LabMonitorAgent` with least privilege; WMI/registry data that requires
  elevation is then reported as collection issues.
* The service path is written to the registry quoted, via `New-Service`/`Set-ItemProperty`,
  never via `sc.exe binPath=`, to avoid the unquoted service path vulnerability
  (Windows PowerShell 5.1 strips embedded quotes when calling native tools). The install
  script verifies the result.
* SCM recovery: restart after 60 s, 60 s, 5 min; failure counter reset after one day;
  recovery also triggers on non-zero exit codes (`failureflag 1`).
* `sidtype unrestricted` gives the service its own SID for ACLs.

## Log safety

* Rolling daily files, rolled at 5 MB, 14 files retained (default), about 70 MB maximum.
* Never logged: credentials, `Authorization` headers, request or response bodies, user data.
* Text from external sources (HTTP reason phrases, server messages, exception messages,
  WMI and registry strings) is passed through `TextNormalizer`, which removes control
  characters (including ANSI escape sequences and newlines that could forge log lines) and
  truncates length.
* Outages are logged once at start and once at end with a periodic reminder, so logs do not
  fill up during long outages.

## Code signing (recommendation for deployment)

V0.1 binaries are not signed. Before production rollout:

1. Sign `LabMonitor.Agent.exe` (and later the updater and packages) with an organization
   Authenticode certificate, with timestamping: `signtool sign /fd SHA256 /tr <timestamp-url> /td SHA256 /a LabMonitor.Agent.exe`.
2. Allow-list the publisher in WDAC/AppLocker where labs use application control.
3. Keep the signing key in an HSM or a protected signing service, not on build agents'
   disks.

## Reporting a vulnerability

Report security issues privately to the project maintainers rather than in public issue
trackers. Include the agent version (`LabMonitor.Agent.exe --version`) and steps to reproduce.
