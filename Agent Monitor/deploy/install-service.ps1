#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Installs or upgrades the LabMonitor Agent Windows service.

.DESCRIPTION
    - Copies the published agent to the install directory (default C:\Program Files\LabMonitor\Agent).
    - Creates C:\ProgramData\LabMonitor with an ACL that allows only SYSTEM and Administrators
      (plus the service's own SID when -Account VirtualAccount), resetting any pre-existing
      permissions or ownership so lab users cannot tamper with configuration or identity.
    - Writes or updates config\agent.json with the server URL (no secrets are stored).
    - Optionally stores the site enrollment code, encrypted with DPAPI, so the device can obtain
      its own credential from the server on first contact.
    - Registers the service LabMonitorAgent ("Lab Monitor Agent"), automatic start, with
      restart-on-failure recovery actions, then starts it.
    Running it again upgrades in place; the installation identity and queued data are kept.

.PARAMETER SourcePath
    Folder containing LabMonitor.Agent.exe. Defaults to this script's folder if the exe is
    next to it, otherwise ..\publish\win-x64.

.PARAMETER ServerUrl
    Central server base URL, e.g. https://labmonitor.school.local/. Must be https (http only
    for localhost with -Environment Development). Omit to keep the existing configuration.

.PARAMETER EnrollmentCode
    Site enrollment code created in the LabMonitor dashboard (Settings > Enrollment codes),
    e.g. K7QM-2XRP-9TWD-HC4B. Exchanged once for this device's own credential. Omit to keep
    the existing code (or to run without enrollment against a server that does not need it).

.PARAMETER Account
    LocalSystem (default): full inventory, including per-user installed software.
    VirtualAccount: runs as NT SERVICE\LabMonitorAgent (least privilege). Per-user software
    of other users and some storage health data may be unavailable.

.EXAMPLE
    .\install-service.ps1 -ServerUrl https://labmonitor.school.local/ -EnrollmentCode K7QM-2XRP-9TWD-HC4B

.EXAMPLE
    .\install-service.ps1 -ServerUrl http://localhost:5080/ -Environment Development
#>
[CmdletBinding()]
param(
    [string] $SourcePath,
    [string] $InstallPath = (Join-Path $env:ProgramFiles 'LabMonitor\Agent'),
    [string] $ServerUrl,
    [ValidatePattern('^[A-Za-z0-9\- ]{8,64}$')]
    [string] $EnrollmentCode,
    [ValidateSet('LocalSystem', 'VirtualAccount')]
    [string] $Account = 'LocalSystem',
    [ValidateSet('Production', 'Development')]
    [string] $Environment = 'Production',
    [switch] $DelayedStart,
    [switch] $NoStart
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$ServiceName = 'LabMonitorAgent'
$DisplayName = 'Lab Monitor Agent'
$Description = 'Collects authorized hardware, software and health information for school computer lab management.'
$ExeName = 'LabMonitor.Agent.exe'
$DataDir = Join-Path $env:ProgramData 'LabMonitor'
$ConfigFile = Join-Path $DataDir 'config\agent.json'
$SidSystem = '*S-1-5-18'
$SidAdministrators = '*S-1-5-32-544'

function Invoke-Native {
    param([string] $FilePath, [string[]] $Arguments)
    # Windows PowerShell 5.1 turns native stderr output into a terminating error under 'Stop';
    # success or failure is decided by the exit code instead.
    $ErrorActionPreference = 'Continue'
    $output = & $FilePath @Arguments 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) {
        throw "$FilePath $($Arguments -join ' ') failed (exit $LASTEXITCODE): $output"
    }
}

function Set-EnrollmentCode {
    param([string] $Exe, [string] $Code)
    # Passed on standard input so the code never appears in a process command line.
    $ErrorActionPreference = 'Continue'
    $output = $Code | & $Exe --set-enrollment-code --environment $Environment 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) {
        throw "Storing the enrollment code failed (exit $LASTEXITCODE): $output"
    }
    Write-Host 'Enrollment code stored (DPAPI protected).'
}

function Test-ServerUrl {
    param([string] $Url)
    $uri = $null
    if (-not [Uri]::TryCreate($Url, [UriKind]::Absolute, [ref] $uri)) { throw "ServerUrl '$Url' is not an absolute URL." }
    if ($uri.UserInfo -or $uri.Query -or $uri.Fragment) { throw 'ServerUrl must not contain credentials, a query string or a fragment.' }
    if ($uri.Scheme -eq 'https') { return }
    if ($uri.Scheme -eq 'http' -and $uri.IsLoopback -and $Environment -eq 'Development') { return }
    throw 'ServerUrl must use https (http is allowed only for localhost with -Environment Development).'
}

function Stop-AgentService {
    $svc = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if ($svc -and $svc.Status -ne 'Stopped') {
        Write-Host "Stopping $ServiceName..."
        Stop-Service -Name $ServiceName -Force
        $svc.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
    }
}

function Set-DataDirectoryAcl {
    New-Item -ItemType Directory -Path $DataDir -Force | Out-Null
    # Reset ownership and permissions so nothing created earlier by a non-admin survives.
    Invoke-Native icacls.exe @($DataDir, '/setowner', $SidAdministrators, '/T', '/C', '/Q')
    Invoke-Native icacls.exe @($DataDir, '/inheritance:r', '/grant:r', "${SidSystem}:(OI)(CI)F", "${SidAdministrators}:(OI)(CI)F", '/Q')
    if (Get-ChildItem -LiteralPath $DataDir -Force | Select-Object -First 1) {
        Invoke-Native icacls.exe @((Join-Path $DataDir '*'), '/reset', '/T', '/C', '/Q')
    }
    if ($Account -eq 'VirtualAccount') {
        Invoke-Native icacls.exe @($DataDir, '/grant', "NT SERVICE\${ServiceName}:(OI)(CI)M", '/Q')
    }
}

function Write-AgentConfig {
    New-Item -ItemType Directory -Path (Split-Path $ConfigFile) -Force | Out-Null
    $config = [ordered]@{ Agent = [ordered]@{} }
    if (Test-Path -LiteralPath $ConfigFile) {
        try {
            $existing = Get-Content -LiteralPath $ConfigFile -Raw | ConvertFrom-Json
            if ($existing.PSObject.Properties['Agent']) {
                foreach ($p in $existing.Agent.PSObject.Properties) { $config.Agent[$p.Name] = $p.Value }
            }
        }
        catch {
            $backup = "$ConfigFile.invalid-$(Get-Date -Format yyyyMMddHHmmss)"
            Write-Warning "Existing configuration is not valid JSON; moved to $backup."
            Move-Item -LiteralPath $ConfigFile -Destination $backup
        }
    }
    $config.Agent['ServerUrl'] = $ServerUrl
    $json = $config | ConvertTo-Json -Depth 10
    [IO.File]::WriteAllText($ConfigFile, $json, (New-Object Text.UTF8Encoding($false)))
    Write-Host "Configuration written to $ConfigFile"
}

# --- Validate input --------------------------------------------------------------------------

if (-not $SourcePath) {
    $SourcePath = if (Test-Path (Join-Path $PSScriptRoot $ExeName)) { $PSScriptRoot } else { Join-Path $PSScriptRoot '..\publish\win-x64' }
}
$SourcePath = (Resolve-Path -LiteralPath $SourcePath).Path
if (-not (Test-Path (Join-Path $SourcePath $ExeName))) {
    throw "$ExeName not found in $SourcePath. Publish the agent first (see README)."
}
if ($ServerUrl) { Test-ServerUrl $ServerUrl }

# --- Install files ---------------------------------------------------------------------------

Stop-AgentService

Write-Host "Copying agent from $SourcePath to $InstallPath..."
New-Item -ItemType Directory -Path $InstallPath -Force | Out-Null
$files = Get-ChildItem -LiteralPath $SourcePath -File | Where-Object { $_.Extension -in '.exe', '.dll', '.json', '.pdb' }
# The old process can hold the exe for a moment after the service reports Stopped.
for ($attempt = 1; ; $attempt++) {
    try {
        $files | Copy-Item -Destination $InstallPath -Force
        break
    }
    catch {
        if ($attempt -ge 10) { throw }
        Start-Sleep -Seconds 1
    }
}
$exePath = Join-Path $InstallPath $ExeName

# --- Register service ------------------------------------------------------------------------

# The path is always quoted (it contains spaces). It is never passed through sc.exe, because
# Windows PowerShell 5.1 strips embedded quotes from native arguments, which would register an
# unquoted service path - a known privilege-escalation weakness.
$binPath = "`"$exePath`""
$existing = Get-CimInstance -ClassName Win32_Service -Filter "Name='$ServiceName'"
if ($existing -and $existing.PathName -ne $binPath) {
    Write-Host "Re-registering $ServiceName (binary path changed from $($existing.PathName))..."
    Invoke-Native sc.exe @('delete', $ServiceName)
    for ($i = 0; $i -lt 20 -and (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 500 }
    if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) {
        throw 'The old service registration is still marked for deletion. Close Services/Event Viewer windows and run the installer again.'
    }
    $existing = $null
}

if ($existing) {
    Write-Host "Updating existing service $ServiceName..."
    Invoke-Native sc.exe @('config', $ServiceName, 'DisplayName=', $DisplayName)
}
else {
    Write-Host "Creating service $ServiceName..."
    New-Service -Name $ServiceName -BinaryPathName $binPath -DisplayName $DisplayName -Description $Description -StartupType Automatic | Out-Null
}

Invoke-Native sc.exe @('description', $ServiceName, $Description)
Invoke-Native sc.exe @('config', $ServiceName, 'start=', $(if ($DelayedStart) { 'delayed-auto' } else { 'auto' }))
Invoke-Native sc.exe @('sidtype', $ServiceName, 'unrestricted')
if ($Account -eq 'VirtualAccount') {
    Invoke-Native sc.exe @('config', $ServiceName, 'obj=', "NT SERVICE\$ServiceName")
}
else {
    Invoke-Native sc.exe @('config', $ServiceName, 'obj=', 'LocalSystem')
}

# Restart after 1 min, 1 min, then 5 min; reset the failure count after a day. failureflag
# makes a non-zero exit code (fatal error inside the agent) count as a failure too.
Invoke-Native sc.exe @('failure', $ServiceName, 'reset=', '86400', 'actions=', 'restart/60000/restart/60000/restart/300000')
Invoke-Native sc.exe @('failureflag', $ServiceName, '1')

$serviceKey = "HKLM:\SYSTEM\CurrentControlSet\Services\$ServiceName"
if ($Environment -eq 'Production') {
    Remove-ItemProperty -Path $serviceKey -Name 'Environment' -ErrorAction SilentlyContinue
}
else {
    New-ItemProperty -Path $serviceKey -Name 'Environment' -PropertyType MultiString -Value @("DOTNET_ENVIRONMENT=$Environment") -Force | Out-Null
}

# --- Data directory and configuration --------------------------------------------------------

Set-DataDirectoryAcl
if ($ServerUrl) {
    Write-AgentConfig
}
elseif (-not (Test-Path -LiteralPath $ConfigFile)) {
    Write-Warning "No ServerUrl given and no configuration exists. The agent will collect and queue data locally until Agent:ServerUrl is set in $ConfigFile."
}
if ($EnrollmentCode) {
    Set-EnrollmentCode -Exe $exePath -Code $EnrollmentCode
}

# --- Start -----------------------------------------------------------------------------------

if (-not $NoStart) {
    Write-Host "Starting $ServiceName..."
    Start-Service -Name $ServiceName
    (Get-Service -Name $ServiceName).WaitForStatus('Running', [TimeSpan]::FromSeconds(30))
}

$registered = Get-CimInstance -ClassName Win32_Service -Filter "Name='$ServiceName'"
if (-not $registered.PathName.StartsWith('"')) {
    Write-Warning "Service path is not quoted: $($registered.PathName). Re-run the installer."
}

Get-Service -Name $ServiceName | Format-Table -AutoSize Name, DisplayName, Status, StartType
Write-Host "Binary: $($registered.PathName)  Account: $($registered.StartName)"
Write-Host "Logs:   $(Join-Path $DataDir 'logs')"
Write-Host "Status: $(Join-Path $DataDir 'state\agent-status.json')"
