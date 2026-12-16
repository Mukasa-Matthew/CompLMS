# Isolated staging and Windows test procedure

Status: prepared, not executed on Windows. Use only a disposable VM or explicitly designated test computer and an isolated staging server. The current recovery and receipt security work is incomplete, so this procedure is **monitoring-only**; do not enable management or run deployment, restart or shutdown tasks.

## Before installation

1. Confirm the staging URL and that it is not the university's existing server. Verify the test computer can reach it over HTTPS and that the certificate is valid for that hostname. Install only a staging CA certificate whose fingerprint has been verified independently. Never bypass certificate checks or copy a private key to a client.
2. Sign in to the staging dashboard and create a short-lived, limited-use enrollment code in Settings. Treat the code as a secret. Check that the server's management-dispatch setting is disabled and the dashboard reports management blocked.
3. Copy the self-contained Windows agent package to the isolated VM. Open PowerShell **as Administrator**, change into the extracted folder and run the following with the actual staging URL and code. Enter the code privately; do not paste it into chat or keep it in shell history.

```powershell
$code = Read-Host 'Staging enrollment code'
.\install-service.ps1 -SourcePath $PWD.Path -ServerUrl 'https://STAGING-HOST:PORT/' -EnrollmentCode $code
Remove-Variable code
Get-Service LabMonitorAgent
Get-Content C:\ProgramData\LabMonitor\logs\agent-*.log -Tail 60
```

The install script registers the `LabMonitorAgent` service, creates `C:\ProgramData\LabMonitor` with restricted ACLs and stores the enrollment code with DPAPI. It can upgrade an existing service and reset data-directory permissions: use a dedicated test VM and inspect any existing installation first. The agent requires normal Windows certificate validation; the server URL must be HTTPS except for a localhost-only development case.

## Test record

Record the date, VM snapshot, server and agent build hashes, test operator, actual result and pass/fail for each row. Do not place passwords, enrollment codes, device credentials or full sensitive inventory in this record.

| Test | Expected result | Actual / pass-fail |
| --- | --- | --- |
| Administrator login | Staging account signs in and can sign out | Not run |
| Dashboard availability | Overview loads without errors using staging data | Not run |
| Agent installation | Service installs and starts on the isolated VM | Not run |
| Enrollment | New VM appears once in staging; code is consumed as configured | Not run |
| Online/offline | Status reflects service/network loss and return after configured timeouts | Not run |
| Hardware inventory | Expected hardware appears after initial inventory | Not run |
| Software inventory | Expected installed applications appear | Not run |
| CPU, RAM and disk | Recent readings appear with plausible units | Not run |
| Telemetry updates | Subsequent samples arrive at the configured interval | Not run |
| Network interruption | Agent queues data and resumes after connectivity returns | Not run |
| Service restart | Service starts and reporting resumes | Not run |
| VM reboot | Agent starts automatically and reconnects | Not run |
| Recovery anchor | Staging status reflects actual connection; management remains blocked | Not run |
| Security and audit | Staging actions are recorded without secrets in logs | Not run |
| Software catalog | Quarantine/validation results reflect configured scanner and sample | Not run |
| Software deployment | **Blocked until management security gates and Windows validation pass** | Not run |
| Remote restart/shutdown | **Blocked until gates pass and isolated test machine is explicitly authorized** | Not run |
| Database backup and recovery | Operator verifies an isolated staging backup and restore | Not run |

For service status and reconnection, use `Get-Service LabMonitorAgent`, `Restart-Service LabMonitorAgent`, and inspect `C:\ProgramData\LabMonitor\state\agent-status.json` and the logs. Reboot only the designated VM after the operator confirms the test environment.

To uninstall from the test VM, run elevated PowerShell from the extracted folder: ` .\uninstall-service.ps1`. By default this retains agent data. Do not use `-RemoveData` unless deletion of that VM's LabMonitor data is explicitly authorized. For TLS failures, verify the staging URL, certificate hostname, validity, Windows trust chain and clock. For enrollment failures, check code validity and staging server logs without exposing credentials.
