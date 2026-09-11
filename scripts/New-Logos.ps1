<#
.SYNOPSIS
  Regenerates the MSIX logo set in src/Organizer.App/Assets from the app icon design
  (blue rounded square, white "O") so every size is drawn crisply instead of scaled.

.NOTES
  Tiles and the splash screen are drawn without the blue square: the manifest's BackgroundColor
  (#0078D4) shows through, which is how Start tiles are meant to look. The small logos
  (Square44x44, targetsize-*, StoreLogo) include the square because they are shown unplated in
  the taskbar, Start list and installer.
#>
[CmdletBinding()]
param([string] $AssetsDir = (Join-Path $PSScriptRoot '..\src\Organizer.App\Assets'))

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$AssetsDir = (Resolve-Path $AssetsDir).Path
$blue = [System.Drawing.Color]::FromArgb(255, 0, 120, 212)

function New-Canvas([int] $w, [int] $h) {
  $bmp = New-Object System.Drawing.Bitmap $w, $h, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
  $g.Clear([System.Drawing.Color]::Transparent)
  @($bmp, $g)
}

# The "O": an ellipse ring, slightly taller than wide, like the .ico.
function Draw-Ring($g, [double] $cx, [double] $cy, [double] $size) {
  $w = $size * 0.42; $h = $size * 0.44; $stroke = $size * 0.10
  $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), ([single] $stroke)
  $g.DrawEllipse($pen, [single] ($cx - $w / 2 + $stroke / 2), [single] ($cy - $h / 2 + $stroke / 2), [single] ($w - $stroke), [single] ($h - $stroke))
  $pen.Dispose()
}

function Draw-Square($g, [double] $x, [double] $y, [double] $size) {
  $r = $size * 0.16; $d = $r * 2
  $path = New-Object System.Drawing.Drawing2D.GraphicsPath
  $path.AddArc([single] $x, [single] $y, [single] $d, [single] $d, 180, 90)
  $path.AddArc([single] ($x + $size - $d), [single] $y, [single] $d, [single] $d, 270, 90)
  $path.AddArc([single] ($x + $size - $d), [single] ($y + $size - $d), [single] $d, [single] $d, 0, 90)
  $path.AddArc([single] $x, [single] ($y + $size - $d), [single] $d, [single] $d, 90, 90)
  $path.CloseFigure()
  $brush = New-Object System.Drawing.SolidBrush $blue
  $g.FillPath($brush, $path)
  $brush.Dispose(); $path.Dispose()
}

function Save($bmp, [string] $name) {
  $path = Join-Path $AssetsDir $name
  $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
  Write-Host ("  {0,-52} {1}x{2}" -f $name, $bmp.Width, $bmp.Height)
  $bmp.Dispose()
}

# Full icon (square + ring) filling the canvas.
function New-Icon([int] $size, [string] $name) {
  $bmp, $g = New-Canvas $size $size
  Draw-Square $g 0 0 $size
  Draw-Ring $g ($size / 2) ($size / 2) $size
  $g.Dispose(); Save $bmp $name
}

# Ring only, centred, on a transparent canvas (tile / splash).
function New-Tile([int] $w, [int] $h, [double] $glyph, [string] $name) {
  $bmp, $g = New-Canvas $w $h
  Draw-Ring $g ($w / 2) ($h / 2) $glyph
  $g.Dispose(); Save $bmp $name
}

Write-Host "Writing logos to $AssetsDir"
foreach ($scale in 100, 125, 150, 200, 400) {
  $f = $scale / 100
  New-Icon ([int] (44 * $f)) "Square44x44Logo.scale-$scale.png"
  New-Tile ([int] (150 * $f)) ([int] (150 * $f)) (150 * $f) "Square150x150Logo.scale-$scale.png"
  New-Tile ([int] (310 * $f)) ([int] (150 * $f)) (150 * $f) "Wide310x150Logo.scale-$scale.png"
  New-Tile ([int] (310 * $f)) ([int] (310 * $f)) (310 * $f) "LargeTile.scale-$scale.png"
  New-Tile ([int] (620 * $f)) ([int] (300 * $f)) (200 * $f) "SplashScreen.scale-$scale.png"
  New-Icon ([int] (71 * $f)) "SmallTile.scale-$scale.png"
  New-Icon ([int] (50 * $f)) "StoreLogo.scale-$scale.png"
}
foreach ($t in 16, 20, 24, 30, 32, 36, 40, 48, 64, 256) {
  New-Icon $t "Square44x44Logo.targetsize-$t.png"
  New-Icon $t "Square44x44Logo.targetsize-${t}_altform-unplated.png"
}
Write-Host 'Done.'
