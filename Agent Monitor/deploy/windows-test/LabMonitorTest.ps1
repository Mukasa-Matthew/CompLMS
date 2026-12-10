#Requires -Version 5.1
<#
.SYNOPSIS
    LabMonitor Agent Windows TEST package helper: install, check and uninstall the service.

.DESCRIPTION
    Called by the numbered .cmd files of the test package. Re-launches itself elevated (UAC)
    and refuses to continue without administrator rights.

    Install   trusts the test server certificate in files\labmonitor-dev.crt (test PCs only),
              checks the server is reachable, runs install-service.ps1, waits, then checks.
    Check     writes C:\Temp\labmonitor-service-check.txt and opens it in Notepad.
    Uninstall runs uninstall-service.ps1 -RemoveData and removes the test certificate.

    For testing only. Production deployment uses install-service.ps1 with a properly issued
    server certificate and no test certificate.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('Install', 'Check', 'Uninstall')]
    [string] $Action,
    [string] $ServerUrl
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$FilesDir = $PSScriptRoot
$PackageDir = Split-Path -Parent $FilesDir
$ServiceName = 'LabMonitorAgent'
$DataDir = Join-Path $env:ProgramData 'LabMonitor'
$ConfigFile = Join-Path $DataDir 'config\agent.json'
$ReportDir = 'C:\Temp'
$ReportFile = Join-Path $ReportDir 'labmonitor-service-check.txt'
$DevCertFile = Join-Path $FilesDir 'labmonitor-dev.crt'
$DevCertSubject = 'CN=LabMonitor Test CA'

function Test-Administrator {
    $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Wait-BeforeClose {
    Write-Host ''
    Read-Host 'Press Enter to close this window' | Out-Null
}

function Write-Step([string] $Text) {
    Write-Host ''
    Write-Host "== $Text" -ForegroundColor Cyan
}

if (-not (Test-Administrator)) {
    $arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Action $Action"
    if ($ServerUrl) { $arguments += " -ServerUrl `"$ServerUrl`"" }
    try {
        Start-Process -FilePath 'powershell.exe' -Verb RunAs -ArgumentList $arguments | Out-Null
        exit 0
    }
    catch {
        Write-Host ''
        Write-Host 'This step must be run by an administrator.' -ForegroundColor Red
        Write-Host 'Administrator rights were not granted, so nothing was changed.'
        Wait-BeforeClose
        exit 1
    }
}

$Host.UI.RawUI.WindowTitle = "LabMonitor Agent test - $Action"

# Returns $true when a TCP connection and a trusted HTTPS request to $Url both succeed.
function Test-Server([string] $Url) {
    $uri = [Uri] $Url
    $client = New-Object Net.Sockets.TcpClient
    try {
        $pending = $client.BeginConnect($uri.Host, $uri.Port, $null, $null)
        if (-not $pending.AsyncWaitHandle.WaitOne(3000) -or -not $client.Connected) {
            Write-Host "  NOT reachable: nothing answered at $($uri.Host):$($uri.Port)." -ForegroundColor Yellow
            Write-Host '  If this is a VMware VM: VM > Settings > Network Adapter > tick "Connected" and choose NAT,'
            Write-Host '  and make sure the test server is running on the host.'
            return $false
        }
        $client.EndConnect($pending)
    }
    catch {
        Write-Host "  NOT reachable: $($_.Exception.Message)" -ForegroundColor Yellow
        return $false
    }
    finally {
        $client.Close()
    }

    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        $response = Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 15
        Write-Host "  OK: trusted HTTPS connection to $Url (HTTP $($response.StatusCode))" -ForegroundColor Green
        return $true
    }
    catch {
        Write-Host "  Reachable, but the HTTPS check failed: $($_.Exception.Message)" -ForegroundColor Yellow
        return $false
    }
}

function Get-ConfiguredServerUrl {
    if (-not (Test-Path -LiteralPath $ConfigFile)) { return $null }
    try {
        $config = Get-Content -LiteralPath $ConfigFile -Raw | ConvertFrom-Json
        if ($config.PSObject.Properties['Agent'] -and $config.Agent.PSObject.Properties['ServerUrl']) {
            return [string] $config.Agent.ServerUrl
        }
    }
    catch { }
    return $null
}

function Invoke-Install {
    if (-not $ServerUrl) { throw 'No test server URL was given (see 2-Install-Service.cmd).' }

    Write-Step 'Entering the enrollment code'
    Write-Host '  Create or copy a code from LabMonitor dashboard > Settings > Enrollment codes.'
    $secureCode = Read-Host '  Enrollment code (input is hidden)' -AsSecureString
    $codePointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secureCode)
    try {
        $enrollmentCode = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($codePointer)
    }
    finally {
        [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($codePointer)
    }
    if ([string]::IsNullOrWhiteSpace($enrollmentCode)) {
        throw 'An enrollment code is required for this test server.'
    }

    Write-Step 'Unblocking package files'
    Get-ChildItem -LiteralPath $PackageDir -Recurse -File | Unblock-File

    if (Test-Path -LiteralPath $DevCertFile) {
        Write-Step 'Trusting the LabMonitor TEST server certificate (test computers only)'
        $cert = Import-Certificate -FilePath $DevCertFile -CertStoreLocation Cert:\LocalMachine\Root
        Write-Host "  Imported $($cert.Subject), valid until $($cert.NotAfter.ToString('yyyy-MM-dd'))"
    }
    else {
        Write-Host "  No test certificate in the package; the server certificate must already be trusted."
    }

    Write-Step "Checking the test server $ServerUrl"
    $reachable = Test-Server $ServerUrl
    if (-not $reachable) {
        Write-Host '  Continuing anyway: the agent queues its data and sends it once the server is reachable.'
    }

    Write-Step 'Installing the LabMonitor Agent service'
    & (Join-Path $FilesDir 'install-service.ps1') -SourcePath $FilesDir -ServerUrl $ServerUrl -EnrollmentCode $enrollmentCode
    $enrollmentCode = $null

    Write-Step 'Waiting 60 seconds for the first heartbeat and inventory'
    for ($remaining = 60; $remaining -gt 0; $remaining -= 10) {
        Write-Host "  $remaining seconds..."
        Start-Sleep -Seconds 10
    }

    Invoke-Check
}

$script:Report = New-Object System.Collections.Generic.List[string]

function Add-Section([string] $Title) {
    $script:Report.Add('')
    $script:Report.Add("===== $Title =====")
}

function Add-Text([string] $Text) {
    $script:Report.Add($Text)
}

function Add-Output([scriptblock] $Block) {
    # Report errors and native stderr as text instead of aborting the report.
    $ErrorActionPreference = 'Continue'
    try {
        $text = (& $Block 2>&1 | Out-String -Width 220).TrimEnd()
        if (-not $text) { $text = '(nothing)' }
        $script:Report.Add($text)
    }
    catch {
        $script:Report.Add("ERROR: $($_.Exception.Message)")
    }
}

function Get-Prop($Object, [string] $Name) {
    if ($null -ne $Object -and $Object.PSObject.Properties[$Name]) { return $Object.$Name }
    return $null
}

function Add-FileContent([string] $Path) {
    if (Test-Path -LiteralPath $Path) {
        Add-Output { Get-Content -LiteralPath $Path -Raw }
    }
    else {
        Add-Text "(missing: $Path)"
    }
}

function Invoke-Check {
    Write-Step 'Collecting the service health report'
    $script:Report.Clear()

    $service = Get-CimInstance -ClassName Win32_Service -Filter "Name='$ServiceName'"
    $statusFile = Join-Path $DataDir 'state\agent-status.json'
    $status = $null
    if (Test-Path -LiteralPath $statusFile) {
        try { $status = Get-Content -LiteralPath $statusFile -Raw | ConvertFrom-Json } catch { }
    }
    $queueDir = Join-Path $DataDir 'queue'
    $queueCount = 0
    if (Test-Path -LiteralPath $queueDir) { $queueCount = @(Get-ChildItem -LiteralPath $queueDir -File -Filter '*.json').Count }

    $configured = Get-ConfiguredServerUrl
    $serverOk = $false
    $serverMessages = New-Object System.Collections.Generic.List[string]
    if ($configured) {
        foreach ($item in @(Test-Server $configured 6>&1)) {
            if ($item -is [bool]) { $serverOk = $item } else { $serverMessages.Add([string] $item) }
        }
    }

    $checks = New-Object System.Collections.Generic.List[string]
    $checks.Add("Test server reachable ........ $(if ($serverOk) { 'yes (trusted HTTPS)' } elseif ($configured) { 'NO' } else { 'no ServerUrl configured' })")
    if ($service) {
        $checks.Add("Service installed ............ yes")
        $checks.Add("Service state ................ $($service.State) (start mode: $($service.StartMode))")
        $quoted = if ($service.PathName.StartsWith('"')) { 'yes' } else { 'NO - security problem' }
        $checks.Add("Service path quoted .......... $quoted")
        $checks.Add("Service account .............. $($service.StartName)")
    }
    else {
        $checks.Add("Service installed ............ NO")
    }
    if ($status) {
        $checks.Add("Agent state (status file) .... $(Get-Prop $status 'state'), version $(Get-Prop $status 'agentVersion')")
        $contact = Get-Prop $status 'lastSuccessfulContactUtc'
        $checks.Add("Last successful server contact $(if ($contact) { $contact } else { 'never' })")
        $checks.Add("Consecutive send failures .... $(Get-Prop $status 'consecutiveFailures')")
        $checks.Add("Agent health ................. $(Get-Prop $status 'status') $((@(Get-Prop $status 'statusReasons')) -join ', ')")
    }
    else {
        $checks.Add("Agent status file ............ missing")
    }
    $checks.Add("Items waiting in queue ....... $queueCount")

    Add-Text 'LabMonitor Agent - service check report'
    Add-Text "Created: $((Get-Date).ToString('yyyy-MM-dd HH:mm:ss')) local / $((Get-Date).ToUniversalTime().ToString('yyyy-MM-dd HH:mm:ss')) UTC"
    Add-Section 'Summary'
    foreach ($line in $checks) { Add-Text $line }

    Add-Section 'Computer'
    Add-Output {
        $os = Get-CimInstance -ClassName Win32_OperatingSystem
        "Computer:  $env:COMPUTERNAME"
        "Windows:   $($os.Caption) $($os.Version) build $($os.BuildNumber)"
        "Time zone: $((Get-TimeZone).DisplayName)"
    }

    Add-Section 'Service registration'
    Add-Output { $service | Format-List Name, DisplayName, State, StartMode, DelayedAutoStart, StartName, PathName, ProcessId, ExitCode }
    Add-Output { & sc.exe qfailure $ServiceName }
    Add-Output { & sc.exe qfailureflag $ServiceName }
    Add-Output { & sc.exe qsidtype $ServiceName }

    Add-Section 'Agent process'
    Add-Output {
        if ($service -and $service.ProcessId) {
            Get-Process -Id $service.ProcessId | Format-List Id, PriorityClass,
                @{ Name = 'WorkingSetMB'; Expression = { [math]::Round($_.WorkingSet64 / 1MB, 1) } },
                @{ Name = 'CpuSeconds'; Expression = { [math]::Round($_.CPU, 1) } }, StartTime
        }
        else { 'Not running.' }
    }

    Add-Section 'Server connection'
    Add-Text "Configured ServerUrl: $(if ($configured) { $configured } else { '(none)' })"
    foreach ($line in $serverMessages) { Add-Text $line }
    Add-Output {
        Get-ChildItem Cert:\LocalMachine\Root | Where-Object Subject -eq $DevCertSubject |
            Format-Table -AutoSize Subject, NotAfter, Thumbprint
    }

    Add-Section 'Data folder permissions'
    Add-Output { "Owner: $((Get-Acl -LiteralPath $DataDir).Owner)" }
    Add-Output { & icacls.exe $DataDir }
    Add-Output { & icacls.exe $ConfigFile }

    Add-Section 'Configuration (config\agent.json)'
    Add-FileContent $ConfigFile

    Add-Section 'Agent status (state\agent-status.json)'
    Add-FileContent $statusFile

    Add-Section 'Installation identity'
    Add-Output {
        $identity = Get-Content -LiteralPath (Join-Path $DataDir 'identity\installation.json') -Raw | ConvertFrom-Json
        $identity | Format-List installationId, deviceId, createdAtUtc, previousInstallationId
    }

    Add-Section 'Queue'
    Add-Output {
        if (Test-Path -LiteralPath $queueDir) {
            Get-ChildItem -LiteralPath $queueDir -File | Sort-Object Name | Select-Object -First 20 Name, Length
        }
    }

    Add-Section 'Agent log (last 80 lines)'
    Add-Output {
        $log = Get-ChildItem -LiteralPath (Join-Path $DataDir 'logs') -File -Filter 'agent-*.log' |
            Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if ($log) { "File: $($log.FullName)"; Get-Content -LiteralPath $log.FullName -Tail 80 } else { 'No log file.' }
    }

    Add-Section 'Windows events for the service (last 24 hours)'
    Add-Output {
        Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Service Control Manager'; StartTime = (Get-Date).AddDays(-1) } -ErrorAction SilentlyContinue |
            Where-Object { $_.Message -match 'Lab Monitor Agent|LabMonitorAgent' } |
            Select-Object -First 20 | Format-Table -AutoSize -Wrap TimeCreated, Id, Message
    }
    Add-Output {
        Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = '.NET Runtime', 'Application Error'; StartTime = (Get-Date).AddDays(-1) } -ErrorAction SilentlyContinue |
            Where-Object { $_.Message -match 'LabMonitor' } |
            Select-Object -First 5 | Format-List TimeCreated, Id, Message
    }

    New-Item -ItemType Directory -Path $ReportDir -Force | Out-Null
    $script:Report | Set-Content -LiteralPath $ReportFile -Encoding UTF8

    Write-Host ''
    foreach ($line in $checks) { Write-Host "  $line" }
    Write-Host ''
    Write-Host "Report saved to $ReportFile - it opens in Notepad now." -ForegroundColor Green
    Write-Host 'Please send that report back (Ctrl+A, Ctrl+C in Notepad, then paste).'
    Start-Process -FilePath 'notepad.exe' -ArgumentList "`"$ReportFile`""
}

function Invoke-Uninstall {
    Write-Step 'Removing the LabMonitor Agent service and its data'
    & (Join-Path $FilesDir 'uninstall-service.ps1') -RemoveData -Confirm:$false

    Write-Step 'Removing the LabMonitor TEST server certificate'
    $certs = @(Get-ChildItem Cert:\LocalMachine\Root | Where-Object Subject -eq $DevCertSubject)
    foreach ($cert in $certs) { Remove-Item -LiteralPath $cert.PSPath }
    Write-Host "  Removed $($certs.Count) certificate(s)."

    Write-Host ''
    $left = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if ($left) {
        Write-Host "The service is still registered ($($left.Status)). Restart Windows and run this step again." -ForegroundColor Yellow
    }
    else {
        Write-Host 'Done. The LabMonitor Agent is completely removed from this computer.' -ForegroundColor Green
    }
}

$exitCode = 0
try {
    switch ($Action) {
        'Install' { Invoke-Install }
        'Check' { Invoke-Check }
        'Uninstall' { Invoke-Uninstall }
    }
}
catch {
    Write-Host ''
    Write-Host "FAILED: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host 'Please take a screenshot of this window and send it back.'
    $exitCode = 1
}

Wait-BeforeClose
exit $exitCode
