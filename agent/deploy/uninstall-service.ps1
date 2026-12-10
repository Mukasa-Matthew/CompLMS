#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Stops and removes the LabMonitor Agent Windows service.

.DESCRIPTION
    Removes the service registration and the program files. Agent data in
    C:\ProgramData\LabMonitor (identity, configuration, queue, logs) is kept unless
    -RemoveData is given, so a reinstall keeps the same Installation ID.

.PARAMETER RemoveData
    Also delete C:\ProgramData\LabMonitor. A later reinstall then gets a NEW Installation ID
    and any undelivered queued data is lost.

.EXAMPLE
    .\uninstall-service.ps1
.EXAMPLE
    .\uninstall-service.ps1 -RemoveData
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string] $InstallPath = (Join-Path $env:ProgramFiles 'LabMonitor\Agent'),
    [switch] $RemoveData
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$ServiceName = 'LabMonitorAgent'
$DataDir = Join-Path $env:ProgramData 'LabMonitor'

# The process can hold its files for a moment after the service reports Stopped.
function Remove-DirectoryWithRetry([string] $Path) {
    for ($attempt = 1; ; $attempt++) {
        try {
            Remove-Item -LiteralPath $Path -Recurse -Force
            return
        }
        catch {
            if ($attempt -ge 10) { throw }
            Start-Sleep -Seconds 1
        }
    }
}

$svc = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($svc) {
    if ($svc.Status -ne 'Stopped') {
        Write-Host "Stopping $ServiceName..."
        Stop-Service -Name $ServiceName -Force
        $svc.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
    }

    if ($PSCmdlet.ShouldProcess($ServiceName, 'Delete service')) {
        # Windows PowerShell 5.1 turns native stderr output into a terminating error under 'Stop'.
        $ErrorActionPreference = 'Continue'
        $output = & sc.exe delete $ServiceName 2>&1 | Out-String
        $ErrorActionPreference = 'Stop'
        if ($LASTEXITCODE -ne 0) { throw "sc.exe delete failed (exit $LASTEXITCODE): $output" }

        # Deletion completes once no handle to the service remains (e.g. services.msc closed).
        for ($i = 0; $i -lt 20 -and (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue); $i++) {
            Start-Sleep -Milliseconds 500
        }
        if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) {
            Write-Warning 'Service is marked for deletion; close Services/Event Viewer windows or reboot to finish.'
        }
        else {
            Write-Host "Service $ServiceName removed."
        }
    }
}
else {
    Write-Host "Service $ServiceName is not installed."
}

if ((Test-Path -LiteralPath $InstallPath) -and $PSCmdlet.ShouldProcess($InstallPath, 'Remove program files')) {
    Remove-DirectoryWithRetry $InstallPath
    $parent = Split-Path $InstallPath
    if ((Test-Path -LiteralPath $parent) -and -not (Get-ChildItem -LiteralPath $parent -Force)) {
        Remove-Item -LiteralPath $parent -Force
    }
    Write-Host "Program files removed from $InstallPath."
}

if ($RemoveData) {
    if ((Test-Path -LiteralPath $DataDir) -and $PSCmdlet.ShouldProcess($DataDir, 'Remove agent data (identity, config, queue, logs)')) {
        Remove-DirectoryWithRetry $DataDir
        Write-Host "Agent data removed from $DataDir."
    }
}
else {
    Write-Host "Agent data kept in $DataDir (use -RemoveData to delete it)."
}
