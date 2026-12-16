# LabMonitor v1.0 release readiness

Status: **not ready**. This is a working checklist, not approval to deploy.

Latest local evidence: an isolated PostgreSQL `pg_dump`/`pg_restore` with a separately running local anchor detected a recovery-state mismatch; audited recovery restored two revocations, including a key that was active in the restored database. A simulated anchor-first interruption was also reconciled with management still blocked. This does not validate end-to-end receipts, production storage independence or successful management reactivation. Headless Chrome authenticated through a temporary test script and rendered Overview against an isolated server and database; this is not a complete browser or accessibility review. The latest full server suite has 122 passes and 17 failures at the deliberately closed management gate. Agent tests last passed 361 with four Windows-only skips; dashboard checks last passed 93 tests. See `DEVELOPMENT-STATUS.md` for test scope and remaining work.

## Blocking items

- Implement and verify the independently protected recovery anchor and server-signed, device-bound receipts described in `recovery-receipts-design.md`. Unverified agent counters are now contained to that device, but the server has no trustworthy automatic fleet-wide database-rollback detection. Do not enable management while this gate is open.
- Complete the security review, including task authorization, signing-key lifecycle, restored state and journal replay, installer download and execution, and deployment limits. Independent review and documented findings remain outstanding.
- Run `windows-validation-checklist.md` on isolated Windows VMs. DPAPI, Windows service persistence, process-tree cancellation, power actions and real installation behavior have not been verified in this session.
- Complete frontend/backend integration, accessibility and responsive browser checks against representative real API states. Automated component tests do not establish complete browser integration or accessibility.
- Reconcile `architecture.md`, `security-model.md`, operational instructions and historical progress notes with current code. Identify unsupported or incomplete phases rather than presenting planned capabilities as shipped.

## Deployment and recovery preparation

Review `deploy/production/DEPLOY.md`, `backup.sh`, `update.sh` and `rollback.sh` against the exact release artifacts and schema. Exercise backup, restore, database migration and rollback on a disposable environment, including failure and restart scenarios. Verify protected off-host backups, restore integrity, key custody, retention, monitoring, administrator access and the independently anchored recovery procedure. A database restore cannot be made safe merely by restoring the database and the agent journals together. No script or production migration has been run as part of this preparation.

Document the tested artifact hashes, software dependencies, execution settings, compatibility matrix, health checks, responsible operators, maintenance window and rollback decision before requesting production authorization. Remote management remains off by default. Record unresolved risks and obtain the institution's explicit authorization before deployment or real management operations.
