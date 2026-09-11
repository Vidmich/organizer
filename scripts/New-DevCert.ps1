<#
.SYNOPSIS
  Creates a self-signed certificate for signing development MSIX packages of Organizer.

.DESCRIPTION
  Writes <OutDir>\OrganizerDev.pfx (private key, for Build-Package.ps1 -PfxPath) and
  <OutDir>\OrganizerDev.cer (public part, to trust on machines that install the package).
  The subject must equal the Publisher of the package: Build-Package.ps1 stamps the certificate's
  subject into the manifest, so any subject works, but keep the default unless you have a reason.

  To trust the certificate (needed once per machine before a signed dev package installs), run
  from an elevated prompt:
    Import-Certificate -FilePath scripts\OrganizerDev.cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople
  or pass -Trust to this script (prompts for elevation).

.EXAMPLE
  .\scripts\New-DevCert.ps1
  .\scripts\Build-Package.ps1 -PfxPath .\scripts\OrganizerDev.pfx -PfxPassword organizer
#>
[CmdletBinding()]
param(
  [string] $Subject = 'CN=Organizer Dev',
  [string] $Password = 'organizer',
  [string] $OutDir = $PSScriptRoot,
  [int] $ValidYears = 3,
  [switch] $Trust
)

$ErrorActionPreference = 'Stop'
$pfx = Join-Path $OutDir 'OrganizerDev.pfx'
$cer = Join-Path $OutDir 'OrganizerDev.cer'

$cert = New-SelfSignedCertificate -Type Custom -Subject $Subject -FriendlyName 'Organizer dev package signing' `
  -KeyUsage DigitalSignature -KeyAlgorithm RSA -KeyLength 2048 -HashAlgorithm SHA256 `
  -CertStoreLocation 'Cert:\CurrentUser\My' -NotAfter (Get-Date).AddYears($ValidYears) `
  -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')   # code signing EKU, not a CA

$secure = ConvertTo-SecureString $Password -AsPlainText -Force
Export-PfxCertificate -Cert $cert -FilePath $pfx -Password $secure | Out-Null
Export-Certificate -Cert $cert -FilePath $cer | Out-Null
# The private key lives in the .pfx now; the store copy is not needed for building.
Remove-Item "Cert:\CurrentUser\My\$($cert.Thumbprint)"

Write-Host "Created $pfx (password '$Password') and $cer"
Write-Host "Subject $($cert.Subject), thumbprint $($cert.Thumbprint), valid until $($cert.NotAfter.ToShortDateString())"

if ($Trust) {
  Start-Process powershell -Verb RunAs -Wait -ArgumentList '-NoProfile', '-Command',
    "Import-Certificate -FilePath '$cer' -CertStoreLocation Cert:\LocalMachine\TrustedPeople | Out-Null"
  Write-Host 'Imported into LocalMachine\TrustedPeople.'
}
