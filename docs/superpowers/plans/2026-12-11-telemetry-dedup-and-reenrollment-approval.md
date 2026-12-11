# Telemetry De-duplication and Re-enrollment Approval Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Stop the server storing the same performance sample twice, stop anyone with an enrollment code from taking over an existing computer's identity, and make server updates a repeatable, reversible script.

**Architecture:** All changes are in `web/server` (ASP.NET Core + EF Core + PostgreSQL), `web/dashboard` (React, compiled into the server's `wwwroot`) and `deploy/production`. The Windows agent is **not** changed, so no lab PC has to be reinstalled. Database changes are additive and nullable, so the previous server build still runs against the new schema (rollback without restoring the database).

**Tech Stack:** .NET 10, ASP.NET Core minimal APIs, EF Core + Npgsql, xUnit v3 + Testcontainers (PostgreSQL), React 19 + Vite + TypeScript, bash/systemd.

**Spec:** the 2026-12-11 project analysis (issues 1 and 3), restated as decisions D1–D5 below.

## How changes reach the live system

| Part | How it is deployed | Affected by this plan |
|---|---|---|
| Server + dashboard | One self-contained Linux bundle. The dashboard is built into `web/server/src/LabMonitor.Server/wwwroot` (committed). Copied to `systems@196.43.140.132`; Matthew runs the sudo steps. EF migrations run automatically at service start (`DatabaseInitializer` → `MigrateAsync`). | Yes |
| Windows agent | Reinstalled on every lab PC by hand (no auto-updater). | **No** |
| Caddy, firewall, PostgreSQL server, Qio-Queue | Shared host. | **No** — only `labmonitor.service` is stopped/started |

Flow per change: PR → review → merge to `main` → build bundle locally → `scp` to server → `sudo bash update.sh` (Task 6) → verification (Task 7). Rollback: `sudo bash rollback.sh <backup-dir>`.

## Design decisions

- **D1 — de-duplication key is the device's own timestamp.** New nullable column `telemetry_samples.device_timestamp` (`DateTimeOffset?`) holding `sample.TimestampUtc` exactly as sent. Unique index `(device_id, device_timestamp)`. The stored `Timestamp` (server clock, skew-corrected) is unchanged. Reason: the skew correction can change between retries, so a server-clock key would let retried samples through.
- **D2 — the migration cleans existing data.** Before creating the index it deletes rows duplicated on `(device_id, timestamp)`, keeping the lowest `id`. Existing rows keep `device_timestamp = NULL` (review finding: rewriting every row could outlast the startup migration on a large table); migrations run with a 15-minute command timeout.
- **D3 — a telemetry report is never answered 409 because of its samples.** 409 stays only for a repeated `ReportId`. Samples already stored, or repeated inside one report, are skipped; the report is stored with 200. If a concurrent upload causes a unique violation, the change tracker is cleared and the request is retried once.
- **D4 — re-enrolling an existing computer needs admin approval.** An enroll request whose `InstallationId` already exists (and is not blocked) is recorded as a request (time, IP, hostname) and answered **403**; the existing credential keeps working. The agent keeps its data and retries (backoff ≤ 10 min). An admin clicks **Approve** → approval valid **24 h**; the next attempt receives a new credential and the approval is consumed. For an approved re-enrollment the code must exist and not be revoked; its expiry is ignored (the PC still holds its original code). New computers and disk-image clones (new `InstallationId`) enroll exactly as today.
- **D5 — codes get an optional use limit and a shorter default expiry.** `MaxUses` (1–10000, null = unlimited) counts **new computers only**. Dashboard expiry choice 7 / 30 / 365 days, default 7. API validation for `ExpiresInDays` is unchanged.

## Global Constraints

- `TreatWarningsAsErrors` stays on; build must report 0 warnings.
- No changes under `agent/`.
- New columns nullable or with defaults, so the previous server build works on the new schema.
- No changes to Caddy, ufw, PostgreSQL configuration or any Qio-Queue resource.
- Only new package allowed: `Microsoft.Extensions.TimeProvider.Testing` in the server test project.
- One PR per group below, from a branch off `main`; conventional commit messages ending with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`; `/verify` (gitleaks + tests) before every commit.
- Migrations generated with `dotnet ef` (`dotnet tool install --global dotnet-ef --version 10.0.*` if missing), run from `web/server`.
- Server tests: `cd web/server && dotnet test --solution LabMonitor.Server.slnx` (needs Docker for Testcontainers).

## Review Focus

1. **Agent clock wrong by more than 2 minutes, skew re-measured between retries** → retried samples still stored once (test in Task 1).
2. **Two overlapping uploads at the same time** → union of samples stored, neither answered 409 (test in Task 1).
3. **Rollback to the previous server build after migration** → inserting telemetry without `device_timestamp` still succeeds (test in Task 1).
4. **A PC waiting for approval with nobody noticing** → devices list shows the pending request (test in Task 3, badge in Task 5).
5. **A pending PC retrying every few minutes** → one audit event per request, not one per retry (test in Task 3).

---

## PR 1 — `fix/telemetry-dedup`: "fix(server): store each telemetry sample once"

### Task 1: Server stores each telemetry sample once

**Files:**
- Create: `web/server/tests/LabMonitor.Server.Tests/TestSupport/LabMonitorTestServer.cs`
- Create: `web/server/tests/LabMonitor.Server.Tests/TelemetryDeduplicationTests.cs`
- Modify: `web/server/tests/LabMonitor.Server.Tests/ServerTests.cs` (use the helper; move `TestConnectionFilter` into it)
- Modify: `web/server/src/LabMonitor.Server/Data/Entities.cs` (`TelemetrySample`)
- Modify: `web/server/src/LabMonitor.Server/Data/ServerDbContext.cs:60`
- Create: migration `TelemetryDeviceTimestamp` (+ updated `ServerDbContextModelSnapshot.cs`)
- Modify: `web/server/src/LabMonitor.Server/Agents/AgentEndpoints.cs:287-375`
- Add: `docs/superpowers/plans/2026-12-11-telemetry-dedup-and-reenrollment-approval.md` (this plan)

**Interfaces:**
- Produces (test helper, used by Tasks 3–4):
  - `sealed class LabMonitorTestServer : IAsyncDisposable` with `static Task<LabMonitorTestServer> StartAsync(Action<IServiceCollection>? services = null, CancellationToken ct = default)`; starts `postgres:17-alpine`, Development environment, bootstrap admin with a random password, login rate limit 1000.
  - `HttpClient Admin` — signed in, `X-LabMonitor-Request: 1`, base `https://localhost`.
  - `Task<string> CreateCodeAsync(string label = "Test lab", int? expiresInDays = 1, int? maxUses = null)` → the plain code.
  - `Task<HttpResponseMessage> EnrollAsync(string code, Guid installationId, Guid? previousInstallationId = null, string hostname = "test-pc")`
  - `HttpClient DeviceClient(string credential)`
  - `Task<T> WithDbAsync<T>(Func<ServerDbContext, Task<T>> query)`
  - `Task MigrateToAsync(string migration)` — `IMigrator.MigrateAsync(migration)` on a fresh scope.
- Produces (entity): `TelemetrySample.DeviceTimestamp : DateTimeOffset?`, column `device_timestamp`, unique index `IX_telemetry_samples_device_id_device_timestamp`.

- [ ] **Step 1: Create branch** — `git switch -c fix/telemetry-dedup main`

- [ ] **Step 2: Extract `LabMonitorTestServer`** from the setup in `ServerTests.cs` and switch both existing tests to it. Run the server tests: 2 passed.

- [ ] **Step 3: Write the failing tests** in `TelemetryDeduplicationTests.cs`. Samples are `{ timestampUtc, cpuPercent = 10, uptimeSeconds = 1 }`; times `t1 = now-3min`, `t2 = now-2min`, `t3 = now-1min`.
  - `Retried_samples_with_a_new_report_id_are_stored_once`: post report A (`t1,t2`) → 200; post report B (new id, `t1,t2,t3`) → 200; telemetry rows for the device = 3.
  - `Repeated_report_id_is_still_a_conflict`: post A twice → 200 then 409; rows = 2.
  - `Samples_repeated_inside_one_report_are_stored_once`: one report `t1,t1,t2` → 200; rows = 2.
  - `Report_with_only_known_samples_is_accepted`: A (`t1`), then B (new id, `t1`) → 200 (not 409); rows = 1; `processed_reports` contains B's id.
  - `Retries_are_deduplicated_when_clock_skew_changes` (Review Focus 1): heartbeat with `timestampUtc = now+10min` → post A (`t1`); heartbeat with `timestampUtc = now+11min` → post B (new id, `t1`); rows = 1.
  - `Concurrent_overlapping_reports_store_the_union` (Review Focus 2): `Task.WhenAll` of A (`t1,t2`) and B (`t2,t3`) → both 200; rows = 3.
  - `Migration_removes_duplicates_and_keeps_old_inserts_working` (Review Focus 3): `MigrateToAsync("20261210130442_GroupScanSettings")`; insert one device row and three telemetry rows with the same `(device_id, timestamp)` by SQL; `MigrateToAsync` latest; rows = 1 and its `device_timestamp = timestamp`; then an SQL insert **without** `device_timestamp` succeeds.

- [ ] **Step 4: Run them** — `dotnet test --solution LabMonitor.Server.slnx` → the new tests fail (3 rows expected, more found; the migration test fails because the migration does not exist).

- [ ] **Step 5: Add `DeviceTimestamp`** to `TelemetrySample` and the unique index in `ServerDbContext`, then `dotnet ef migrations add TelemetryDeviceTimestamp --project src/LabMonitor.Server`. Edit `Up` so it runs, in order: `migrationBuilder.Sql` deleting duplicates on `(device_id, timestamp)` keeping `MIN(id)`; `AddColumn`; `migrationBuilder.Sql("UPDATE telemetry_samples SET device_timestamp = timestamp")`; `CreateIndex(unique)`. `Down` drops the index and the column. Table `telemetry_samples`, columns `id`, `device_id`, `timestamp`.

- [ ] **Step 6: Change `TelemetryAsync`** (D3): set `DeviceTimestamp = sample.TimestampUtc`; skip a sample whose `TimestampUtc` repeats earlier in the report or already exists — one query for the device's stored `DeviceTimestamp` values between the report's min and max. Move the sample-building and saving into `private static Task<IResult> StoreTelemetryAsync(...)`; on `DbUpdateException` where `IsUniqueViolation()` and the attempt is the first, call `db.ChangeTracker.Clear()`, reload the device, and run it once more. A repeated `ReportId` still returns 409 as today.

- [ ] **Step 7: Run all server tests** → all pass, build 0 warnings.

- [ ] **Step 8: Commit** (after `/verify`):
```bash
git add web/server docs/superpowers/plans
git commit -m "fix(server): store each telemetry sample once" # body: why, D1–D3, Co-Authored-By
```

- [ ] **Step 9: Push and open the PR** — `git push -u origin fix/telemetry-dedup`, then `gh pr create` with the PR template below.

---

## PR 2 — `feat/reenrollment-approval`: "feat(server): require admin approval to re-enroll an existing computer"

Branch from `main` after PR 1 is merged (it reuses `LabMonitorTestServer`).

### Task 2: Add a fake clock to the test helper

**Files:**
- Modify: `web/server/Directory.Packages.props`, `web/server/tests/LabMonitor.Server.Tests/LabMonitor.Server.Tests.csproj` (add `Microsoft.Extensions.TimeProvider.Testing`, version 10.10.0 as in `agent/Directory.Packages.props`)
- Modify: `web/server/tests/LabMonitor.Server.Tests/TestSupport/LabMonitorTestServer.cs`

**Interfaces:**
- Produces: `FakeTimeProvider Clock` on `LabMonitorTestServer`, registered as the app's `TimeProvider`, started at the real current time.

- [ ] **Step 1:** `git switch -c feat/reenrollment-approval main`
- [ ] **Step 2:** Register the `FakeTimeProvider` singleton in place of `TimeProvider.System`. Run all server tests → still pass. (Folded into Task 3's commit.)

### Task 3: Re-enrollment waits for admin approval

**Files:**
- Modify: `web/server/src/LabMonitor.Server/Data/Entities.cs` (`Device`)
- Create: migration `ReEnrollmentApproval`
- Modify: `web/server/src/LabMonitor.Server/Agents/AgentEndpoints.cs:85-171` (`EnrollAsync`)
- Modify: `web/server/src/LabMonitor.Server/Dashboard/DashboardEndpoints.cs` (route, `DeviceRow`, `ToRow`)
- Create: `web/server/tests/LabMonitor.Server.Tests/ReEnrollmentTests.cs`

**Interfaces:**
- Produces (entity, all nullable): `Device.ReEnrollmentRequestedAt : DateTimeOffset?`, `Device.ReEnrollmentRequestedFromIp : string?` (max 64), `Device.ReEnrollmentApprovedUntil : DateTimeOffset?`.
- Produces (API): `POST /api/ui/devices/{id:guid}/approve-reenrollment` → 204; 404 when the device does not exist; 409 `{ error }` when nothing is pending. Sets `ReEnrollmentApprovedUntil = now + 24h`, audit `device.re-enrollment-approved`.
- Produces (API): `DeviceRow` gains `ReEnrollmentRequestedAt` (JSON `reEnrollmentRequestedAt`), returned by `/api/ui/devices` and `/api/ui/devices/{id}`.
- Constant: `AgentEndpoints.ReEnrollmentApprovalWindow = TimeSpan.FromHours(24)`.

- [ ] **Step 1: Write the failing tests** in `ReEnrollmentTests.cs`:
  - `Reenrolling_an_existing_computer_waits_for_approval`: enroll X → 200 (credential C1); enroll X again → 403; heartbeat with C1 → 200; `/api/ui/devices` row for X has non-null `reEnrollmentRequestedAt` (Review Focus 4).
  - `Approved_reenrollment_issues_a_new_credential_once`: after a pending request, approve → 204; enroll X → 200 (C2); heartbeat with C1 → 401, with C2 → 200; enroll X again → 403; `reEnrollmentRequestedAt` cleared after success.
  - `Approval_expires_after_24_hours`: approve, `Clock.Advance(TimeSpan.FromHours(25))`, enroll X → 403.
  - `Approved_reenrollment_accepts_an_expired_code_but_not_a_revoked_one`: code with `expiresInDays = 1`; enroll; request; approve; advance 2 days; enroll → 200. Repeat with a revoked code → 401.
  - `Approve_without_pending_request_is_a_conflict` → 409; unknown id → 404.
  - `Clones_still_enroll_immediately`: enroll X; enroll Y with `previousInstallationId = X` → 200.
  - `Pending_retries_write_one_audit_event` (Review Focus 5): three enrolls of existing X → one `device.re-enrollment-requested` row in `audit_events`.
  - Existing blocked-device behaviour unchanged: block X, enroll X → 403 and no pending request recorded.

- [ ] **Step 2:** Run → new tests fail (second enroll returns 200 today).

- [ ] **Step 3:** Add the three columns and `dotnet ef migrations add ReEnrollmentApproval --project src/LabMonitor.Server`.

- [ ] **Step 4: Change `EnrollAsync`** for an existing, unblocked device:
  - Approval active (`ReEnrollmentApprovedUntil > now`): code must be found and not revoked (expiry ignored); issue the credential as today, clear all three columns, audit `device.re-enrolled`, `UseCount` unchanged.
  - Otherwise: code must be valid as today (else 401 as today); set `ReEnrollmentRequestedAt = now`, `ReEnrollmentRequestedFromIp = ip`; audit `device.re-enrollment-requested` (detail: hostname, IP) only when `ReEnrollmentRequestedAt` was null; log a warning; return 403. Credential untouched.

- [ ] **Step 5:** Add the approve route and `ReEnrollmentRequestedAt` to `DeviceRow`/`ToRow`.

- [ ] **Step 6:** Run all server tests → pass; 0 warnings.

- [ ] **Step 7: Commit** — `feat(server): require admin approval to re-enroll an existing computer`.

### Task 4: Enrollment codes can limit how many computers use them

**Files:**
- Modify: `web/server/src/LabMonitor.Server/Data/Entities.cs` (`EnrollmentCodeRecord`)
- Create: migration `EnrollmentCodeMaxUses`
- Modify: `web/server/src/LabMonitor.Server/Dashboard/AdminEndpoints.cs:39-91` (`CreateCodeRequest`, list, create)
- Modify: `web/server/src/LabMonitor.Server/Agents/AgentEndpoints.cs` (`EnrollAsync`, new-device branch)
- Modify: `web/server/tests/LabMonitor.Server.Tests/ReEnrollmentTests.cs` (or a new `EnrollmentCodeTests.cs`)

**Interfaces:**
- Produces: `EnrollmentCodeRecord.MaxUses : int?`; `CreateCodeRequest(string? Label, int? ExpiresInDays, int? MaxUses)`; code list items include `maxUses` and `useCount`; `active` is also false when `UseCount >= MaxUses`.

- [ ] **Step 1: Failing tests:**
  - `Code_stops_enrolling_new_computers_after_max_uses`: `maxUses = 2`; enroll 2 new installation ids → 200; a third → 401; list shows `useCount = 2`, `active = false`.
  - `Max_uses_does_not_block_approved_reenrollment`: `maxUses = 1`; enroll X; request; approve; enroll X → 200.
  - `Max_uses_outside_1_to_10000_is_rejected`: 0 and 10001 → 400.
- [ ] **Step 2:** Run → fail.
- [ ] **Step 3:** Add column + `dotnet ef migrations add EnrollmentCodeMaxUses`; validate 1–10000 (`"Number of computers must be between 1 and 10000."`); refuse a new device with 401 and log reason `"used up"` when `UseCount >= MaxUses`; `UseCount++` only for new devices.
- [ ] **Step 4:** Run all server tests → pass.
- [ ] **Step 5: Commit** — `feat(server): limit how many computers an enrollment code can enroll`.

### Task 5: Dashboard shows pending re-enrollments and the new code options

**Files:**
- Modify: `web/dashboard/src/api.ts` (`Device` row type: `reEnrollmentRequestedAt: string | null`; `EnrollmentCode`: `maxUses: number | null`, `useCount: number`)
- Modify: `web/dashboard/src/pages/DeviceDetail.tsx` (Administration panel)
- Modify: `web/dashboard/src/pages/Devices.tsx` (badge)
- Modify: `web/dashboard/src/pages/Settings.tsx:12` (code form)
- Modify: `web/server/src/LabMonitor.Server/wwwroot/**` (build output, committed)

- [ ] **Step 1: DeviceDetail** — when `reEnrollmentRequestedAt` is set, first row of the Administration panel: title "Re-registration requested", text "This computer asked for a new key on {formatted time}. Approve only if it was reinstalled or its key was lost.", button **Approve** → `api.post(\`devices/${id}/approve-reenrollment\`)` then reload.
- [ ] **Step 2: Devices** — a "Needs approval" badge next to the hostname when `reEnrollmentRequestedAt` is set, reusing the existing status badge styles.
- [ ] **Step 3: Settings** — expiry `<select>` 7 (default) / 30 / 365 days, and optional number input "Number of computers (leave empty for no limit)"; send `{ label, expiresInDays, maxUses }`; list shows "{useCount} / {maxUses ?? '∞'} used".
- [ ] **Step 4: Verify** — `cd web/dashboard && npm run build` → typecheck and build succeed, `wwwroot` updated. Run the server locally (`dotnet run` with a local PostgreSQL container) and check the three screens in a browser (playwright-cli screenshot); attach screenshots to the PR.
- [ ] **Step 5: Commit** — `feat(dashboard): approve re-enrollment and set code limits`. Push; `gh pr create` with the template.

---

## PR 3 — `chore/server-update-script`: "chore(deploy): add server update and rollback scripts"

Independent of PRs 1–2; can be opened in parallel.

### Task 6: Repeatable update and rollback

**Files:**
- Create: `deploy/production/update.sh`, `deploy/production/rollback.sh`
- Modify: `deploy/production/DEPLOY.md` ("Backup, update and rollback" section → use the scripts)

**`update.sh`** (run as root from the transferred bundle directory; `set -euo pipefail`, `umask 077`):
1. Require root, `./publish/LabMonitor.Server` executable, `./publish/wwwroot/index.html` non-empty, and an existing `/opt/labmonitor` (otherwise: "Use install.sh for a first installation").
2. `dir=/var/backups/labmonitor-update.$(date -u +%Y%m%dT%H%M%SZ)`; create mode 0700.
3. Record `curl -s -o /dev/null -w '%{http_code}' http://127.0.0.1/` (Qio-Queue site) into `$dir/port80-before.txt`.
4. `systemctl stop labmonitor`; run `/usr/local/sbin/labmonitor-backup`; record the newest `/var/backups/labmonitor/labmonitor-*.dump` path in `$dir/database-dump.txt`.
5. `cp -a /opt/labmonitor /etc/labmonitor /var/lib/labmonitor "$dir/"`.
6. Replace `/opt/labmonitor` with `./publish` exactly as `install.sh` does (`root:root`, `a+rX,go-w`).
7. `systemctl start labmonitor`; the same two health checks as `install.sh` (loopback 5080 with retries, and 6700 with `--cacert`).
8. Print the applied migrations (`__EFMigrationsHistory`), compare the port-80 status with step 3, and print `Rollback: sudo bash rollback.sh $dir`.
On any failure after step 4: print the rollback command and exit non-zero (no automatic rollback).

**`rollback.sh <backup-dir> [--restore-database]`**: require root and the directory; stop labmonitor; restore `/opt/labmonitor` and `/etc/labmonitor` from the directory; with `--restore-database`, `pg_restore --clean --if-exists --dbname=labmonitor` from the recorded dump as user `postgres`; start; same health checks. Without the flag the database is kept (safe because every migration in this plan is additive and nullable).

- [ ] **Step 1:** `git switch -c chore/server-update-script main`; write both scripts.
- [ ] **Step 2: Verify** — `bash -n` on both, and `docker run --rm -v "$PWD/deploy/production:/mnt:ro" koalaman/shellcheck:stable /mnt/update.sh /mnt/rollback.sh` → no findings.
- [ ] **Step 3:** Update `DEPLOY.md`.
- [ ] **Step 4: Commit, push, PR** — `chore(deploy): add server update and rollback scripts`.

---

## Task 7: Deploy (after the PRs are merged — Matthew runs every sudo step)

Target: **LabMonitor VPS 196.43.140.132 (live; shared with Qio-Queue).** Not the Contabo production VPS.

- [ ] **Step 0 (pre-check, read-only):** `sudo -u postgres psql -d labmonitor -c "SELECT count(*) FROM telemetry_samples"` and `df -h /var/lib/postgresql`. The migration deletes duplicate rows and builds one index; with millions of rows allow several minutes (`update.sh` waits up to 15) and keep free space above the table's size.
- [ ] **Step 1:** On `main`, build the bundle exactly as in `DEPLOY.md` "Prepare locally" and `scp` it.
- [ ] **Step 2:** Matthew: `cd ~/<bundle> && sudo bash update.sh`. Expected: both health checks pass; migrations `TelemetryDeviceTimestamp`, `ReEnrollmentApproval`, `EnrollmentCodeMaxUses` listed; port-80 status unchanged.
- [ ] **Step 3: Real-flow checks:**
  - Within 2 minutes every enrolled lab PC is "online" in the dashboard.
  - `sudo -u postgres psql -d labmonitor -c "SELECT device_id, device_timestamp, count(*) FROM telemetry_samples GROUP BY 1,2 HAVING count(*) > 1"` → 0 rows.
  - `sudo journalctl -u labmonitor --since '10 minutes ago'` → no errors.
  - Settings → create a 7-day code with limit 1 → shows "0 / 1 used"; revoke it.
- [ ] **Step 4:** If anything fails: `sudo bash rollback.sh <dir>` (add `--restore-database` only if the data itself is wrong).

---

## PR description template

```markdown
## Summary
<one or two sentences: what changes for the user>

## Why
<the problem, with how it shows up>

## Changes
- <server / database / dashboard / deploy bullets>

## Database
<migration name; additive + nullable; what it does to existing rows>

## Deployment
Server only — no lab PC needs reinstalling. Deploy with `deploy/production/update.sh`.

## Rollback
`sudo bash rollback.sh <backup-dir>`; the previous build runs on the new schema.

## Testing
- `dotnet test` (server): <N> passed
- <manual checks / screenshots>

🤖 Generated with [Claude Code](https://claude.com/claude-code)
```
