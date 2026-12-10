#Requires -RunAsAdministrator
# Run on the enrolled pilot PC in elevated Windows PowerShell.
$ErrorActionPreference = 'Stop'
$path = Join-Path $env:ProgramData 'LabMonitor\config\agent.json'
$config = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
if (-not $config.Agent.ServerUrl) { throw 'Expected an existing enrolled agent configuration.' }
if ($config.Agent.SoftwareInventoryInterval -eq '00:15:00') { Write-Host 'Already configured for 15 minutes.'; return }
$config.Agent | Add-Member -Force -NotePropertyName SoftwareInventoryInterval -NotePropertyValue '00:15:00'
$temp = "$path.$([Guid]::NewGuid()).tmp"
$backup = "$path.before-pilot-$([Guid]::NewGuid())"
[IO.File]::WriteAllText($temp, ($config | ConvertTo-Json -Depth 20), (New-Object Text.UTF8Encoding($false)))
[IO.File]::Replace($temp, $path, $backup)
Write-Host "Prior configuration saved at $backup. Restore that file and restart LabMonitorAgent to undo."
Restart-Service LabMonitorAgent
Get-Service LabMonitorAgent
