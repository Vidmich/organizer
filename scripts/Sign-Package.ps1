<#
.SYNOPSIS
  Signs an MSIX package (for example the unsigned one from CI) with a .pfx certificate.

.DESCRIPTION
  The certificate subject must equal the package's Publisher (CN=Organizer Dev for packages
  built without a certificate; see New-DevCert.ps1). signtool.exe is taken from the Windows SDK
  or from the Microsoft.Windows.SDK.BuildTools NuGet package in the local cache.

.EXAMPLE
  .\scripts\New-DevCert.ps1
  .\scripts\Sign-Package.ps1 .\artifacts\Organizer-0.1.0-x64.msix -PfxPath .\scripts\OrganizerDev.pfx -PfxPassword organizer
#>
[CmdletBinding()]
param(
  [Parameter(Mandatory, Position = 0)] [string] $Package,
  [Parameter(Mandatory)] [string] $PfxPath,
  [string] $PfxPassword = '',
  [string] $TimestampUrl = ''   # e.g. http://timestamp.digicert.com; none for dev certificates
)

$ErrorActionPreference = 'Stop'

function Find-SignTool {
  $candidates = @()
  $kits = 'C:\Program Files (x86)\Windows Kits\10\bin'
  if (Test-Path $kits) {
    $candidates += Get-ChildItem $kits -Directory | Where-Object { $_.Name -like '10.*' } | Sort-Object Name -Descending |
      ForEach-Object { Join-Path $_.FullName 'x64\signtool.exe' }
  }
  $nuget = Join-Path $env:USERPROFILE '.nuget\packages\microsoft.windows.sdk.buildtools'
  if (Test-Path $nuget) {
    $candidates += Get-ChildItem $nuget -Directory | Sort-Object Name -Descending |
      ForEach-Object { Get-ChildItem (Join-Path $_.FullName 'bin') -Directory -ErrorAction SilentlyContinue } |
      ForEach-Object { Join-Path $_.FullName 'x64\signtool.exe' }
  }
  $found = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
  if (-not $found) { throw 'signtool.exe not found: install the Windows 10/11 SDK or restore the solution once (dotnet restore).' }
  $found
}

$Package = (Resolve-Path $Package).Path
$PfxPath = (Resolve-Path $PfxPath).Path
$cert = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($PfxPath, $PfxPassword)
Write-Host "Signing $Package with $($cert.Subject)"

$args = @('sign', '/fd', 'SHA256', '/f', $PfxPath)
if ($PfxPassword) { $args += @('/p', $PfxPassword) }
if ($TimestampUrl) { $args += @('/tr', $TimestampUrl, '/td', 'SHA256') }
$args += $Package
& (Find-SignTool) @args
if ($LASTEXITCODE -ne 0) { throw "signtool failed with exit code $LASTEXITCODE (is the certificate subject the package Publisher?)" }
