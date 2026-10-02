<#
.SYNOPSIS
  Runs the test projects with code coverage and enforces a minimum line coverage per product assembly.

.DESCRIPTION
  dotnet test Organizer.sln with tests\coverage.runsettings (coverlet, cobertura) and TRX loggers, then merges the
  cobertura reports of all test projects (a line counts as covered when any test project hit it) and prints one
  row per product assembly. Exit code 1 when a test fails or an assembly named in -Require is below its minimum.
  Output (default .\artifacts\test-results): *.trx, <guid>\coverage.cobertura.xml per test project,
  coverage-summary.md (also appended to $GITHUB_STEP_SUMMARY on GitHub Actions).

.EXAMPLE
  .\scripts\Test-Coverage.ps1                                  # Debug, builds first
  .\scripts\Test-Coverage.ps1 -Configuration Release -NoBuild  # what CI runs after its build step
  .\scripts\Test-Coverage.ps1 -Require @{ 'Organizer.Core' = 80; 'Organizer.Mcp' = 70 }
#>
[CmdletBinding()]
param(
  [string] $Configuration = 'Debug',
  [string] $Output = '',
  [hashtable] $Require = @{ 'Organizer.Core' = 80; 'Organizer.Presentation' = 80 },
  [switch] $NoBuild
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not $Output) { $Output = Join-Path $root 'artifacts\test-results' }
$Output = [IO.Path]::GetFullPath($Output)
if (Test-Path $Output) { Remove-Item $Output -Recurse -Force }
New-Item -ItemType Directory -Force $Output | Out-Null

# ----- test ------------------------------------------------------------------------------------
$testArgs = @('test', (Join-Path $root 'Organizer.sln'), '-c', $Configuration, '-nologo',
  '--settings', (Join-Path $root 'tests\coverage.runsettings'),
  '--logger', 'trx', '--results-directory', $Output)
if ($NoBuild) { $testArgs += '--no-build' }
Write-Host ("> dotnet " + ($testArgs -join ' ')) -ForegroundColor DarkGray
& dotnet @testArgs
$testsFailed = $LASTEXITCODE -ne 0

# ----- merge cobertura reports -----------------------------------------------------------------
# One report per test project (the TRX logger copies each one again under <trx>\In\<machine>).
$reports = Get-ChildItem $Output -Recurse -Filter 'coverage.cobertura.xml' | Where-Object { $_.Directory.Name -match '^[0-9a-f-]{36}$' }
if (-not $reports) { throw "No coverage report found under $Output" }

$assemblies = @{}   # name -> @{ Lines = @{ "file:line" = hit(bool) }; Branches = @{ "file:line:number" = hit } }
foreach ($report in $reports) {
  $xml = [xml] (Get-Content $report.FullName)
  foreach ($package in $xml.coverage.packages.package) {
    if (-not $assemblies.ContainsKey($package.name)) {
      $assemblies[$package.name] = @{ Lines = @{}; Branches = @{} }
    }
    $acc = $assemblies[$package.name]
    foreach ($class in $package.classes.class) {
      foreach ($line in $class.lines.line) {
        $key = "$($class.filename):$($line.number)"
        $hit = [int] $line.hits -gt 0
        $acc.Lines[$key] = [bool] $acc.Lines[$key] -or $hit
        if ($line.branch -eq 'true' -and $line.conditions) {
          foreach ($cond in $line.conditions.condition) {
            $ckey = "$($key):$($cond.number)"
            $covered = $cond.coverage -eq '100%'
            $acc.Branches[$ckey] = [bool] $acc.Branches[$ckey] -or $covered
          }
        }
      }
    }
  }
}

# ----- report ----------------------------------------------------------------------------------
$rows = foreach ($name in ($assemblies.Keys | Sort-Object)) {
  $acc = $assemblies[$name]
  $lineTotal = $acc.Lines.Count
  $lineHit = @($acc.Lines.Values | Where-Object { $_ }).Count
  $branchTotal = $acc.Branches.Count
  $branchHit = @($acc.Branches.Values | Where-Object { $_ }).Count
  $linePct = if ($lineTotal) { [math]::Round(100.0 * $lineHit / $lineTotal, 1) } else { 0 }
  $branchPct = if ($branchTotal) { [math]::Round(100.0 * $branchHit / $branchTotal, 1) } else { 0 }
  $min = if ($Require.ContainsKey($name)) { [double] $Require[$name] } else { $null }
  $status = if ($null -eq $min) { '' } elseif ($linePct -ge $min) { "ok (min $min)" } else { "BELOW $min" }
  [pscustomobject]@{ Assembly = $name; Lines = "$lineHit/$lineTotal"; 'Line %' = $linePct; 'Branch %' = $branchPct; Status = $status }
}

$rows | Format-Table -AutoSize | Out-String | Write-Host

$md = @("| Assembly | Lines | Line % | Branch % | Status |", "|---|---|---:|---:|---|")
$md += $rows | ForEach-Object { "| $($_.Assembly) | $($_.Lines) | $($_.'Line %') | $($_.'Branch %') | $($_.Status) |" }
$summary = Join-Path $Output 'coverage-summary.md'
(@("## Code coverage", "") + $md) -join "`n" | Set-Content $summary -Encoding utf8
if ($env:GITHUB_STEP_SUMMARY) { Get-Content $summary | Add-Content $env:GITHUB_STEP_SUMMARY }

$missing = @($Require.Keys | Where-Object { -not $assemblies.ContainsKey($_) })
$below = @($rows | Where-Object { $_.Status -like 'BELOW*' })
Write-Host "Coverage reports and TRX files: $Output"
$problems = @()
if ($testsFailed) { $problems += "tests failed (see $Output\*.trx)" }
if ($missing) { $problems += "no coverage data for $($missing -join ', ')" }
if ($below) { $problems += "line coverage below the minimum: " + (($below | ForEach-Object { "$($_.Assembly) $($_.'Line %')%" }) -join ', ') }
if ($problems) { throw ($problems -join '; ') }
