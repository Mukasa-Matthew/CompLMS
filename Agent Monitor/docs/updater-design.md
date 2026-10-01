# LabMonitor Updater — Design (not implemented in V0.1)

V0.1 contains **no update mechanism**. Agents are updated by re-running
`deploy\install-service.ps1` (or a software-distribution tool such as Intune, SCCM/MECM or
PDQ). This document fixes the design so V0.1 does not block a safe updater later, and
records the rules any implementation must follow.

## Why a separate service

An agent cannot safely replace its own running executable, and an agent that updates itself
cannot recover from a bad update that stops it from starting. A separate, minimal
**LabMonitorUpdater** service:

* stops, replaces, starts and health-checks the agent;
* rolls back when the new version is unhealthy;
* is small and changes rarely, so it is itself rarely updated (and then only by the agent
  through the same verified mechanism, or by the installer).

## Rules (non-negotiable)

1. **Signed packages only.** Every package is signed by the organization's release key. The
   updater verifies the signature and the SHA-256 hash in the signed manifest **before**
   extracting anything. An unsigned, tampered or unknown-key package is rejected and logged.
   HTTPS alone is not sufficient: it authenticates the download server, not the release.
2. **No downgrade** unless the signed manifest explicitly marks the target as an approved
   rollback version (prevents replaying an old vulnerable signed release).
3. **No arbitrary commands.** A package contains files and a manifest; it does not contain
   scripts that the updater executes. The updater performs a fixed, compiled sequence of steps.
4. **Pull, not push.** The updater has no listening socket. It polls the server over HTTPS
   with normal certificate validation, authenticated with the device's own credential.
5. **Least privilege.** Only the updater service account can write to the install
   directory. Downloads go to an admin-only staging folder.
6. **Staged rollout.** The server decides which devices get which version (rings: pilot lab,
   then 10 %, then all), so a bad release reaches few machines.

## Package format

```
labmonitor-agent-0.2.0-win-x64.zip
├── manifest.json        { product, version, runtime, files[{path, sha256, size}], minUpdaterVersion, rollbackAllowed }
├── manifest.sig         detached signature over manifest.json (e.g. ECDSA P-256 or RSA-PSS 3072)
└── payload/…            files listed in the manifest
```

The release public key(s) are embedded in the updater at build time (with a key ID to allow
rotation). Additionally the executables inside are Authenticode-signed so Windows
application control (WDAC/AppLocker) can allow them by publisher.

## Versioned installation layout

```
C:\Program Files\LabMonitor\
├── Agent\
│   ├── 0.1.0\LabMonitor.Agent.exe
│   ├── 0.2.0\LabMonitor.Agent.exe
│   └── current.json            { "version": "0.2.0", "previous": "0.1.0" }
└── Updater\LabMonitor.Updater.exe
```

Switching versions changes the service's `ImagePath` (quoted) to the new folder. The previous
version folder is kept until the new one is confirmed healthy, so rollback does not need a
download. Data in `C:\ProgramData\LabMonitor` is shared and must stay backward compatible
(the state files carry `schemaVersion` for this reason).

## Update sequence

```
1. Poll      GET api/v1/updates?installationId=…&version=…  (device-authenticated)
2. Download  to C:\ProgramData\LabMonitor\updates\staging\ (size-limited, resumable)
3. Verify    signature → manifest hash list → every file hash; check version rules
4. Extract   to Agent\<version>\ (new folder, never over the running version)
5. Stop      agent service (agent writes state=stopped, cleanShutdown=true)
6. Switch    service ImagePath → new version (quoted); current.json updated atomically
7. Start     agent service
8. Check     health (below) within a timeout, e.g. 5 minutes
9a. Healthy  → report success; delete versions older than "previous"
9b. Unhealthy → stop, restore previous ImagePath, start, report failure with reason;
               mark the version as bad locally so it is not retried
```

Every step is logged locally and reported to the server; a power cut at any step leaves
either the old or the new version fully installed (the switch in step 6 is the commit point,
and the updater re-checks on startup).

## Health check contract (already provided by V0.1)

The agent writes `C:\ProgramData\LabMonitor\state\agent-status.json`:

```json
{
  "schemaVersion": 1,
  "state": "running",
  "agentVersion": "0.1.0",
  "processId": 4120,
  "environment": "Production",
  "startedAtUtc": "2026-10-01T08:00:01+00:00",
  "updatedAtUtc": "2026-10-01T08:15:02+00:00",
  "stoppedAtUtc": null,
  "cleanShutdown": false,
  "lastSuccessfulContactUtc": "2026-10-01T08:15:00+00:00",
  "consecutiveFailures": 0,
  "pendingQueueItems": 0,
  "status": "healthy",
  "statusReasons": []
}
```

The new version is considered healthy when, within the timeout:

* the service is `Running` and has not been restarted by SCM recovery;
* `agent-status.json` shows `state: running`, the **new** `agentVersion`, the service's
  `processId`, and `updatedAtUtc` after the switch;
* if the server was reachable before the update: `lastSuccessfulContactUtc` is after the
  switch (the new version can talk to the server).

Optional later addition: an agent `--self-test` command that validates configuration and
local state and exits with a status code, run by the updater before switching.

## Server responsibilities (future)

* Publish signed manifests and packages; keep the signing key offline / in an HSM.
* Assign versions to devices by ring; support pausing a rollout.
* Record update results per device; automatically halt a rollout if failures exceed a
  threshold.

## What V0.1 already does to prepare

* Agent version in every payload, the `User-Agent` and `X-LabMonitor-Agent-Version`.
* `agent-status.json` health record with clean-shutdown tracking.
* Clean, fast shutdown within the SCM stop timeout (state persisted, queue on disk).
* Versioned, backward-compatible state files (`schemaVersion`).
* Per-device credential groundwork (`IDeviceCredentialStore`) for authenticated update polling.
* Install script that already handles changing the executable path safely (quoted path,
  re-registration).
