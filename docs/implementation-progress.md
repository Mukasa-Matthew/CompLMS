# Implementation progress

## Anchor client and administrator status (11 December 2026)

The server now reads the separately running local anchor through an authenticated, bounded client and reports its connection and state comparison in management status. An integration test compares a real PostgreSQL state row against the independent local process and observes a mismatch after simulating an older row. The database and anchor are not yet coordinated and no full database restore or agent receipt exchange has been tested. Management remains hard-blocked. See `DEVELOPMENT-STATUS.md`.

## Experimental independent anchor (11 December 2026)

Added an experimental authenticated Python/SQLite compare-and-set service in `recovery-anchor` and an isolated signed, device/server-bound receipt primitive. They are not integrated with the application or agents. Management availability, existing lease acknowledgements, progress renewals and installer downloads are explicitly blocked until recovery integrity is established; monitoring endpoints remain available. Six anchor tests pass; see `DEVELOPMENT-STATUS.md` for current test results and blockers. The full regression suite's legacy management tests require a real anchor fixture and currently fail at the deliberate safety gate. Do not deploy or label this recovery architecture complete.

## Recovery receipt design and containment (11 December 2026)

Threat model and proposed protocol are in `recovery-receipts-design.md`. A malicious enrolled device could previously poison global recovery counters; its unverified poll claims now affect only its own eligibility. The targeted attack and local quarantine tests pass. Automatic global restore detection is consequently unavailable until the independent monotonic anchor and authenticated receipts are implemented. Keep management disabled and follow the current blocker in `DEVELOPMENT-STATUS.md`; this is not the completed receipt architecture.

## Stabilization update (11 December 2026)

See `DEVELOPMENT-STATUS.md` for the current handover and precise test results. Fixed endpoint-specific HTTP 409 handling, the agent test compilation error, expired installer-lease access, malformed persisted trust state, trust-bundle self-revocation matching and ignored progress-report failures. Recovery counter arithmetic now fails safely instead of wrapping. After these fixes, 128 server tests and 361 agent tests passed; four Windows-only agent tests were skipped. These changes are local and do not establish production readiness. Real Windows execution is unverified, and an authenticated device can still falsely trigger global rollback detection or exhaust recovery counters; resolving that trust-design issue is a security gate for privileged management.

## Current status (11 December 2026, evening)

This section is the current summary. The dated entries below are the history; where they say something is missing, check here first, because later work may have completed it.

### Completed and verified

- **Installer intelligence (milestone 4).** Uploaded installers are inspected without running them. Inspection uses 7-Zip inside a Bubblewrap sandbox with:
  - no network and all namespaces unshared;
  - all capabilities dropped and the environment cleared;
  - a read-only system, with the installer bound read-only at one path;
  - prlimit caps of 512 MB address space, 10 s of CPU, no file writes and no core dumps;
  - a 120 s timeout that kills the process tree, and bounded output;
  - no shell, and argument lists that end with `--`.

  If the sandbox, `bwrap` or `7z` is missing, analysis fails closed and reports `SandboxUnavailable`.

  For each installer, LabMonitor reports:
  - **Extracted values.** For EXE files: PE version resources and the fixed version. For MSI files: the Property table and Summary Information. For MSIX files: AppxManifest. Each value carries its source.
  - **Installer type with evidence.** Inno Setup, NSIS, WiX Burn, MSI or MSIX.
  - **The real icon.** PNG, ICO or DIB, normalised to a validated PNG or ICO no larger than 512 KB.
  - **Suggestions.** Silent switches documented for the detected technology, plus detection rules.

  Nothing is guessed for an unidentified technology. The UI separates verified facts (the SHA-256 rechecked from the stored file, and the PE machine architecture) from extracted values and from suggestions.
- **Real samples.** These were checked through the API and in a real browser:
  - **Official Git for Windows 2.56.1.2 (64-bit).** SHA-256 `4666C082…D8B1F`, which matches the release page. Extracted: Git 2.56.1.2, The Git Development Community, Inno Setup (setup data 7.1.1), x64, with the icon.
  - **7-Zip 26.06 MSI**, downloaded from 7-zip.org. Extracted: name, version 26.06.00.0, Igor Pavlov, x64, ProductCode, UpgradeCode and PackageCode.
  - **7-Zip 26.06 EXE.** Name, version and publisher extracted, and the icon. Its technology is reported as "Not identified" (7-Zip's own self-extractor), so no switches are suggested. The 7-Zip vendor publishes no hashes, so the authenticity of both 7-Zip files is unverified.

  All three remain `Quarantined`, with "Malware scan unavailable" and "Signature not checked".
- **Duplicate uploads.** Uploading a file whose SHA-256 is already in the catalog returns 409 with the existing record's ID. No second copy is stored and no audit event is written. The dashboard offers "Open it". The check runs under the existing upload advisory lock, so it cannot race.
- **Management pipeline (milestone 5) with Refresh inventory as the only task type:**
  - **Signing keys.** Created only by the local `--create-management-signing-key` command, as a PKCS#8 file with mode 0600 in a private 0700 directory outside the web root. Activated and revoked in the dashboard, with audit events.
  - **Generations.** Activation and recovery each create a new generation, and every task is bound to one.
  - **Signed task envelope (v2).** Fields in fixed order: version, task, device, generation, type, issue time and expiry. Signed with ECDSA P-256.
  - **Agent endpoints.** Device-authenticated poll, acknowledgement, progress and result. Each request is limited to 16 KB, and leases are conditional and device-bound.
  - **Agent side.** Verifies trusted keys and the allowlist, then writes a create-only admission journal before running anything. After a restart, reconciliation reports interrupted tasks as `Interrupted` and never re-runs them.
  - **Audit.** Every step from creation to result is audited.
  - **Gates.** Dispatch needs the server setting `ManagementDispatchEnabled`, an active key whose private key is usable, and an active generation. The agent ships with management disabled.
  - **Not available:** privileged actions such as restart, shutdown, installation or a shell.
- **End-to-end demonstration in a real browser.** Run against an isolated local Postgres container and the published server, with the real agent running on this Linux machine in Development mode:
  1. Signed in.
  2. Activated the pending key, then activated management (new generation `23820582…`).
  3. Created an enrollment code, and the agent enrolled with it.
  4. The agent polled and reported protocol 2 with capability `RefreshInventory`.
  5. Sent "Refresh inventory" from the computer's page.
  6. The agent leased and verified the task, journalled it, ran it, and reported `Failed (InventoryIncomplete) — Hardware: Submitted; software: CollectionFailed`.

  That failure is the correct result on Linux, where the Windows registry doesn't exist. The task row shows the signing key, lease, start and completion times. The journal holds `<id>.json`, `<id>.outcome.json` and `<id>.reported`. The audit log shows task created → leased → completed.
- **Other browser checks:**
  - **Monitoring pages.** Overview with the lab map, computers list, device detail with live telemetry, Software and Settings.
  - **Upload progress.** Real XHR progress with the upload throttled through DevTools (0→94 % recorded, 95 distinct values). The API was the real one.
  - **Unauthenticated access is refused (401):** the catalog list, icon and management status endpoints, agent polls without credentials, and a wrong password.
- **Fixes from the browser run:**
  - Sonner's toast styles were blocked by the CSP, so they are now bundled statically; the CSP was not loosened.
  - A stale lazy-loaded chunk after a redeploy used to blank the page. A page error boundary now offers a reload, verified by removing a chunk.
  - Quarantine alert: duplicate icon removed. The upload progress bar now uses the brand colour.
  - The file input is cleared after a successful upload.
  - The audit log shows readable labels for catalog and management events.
- **Agent fix.** `InventoryCoordinator` now runs each inventory section one run at a time. A requested refresh overlapping a scheduled run could otherwise report the same change twice; a test reproduces this.

### Test results (this session, Linux, local only)

| Suite | Result |
|---|---|
| Server (`web/server`, `dotnet test`, Testcontainers Postgres, real installer samples supplied) | 81 total, 81 passed |
| Agent (`agent`, `dotnet test`) | 304 total, 300 passed, 4 skipped (Windows-only DPAPI) |
| Dashboard (`npm run check`: typecheck, lint, Vitest) | 20 files, 77 tests passed |
| Dashboard production build | built; served by the local server for the browser run |

The server suite was run with `LABMONITOR_TEST_INSTALLER`, `LABMONITOR_TEST_SECOND_INSTALLER` and `LABMONITOR_TEST_MSI_INSTALLER` pointing to the downloaded samples. Without them, the three real-sample tests skip. Two checks were confirmed by mutation: removing the generation check fails the pipeline test, and removing the input reset fails the upload test.

The browser screenshots are saved locally in `.verification/2026-12-11-browser/`. That folder is excluded from git through `.git/info/exclude` because the device-detail images show this development machine's IP and MAC addresses.

### Modified components

- **Server:**
  - `SoftwareCatalog/` (sandbox, inspectors, icon, MSI, analysis, endpoints)
  - `Management/` (signing keys, dispatch, agent endpoints, recovery and activation, signer v2)
  - `Dashboard/DashboardEndpoints.cs` (task-aware device deletion)
  - `Program.cs`
  - `ServerOptions.cs`
  - `Data/`
  - Migrations `CatalogInstallerIntelligence` and `ManagementDispatchPipeline` (local only)
- **Agent:**
  - `Core/Management/` (envelope v2, admission, contracts, processor, Refresh inventory handler)
  - `Core/Services/InventoryCoordinator.cs`
  - `Infrastructure/Persistence/FileExecutionJournal.cs`
  - `HttpAgentApiClient`
  - `Agent/Workers/ManagementWorker.cs`
  - Dependency-injection registration
- **Dashboard:**
  - Catalog and package details pages, the management status, keys and tasks panels, and `DeviceManagement`
  - `PageErrorBoundary`
  - The Toaster stylesheet, progress bar styling and audit labels

### Security limitations (known and accepted for now)

- **Restoring an old database together with an old agent journal can permit replay.** The generation is stored only in the database. Operators must start recovery after any restore. There is no external recovery anchor.
- **Revoking a key on the server** stops new signatures and moves tasks leased under that key to review. Agents keep trusting the public key until `Management:TrustedSigningKeys` is changed on each computer. Tasks already signed remain bounded by device, generation and a 1-hour expiry.
- **Revoked and retired private-key files stay on disk** until an operator deletes them; the UI says so.
- **Extracted metadata is self-reported by the file.** There is no malware scanning or Authenticode verification yet, so no installer can be approved or deployed.
- **The CSP still blocks two runtime style injections**, and both are harmless:
  - Sonner's own injection. Its styles are now bundled, so the block has no effect.
  - Radix's scroll lock when a modal opens. The only effect is that the background page can scroll behind a dialog. A proper fix needs CSP nonces; the policy must not be loosened.
- **The agent's journal directory gets Windows ACLs only on Windows.** Linux is a development host only, not a supported agent platform.

### Awaiting Windows verification (not done; no Windows VM in this environment)

- The Refresh inventory handler on a real Windows agent. On Linux it can only report `InventoryIncomplete`.
- `ManagementWorker` running inside the Windows service under LocalSystem and under the virtual account.
- Journal ACLs, durability across power loss, and service restart reconciliation.
- DPAPI tests (skipped on Linux).
- Every suggested silent switch and detection rule. None has been executed; each must be confirmed on an isolated Windows test VM before any approval workflow uses it.

### Genuine blockers

- **No Windows test VM** is available here. This blocks the Windows verification items above and any work on installation, restart or shutdown.
- **No ClamAV or Authenticode tooling** is installed locally. Malware scanning and signature verification can be designed and tested against fakes, but approval cannot be enabled without them.
- **Deploying to the production server** needs Matthew's explicit approval: new migrations, `bwrap` and `7z` on the host, the catalog and key directories, and the dispatch setting. Nothing here has touched production.

### Exact next steps

1. Review and commit this work in focused pull requests (catalog intelligence, management pipeline, dashboard fixes, agent coordinator fix), after running gitleaks.
2. On an isolated Windows VM pointed at a test server:
   - run `dotnet test` in `agent` and confirm the DPAPI tests execute;
   - install the agent;
   - enable `Management` with the test key's public key;
   - send Refresh inventory and confirm `Succeeded`;
   - restart the service during a task and confirm the task is reported as `Interrupted` and not re-run.
3. Add Authenticode verification on the server, with fail-closed states and tests against the Git sample's real signature.
4. Add a ClamAV `clamd` INSTREAM client: fail-closed `ScannerUnavailable`, bounded and timed out, tested with the EICAR string.
5. Only then design the approval workflow, gated on a clean scan, a valid signature and a recorded Windows test installation. Remote restart and shutdown stay unavailable until their own Windows verification passes.

## 11 December 2026: bounded installer analysis

- Added a persistent analysis state on quarantined artifacts and a hosted worker. The worker atomically claims queued items, retries stale read-only claims after ten minutes, verifies the stored SHA-256, uses a 30-second deadline and reads bounded PE headers to extract x86, x64 or ARM64 machine architecture. Unknown or malformed headers stay unknown; artifacts remain quarantined and require review. A local migration adds analysis and security-status fields.
- The catalog UI polls and displays the actual analysis state, architecture with its `PE COFF machine` provenance, quarantine state and explicitly unavailable malware/signature checks. No scanner, signature verification, installer execution, approval or deployment is implemented.
- Downloaded the official Git for Windows `Git-2.56.1.2-64-bit.exe` to a temporary directory, not the repository. Its SHA-256 `4666c08263a3d9e2b2631cc27a4b4b4fac67ce9815470b8fe10219dc09bd8b1f` matches the [official release metadata](https://github.com/git-for-windows/git/releases/tag/v2.56.1.windows.2). A focused integration test uploaded the real file through the API and detected x64 from its PE header; the artifact stayed quarantined. Product name, version, publisher, installer technology and signature are not yet extracted by LabMonitor, so the requested Git metadata milestone is incomplete.
- Agent suite passed 287 tests with four Windows-only skips. Full server suite passed 66 tests with the real Git sample supplied, including the real-file upload; after a final storage-configuration guard, focused catalog tests passed 9 tests. Dashboard typecheck, lint, 66 tests and production build passed; jsdom still emits the canvas warning. Chromium's Snap launcher failed due to its namespace/home configuration. Local Chrome rendered the sign-in page, but an attempted catalog smoke test using mocked APIs did not render, so the application catalog flow remains unverified in a real browser.
- Management pipeline and privileged execution are unchanged and incomplete. No task execution, deployment or production interaction occurred.

## 11 December 2026: quarantined installer catalog slice

- Added a separate software-manager upload permission, paginated authenticated quarantine listing, raw streaming upload API and dashboard upload/list interface with browser upload progress. Upload is disabled until a private Linux directory outside the web root is explicitly configured via `LabMonitor:CatalogDirectory`. File and quota limits are configurable. Generated filenames, restrictive permissions, symlink checks, SHA-256, declared-size enforcement and a database advisory lock provide initial storage safeguards. Upload and its audit event are saved together; files are never executed.
- Added the local `CatalogArtifacts` migration. Artifacts remain quarantined: approval, download, deployment, scanning, package versions, search, metadata extraction, installer identification beyond basic container signatures and digital signature checks are not implemented. EXE/MSI/MSIX signatures are explicitly labelled candidates; they do not prove the file is a valid installer. No Git installer has been tested, and the Git milestones remain incomplete.
- Management administrator bootstrap now has a passing separate-process integration test. The requested end-to-end management task and key lifecycle are still unimplemented; execution remains disabled.
- Full server regression passed 58 tests; the separate-process bootstrap and quarantine tests also passed in a focused run. Agent tests passed 287 with four Windows-only skips. Dashboard typecheck, lint, 66 tests and production build passed (with the existing jsdom canvas warning); the catalog interface has not yet been tested in a real browser.

## 11 December 2026: explicit recovery preparation

- Added a persisted management generation and an authorized, audited recovery-start endpoint. Starting recovery cancels queued work and marks leased/running work `NeedsReview` in the same transaction. Status reports that recovery is required and execution is disabled; no reactivation endpoint exists.
- Added the `ManagementRecovery` migration, local only. This is a partial recovery mechanism: task envelopes and devices do not yet carry the generation, credentials and signing keys are not rotated by it, and there is no reconciliation/reactivation workflow. A restored old database cannot be trusted to detect its own rollback.
- Added a Settings page using the real management role and recovery APIs, including confirmation for recovery and role revocation. These controls require a management administrator; execution remains disabled.
- Complete server suite passed 57 tests, including role provisioning and recovery; the four management authorization tests passed again after adding the denied-recovery assertion. Agent suite passed 287 tests with four Windows-only skips; dashboard typecheck, lint, 65 tests and production build passed with the existing jsdom canvas warning. The bootstrap command's real process invocation and Windows behavior are not yet independently integration-tested.

## 11 December 2026: management role provisioning

- Added an explicit, local-only `--bootstrap-management-admin <username>` command. It requires an existing dashboard user and initialized schema, refuses to run while a management administrator exists, writes an audit event and does not enable execution or apply migrations.
- Added backend-authorized and audited management role listing, grant and revoke endpoints. Role changes use a PostgreSQL transaction and advisory lock, recheck the acting user's administrator role under that lock and refuse removal of the final management administrator. Existing account deletion refuses to delete an account with management roles until those roles are revoked.
- The command has not been run against production. Authorization and audit integration tests passed. Task execution, task creation, polling, key management and recovery remain incomplete and disabled.

## 11 December 2026: management authorization boundary

- Added separate persisted management role grants and server-side permission policies. Existing dashboard administrators receive no management grant automatically. Unknown roles and permissions deny access; grants are read on each request so removing a grant takes effect without waiting for cookie expiry.
- Added authenticated, permission-protected status and bounded task-list endpoints plus queued-task cancellation. Cancellation and its audit event are committed together. There is no task creation or execution endpoint and management remains disabled.
- Hardened the isolated agent admission gate so callers must choose from an explicitly trusted key set; the direct single-key admission overload is no longer public. Key provisioning and revocation remain unintegrated.
- Added the `ManagementRoleGrants` migration; it has not been applied to production. There is no grant-provisioning or role-management API yet, so management access is intentionally unavailable without direct test-only database setup.
- Agent tests: 287 passed, 4 Windows-only tests skipped. Dashboard checks: 64 tests passed, typecheck and lint passed; jsdom reported a canvas warning. The full server suite passed 55 tests; the separate queue integration run also passed all three tests, including the added cancellation-versus-lease race check.
- **Security gates not met:** signing key provisioning and revocation, polling and lease integration, replay/journal restoration reconciliation, device capability reporting, task creation and results, full audit coverage, and real Windows testing remain incomplete. In particular, simultaneous restoration of an old database and old journal cannot be detected with the current system; no execution path may be enabled until a trusted external recovery anchor or authenticated fail-closed recovery procedure is implemented.

## 11 December 2026: durable agent admission groundwork

- Added a create-only, per-task execution journal with disk flushing. Concurrent duplicate admissions and incomplete records fail closed; records persist across journal instances. The journal is not wired to an executor or poller, and is not a complete replay defense until verified signatures, durable storage provisioning, restoration and retention are integrated.
- Docker's current Desktop context and server respond to non-destructive version and info checks. The full server integration suite has been restarted; its result will be recorded separately.
- Management actions remain unavailable and disabled. No production devices were contacted.
- Added a PostgreSQL task table and isolated queue transition service with device-bound atomic leases, acknowledgements, queued cancellation/expiry and conservative review of abandoned leases. A migration is included; no task API, signed payload integration, permissions or dispatch are enabled. Tests are in progress.
- Connected the verifier to journal admission as isolated core code; signature validation and device binding happen before durable first admission. This is not wired to any worker and does not authorize execution by itself.
- Added an isolated P-256 trusted public-key set with fingerprint identifiers and overlapping keys for rotation, plus a server-side fixed-order envelope signer. A cross-component test verifies server-signed raw bytes with the agent verifier and rejects tampering and the wrong device. Keys are not provisioned by configuration; secure distribution, revocation and integration with dispatch remain unimplemented.
- Agent suite: 287 passed and 4 Windows-only tests skipped, including signature/admission, journal and trust-set tests. No Windows tests were run.
- The complete server suite passed: 53 tests, including the three queue integration tests and two cross-component signing tests. Docker was reached through the local engine socket; no existing containers or volumes were removed.
- The task-to-device foreign key currently restricts device deletion if task records exist. Define archival and audit retention behavior before exposing task creation; no current API creates records.

## 11 December 2026: audit and initial foundation

- **Partially implemented:** inspected dashboard, server, device authentication and Windows agent architecture; created the phase plan, architecture, security, deployment and testing documents.
- **Partially implemented:** isolated agent-side typed task envelope and ECDSA signature verification over exact payload bytes, including device binding, expiration, bounded lifetime and payload size, unknown fields/types and duplicate-property rejection. This code is not connected to polling or execution and cannot run remote actions.
- **Planned:** persistent queue, transactional leases, agent journal, replay prevention, capability reporting, authorization, audit expansion, key provisioning/rotation, task handlers, software catalog and all later phases.
- **Database migrations:** none for this work. **API endpoints and frontend routes:** none. Existing monitoring API and old agents are unchanged.
- **Windows execution testing:** not performed; no remote actions or installers were run. Before any deployment, perform the dedicated-VM checks in testing-strategy.md and the agent's existing Windows test documentation.
- **Verification:** agent test suite passed on Linux: 282 passed, 4 Windows-only DPAPI tests skipped. Dashboard typecheck, lint and 64 tests passed; jsdom emitted a canvas implementation warning. No real Windows execution tests were performed.
- **Server regression tests:** started but did not complete; Docker did not respond to `docker info`, so the test session was canceled. Rerun the server suite once Docker is available.
- **Outstanding risks:** a valid signature alone does not prevent replay or grant authorization; trusted key lifecycle, clock skew handling and durable local journaling remain unresolved. Existing administrator authentication is not granular RBAC. The LocalSystem default means an execution flaw could compromise an endpoint.
- **Next:** implement and test the remaining phase 2 security controls and durable task lifecycle before exposing a management endpoint or advancing to phase 3.
