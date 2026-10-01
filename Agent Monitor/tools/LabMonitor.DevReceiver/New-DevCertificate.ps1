<#
.SYNOPSIS
    Creates a self-signed TLS certificate for running the dev receiver over HTTPS on Windows.

.DESCRIPTION
    The certificate (with private key) is created in CurrentUser\My, so no password or key
    file is written to disk. With -TrustOnThisMachine (requires elevation) the public part
    is added to LocalMachine\Root so an agent on this PC - including the service running as
    LocalSystem - validates it normally. For other lab PCs, use -ExportPublicCertificate and
    import that .cer file into LocalMachine\Root on each one. Development use only.

.EXAMPLE
    .\New-DevCertificate.ps1 -DnsName localhost,devbox -TrustOnThisMachine
#>
[CmdletBinding()]
param(
    [string[]] $DnsName = @('localhost'),
    [switch] $TrustOnThisMachine,
    [string] $ExportPublicCertificate
)

$ErrorActionPreference = 'Stop'
$subject = 'LabMonitor Dev Receiver'

$cert = New-SelfSignedCertificate -Subject "CN=$subject" -DnsName $DnsName `
    -CertStoreLocation Cert:\CurrentUser\My -KeyAlgorithm RSA -KeyLength 3072 `
    -HashAlgorithm SHA256 -NotAfter (Get-Date).AddDays(90) `
    -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.1') -KeyExportPolicy NonExportable

Write-Host "Created certificate $($cert.Thumbprint) for: $($DnsName -join ', ')"

if ($TrustOnThisMachine -or $ExportPublicCertificate) {
    $cerPath = if ($ExportPublicCertificate) { $ExportPublicCertificate } else { Join-Path $env:TEMP 'labmonitor-dev.cer' }
    Export-Certificate -Cert $cert -FilePath $cerPath | Out-Null
    Write-Host "Public certificate exported to $cerPath"
    if ($TrustOnThisMachine) {
        Import-Certificate -FilePath $cerPath -CertStoreLocation Cert:\LocalMachine\Root | Out-Null
        Write-Host 'Trusted in LocalMachine\Root on this PC.'
    }
}

Write-Host @"

Start the receiver with HTTPS:
  dotnet run --project tools\LabMonitor.DevReceiver -- --urls https://0.0.0.0:5443 ``
    --Kestrel:Certificates:Default:Subject="$subject" ``
    --Kestrel:Certificates:Default:Store=My --Kestrel:Certificates:Default:Location=CurrentUser

Remove after testing:
  Get-ChildItem Cert:\CurrentUser\My, Cert:\LocalMachine\Root | Where-Object Subject -eq 'CN=$subject' | Remove-Item
"@
