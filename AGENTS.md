# LabMonitor project instructions

- Preserve existing staged, unstaged and untracked work; inspect Git status and relevant diffs before editing. Never reset, clean, force-push, deploy or apply production migrations without explicit authorization.
- Read `docs/DEVELOPMENT-STATUS.md`, `docs/implementation-plan.md` and `docs/security-model.md` before security-sensitive work. Reconcile status notes with the actual code and tests.
- The Windows agent, ASP.NET Core server and React dashboard are in `agent`, `web/server` and `web/dashboard`. The agent and server each select the .NET 10 SDK in their own `global.json`.
- Preserve device authentication, task signatures, target and lease checks, replay and recovery protections, authorization, quarantine and audit. Do not introduce arbitrary command execution or test disruptive actions on production computers.
- Remote management is disabled by default; do not claim Windows-specific operations, installation, signature verification or malware scanning are verified without appropriate evidence.
- Treat self-reported agent recovery anchors as untrusted. The experimental `recovery-anchor`, client, key-state commitment, revocation-preserving transitions, audited recovery-start and local protocol-4 receipt exchange code exist; full activation, restore/reactivation and end-to-end verification remain unfinished. The explicit management blocker must remain until the full protocol in `docs/recovery-receipts-design.md` is integrated and verified; never silently reset counters or anchors.
- Use disposable test databases. Server integration tests use Testcontainers and Docker; do not stop or remove unrelated services or containers.
- Run relevant tests from their project directories. Build the dashboard into a temporary output directory when preserving the tracked server `wwwroot` matters.
- Record test results, limitations and the next task in `docs/DEVELOPMENT-STATUS.md`. Keep secrets and generated installer binaries out of the repository and logs.
