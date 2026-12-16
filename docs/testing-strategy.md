# Testing strategy

Run agent tests from `agent` with `dotnet test --no-restore`; they include cross-platform unit tests and Windows-only tests that are skipped on other systems. Run server tests from `web/server` with `dotnet test --no-restore`; integration tests use PostgreSQL test containers and require Docker. Run `npm run check` in `web/dashboard` for frontend checks. Record actual results in implementation-progress.md.

Foundation tests must cover signatures, malformed payloads, device binding, expiry, unknown task types, replay, duplicate delivery, lease races, offline reconciliation, authorization and audit redaction. Migration tests must apply changes to an existing monitoring database. Test old agents against new servers and old monitoring behavior after changes.

Windows-only integration must use an isolated test VM and test server, never production computers. Verify service identity and ACLs, protected credentials, trusted and untrusted TLS, service restart and local journal recovery, task replay, key rotation, and each explicitly supported action. Snapshot the VM before testing power or installer actions. Record operating-system version, agent build, evidence and outcome. Unit and mocked tests do not prove real Windows execution or installer compatibility.

For the current isolated foundation, on a disposable Windows VM with the .NET 10 SDK and repository checkout: open PowerShell, run `Set-Location <checkout>\agent`, then `dotnet test`. Confirm the DPAPI tests are executed rather than skipped and the signature, journal and trusted-key tests pass. If testing an installed agent on that VM, inspect `Get-CimInstance Win32_Service -Filter "Name='LabMonitorAgent'" | Select-Object Name,StartName,State` and `icacls "$env:ProgramData\LabMonitor"`; compare the account and ACLs with `agent/docs/security.md`. Then validate one management action end to end. Run a test server with `LabMonitor__ManagementDispatchEnabled=true` and a key from `--create-management-signing-key`. Configure the agent with:
- `Management:Enabled=true`;
- that key's public key in `Management:TrustedSigningKeys`;
- `Management:AllowedTaskTypes` set to `RefreshInventory`.

Activate the key and then management in the dashboard, and send Refresh inventory from the computer's page. Expect `Succeeded` and new inventory. Repeat while restarting the service mid-task, and expect `Interrupted` with no second run. Do not point the VM at a production server.

To include the real installer samples in server integration tests, set `LABMONITOR_TEST_INSTALLER`, `LABMONITOR_TEST_SECOND_INSTALLER` and `LABMONITOR_TEST_MSI_INSTALLER` to downloaded files kept outside the repository. Those tests skip when the variables are unset. Browser verification uses an isolated local Postgres container and the published server; it never uses mocked APIs or bypasses authentication.
