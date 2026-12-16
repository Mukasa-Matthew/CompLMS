# LabMonitor architecture and current audit

This document describes the repository as inspected on 11 December 2026. It distinguishes existing monitoring from proposed management features.

## Existing system

- `web/dashboard` is a React, TypeScript and Vite application. Its existing component dependencies include Material UI, Radix and icon libraries. The server serves the built dashboard.
- `web/server/src/LabMonitor.Server` is an ASP.NET Core application using EF Core and PostgreSQL. It provides dashboard APIs and agent enrollment, inventory, heartbeat and telemetry APIs. Background services handle retention and fleet availability snapshots. Database initialization applies EF migrations at startup.
- `agent` contains the Windows service and separate core and infrastructure projects. Workers collect inventory and telemetry, and an outbound dispatcher uses a persistent file outbox for reports. Software inventory uses uninstall registry keys rather than `Win32_Product`.
- Enrollment issues a per-device bearer credential; the server stores its SHA-256 hash. The Windows agent protects its credential with user-scope DPAPI. Existing device blocking and administrator-approved re-enrollment provide controls for lost credentials. HTTPS uses normal platform certificate validation.
- Dashboard authentication uses secure, HttpOnly, SameSite Strict cookies, a security stamp and an anti-CSRF request header for mutations. Existing users are administrators; this is not granular role-based access control.
- The service installer defaults to LocalSystem and supports a virtual account with reduced inventory visibility. Agent state is protected by Windows ACLs. LocalSystem can administer the entire endpoint, so remote execution greatly increases the consequences of compromise.
- `deploy/production` contains Linux deployment, update, backup and rollback procedures. Agent service installation and test scripts are under `agent/deploy`. `agent/docs/updater-design.md` describes updater design; it must not be treated as proof of a complete signed updater.

## Management architecture to build

Dashboard → authorized API → transactional PostgreSQL task queue and audit events → authenticated outbound agent polling → signed, device-bound task → durable local journal and allowlisted handler → verified result and reconciliation. Old agents continue to report monitoring data and receive no management work.

This pipeline is implemented for one harmless task type, `RefreshInventory`, and has been demonstrated end to end against a local server (see implementation-progress.md).

- **Server.** `Management/ManagementDispatch.cs` creates tasks under a shared advisory lock and binds each to the active generation. It leases them to the polling device and signs them with the active key from `ManagementKeyStore`. It records acknowledgement, progress and results with conditional updates. `ManagementAgentEndpoints.cs` exposes `/api/v1/agents/management/poll` and `tasks/{id}/ack|progress|result` behind device authentication.
- **Agent.** `ManagementWorker` calls `ManagementTaskProcessor` on a clamped interval. The processor first reconciles unreported journal entries, then polls, verifies the envelope against `Management:TrustedSigningKeys`, admits it to the create-only journal and checks `AllowedTaskTypes`. Only then does it acknowledge, run the allowlisted handler and report the result.
- **Dashboard.** Settings → Management access shows status and blockers, activation and recovery, signing keys and task history. Each computer's page has a "Refresh inventory" action and its task list.

The installer catalog is described in `software-deployment.md`. Code for privileged operations and software deployment exists, but management is currently blocked pending independent recovery-anchor and receipt integration. Privileged operations additionally require explicit server and agent configuration and isolated Windows verification; do not infer production readiness from their presence in the source.
