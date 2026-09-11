<#
.SYNOPSIS
  Builds, tests and packages Organizer: a self-contained MSIX package and a portable zip.

.DESCRIPTION
  Steps: dotnet restore + build (solution) -> dotnet test (Core, Mcp; TRX results) ->
  dotnet publish (portable, WindowsPackageType=None) -> zip -> dotnet publish (MSIX) -> copy.
  Output (default .\artifacts):
    Organizer-<version>-<platform>.msix            unsigned unless -PfxPath / SIGNING_PFX_PATH is given
                                                   (Windows does not install unsigned app packages: see Sign-Package.ps1)
    Organizer-<version>-<platform>.cer             the signing certificate's public part (signed builds only)
    Organizer-<version>-<platform>-portable.zip    unpackaged build, extract and run Organizer.exe
    SHA256SUMS.txt, test-results\*.trx
  The version comes from <Version> in Directory.Build.props unless -Version is given (a release
  tag "v1.2.3" is accepted). The MSIX Publisher is stamped from the signing certificate's subject.

.EXAMPLE
  .\scripts\Build-Package.ps1                                   # unsigned MSIX + portable zip
  .\scripts\Build-Package.ps1 -PfxPath .\scripts\OrganizerDev.pfx -PfxPassword organizer
  .\scripts\Build-Package.ps1 -Platform arm64 -SkipTests
#>
[CmdletBinding()]
param(
  [string] $Configuration = 'Release',
  [ValidateSet('x64', 'arm64')] [string] $Platform = 'x64',
  [string] $Version = '',
  [string] $PfxPath = $env:SIGNING_PFX_PATH,
  [string] $PfxPassword = $env:SIGNING_PFX_PASSWORD,
  [string] $Output = '',
  [switch] $SkipTests,
  [switch] $SkipMsix,
  [switch] $SkipPortable
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$app = Join-Path $root 'src\Organizer.App'
if (-not $Output) { $Output = Join-Path $root 'artifacts' }
$Output = [IO.Path]::GetFullPath($Output)
$work = Join-Path $Output 'work'
$rid = "win-$Platform"

function Step([string] $text) { Write-Host "`n=== $text" -ForegroundColor Cyan }
function Run([string[]] $cmd) {
  Write-Host ("> " + ($cmd -join ' ')) -ForegroundColor DarkGray
  & $cmd[0] $cmd[1..($cmd.Length - 1)]
  if ($LASTEXITCODE -ne 0) { throw "'$($cmd[0])' failed with exit code $LASTEXITCODE" }
}

# ----- version ---------------------------------------------------------------------------------
if (-not $Version) {
  $Version = ([xml] (Get-Content (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version
}
$Version = $Version.Trim().TrimStart('v', 'V')
if ($Version -notmatch '^\d+\.\d+\.\d+(\.\d+)?(-[0-9A-Za-z.-]+)?$') { throw "Not a version: '$Version'" }
$baseName = "Organizer-$Version-$Platform"

# ----- signing ---------------------------------------------------------------------------------
$sign = [bool] $PfxPath
$publisher = $null
if ($sign) {
  if (-not (Test-Path $PfxPath)) { throw "Certificate not found: $PfxPath" }
  $PfxPath = (Resolve-Path $PfxPath).Path
  $cert = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($PfxPath, $PfxPassword)
  $publisher = $cert.Subject
  Write-Host "Signing with $publisher (thumbprint $($cert.Thumbprint), expires $($cert.NotAfter.ToShortDateString()))"
}
else {
  # Windows refuses to install an unsigned package that contains an executable, so an unsigned
  # build keeps the manifest's placeholder Publisher: sign it later with a certificate that has
  # that subject (scripts\New-DevCert.ps1 + scripts\Sign-Package.ps1) and it becomes installable.
  $manifest = [xml] (Get-Content (Join-Path $app 'Package.appxmanifest'))
  $publisher = $manifest.Package.Identity.Publisher
  Write-Host "No certificate: the MSIX will be unsigned (Publisher '$publisher'); sign it before installing, see README." -ForegroundColor Yellow
}

if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory -Force $Output, $work | Out-Null
Write-Host "Organizer $Version, $Configuration $Platform -> $Output"

# ----- build & test ----------------------------------------------------------------------------
Step 'Restore and build'
Run @('dotnet', 'restore', (Join-Path $root 'Organizer.sln'))
Run @('dotnet', 'build', (Join-Path $root 'Organizer.sln'), '-c', $Configuration, '--no-restore', "-p:Version=$Version", '-nologo')

if (-not $SkipTests) {
  Step 'Test'
  $results = Join-Path $Output 'test-results'
  foreach ($project in 'Organizer.Core.Tests', 'Organizer.Mcp.Tests') {
    Run @('dotnet', 'test', (Join-Path $root "tests\$project"), '-c', $Configuration, '--no-build', '-nologo',
      '--logger', "trx;LogFileName=$project.trx", '--results-directory', $results)
  }
}

$publishArgs = @('dotnet', 'publish', $app, '-c', $Configuration, "-p:Platform=$Platform", '-r', $rid,
  '--self-contained', "-p:Version=$Version", '-nologo')

# ----- portable zip ----------------------------------------------------------------------------
if (-not $SkipPortable) {
  Step 'Portable build'
  $portable = Join-Path $work 'portable'
  Run ($publishArgs + @('-p:WindowsPackageType=None', '-o', $portable))
  $zip = Join-Path $Output "$baseName-portable.zip"
  if (Test-Path $zip) { Remove-Item $zip }
  Compress-Archive -Path (Join-Path $portable '*') -DestinationPath $zip -CompressionLevel Optimal
  Write-Host "Wrote $zip"
}

# ----- MSIX ------------------------------------------------------------------------------------
if (-not $SkipMsix) {
  Step 'MSIX package'
  $msixDir = Join-Path $work 'msix'
  # MSBuild splits -p values on ',' and ';' unless they are escaped as %2C / %3B.
  $escapedPublisher = $publisher.Replace(',', '%2C').Replace(';', '%3B')
  $msixArgs = $publishArgs + @('-p:WindowsPackageType=MSIX', '-p:PublishAppxPackage=true', "-p:AppxPackageDir=$msixDir\", "-p:AppxPublisher=$escapedPublisher")
  if ($sign) {
    $msixArgs += @('-p:AppxPackageSigningEnabled=true', "-p:PackageCertificateKeyFile=$PfxPath")
    if ($PfxPassword) { $msixArgs += "-p:PackageCertificatePassword=$PfxPassword" }
  }
  Run $msixArgs
  $built = Get-ChildItem $msixDir -Recurse -Filter '*.msix' | Select-Object -First 1
  if (-not $built) { throw "No .msix found under $msixDir" }
  $msix = Join-Path $Output "$baseName.msix"
  Copy-Item $built.FullName $msix -Force
  Write-Host "Wrote $msix"
  if ($sign) {
    $cerPath = Join-Path $Output "$baseName.cer"
    [IO.File]::WriteAllBytes($cerPath, $cert.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert))
    Write-Host "Wrote $cerPath"
  }
}

# ----- summary ---------------------------------------------------------------------------------
Remove-Item $work -Recurse -Force
Step 'Artifacts'
$files = Get-ChildItem $Output -File | Where-Object { $_.Name -ne 'SHA256SUMS.txt' }
$sums = foreach ($f in $files) { "{0}  {1}" -f (Get-FileHash $f.FullName -Algorithm SHA256).Hash.ToLower(), $f.Name }
Set-Content (Join-Path $Output 'SHA256SUMS.txt') $sums -Encoding ascii
foreach ($f in $files) { Write-Host ("  {0,-44} {1,8:N1} MB" -f $f.Name, ($f.Length / 1MB)) }
