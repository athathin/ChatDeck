# Draws ChatDeck's icon (a purple speech bubble filling the icon, with three warm dots) as icon-256.png + a multi-size icon.ico.
param([string]$Out = (Join-Path $PSScriptRoot '..\ChatDeck\Assets'))
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

function New-Frame([int]$s) {
  $bmp = New-Object System.Drawing.Bitmap $s, $s
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'; $g.Clear([System.Drawing.Color]::Transparent)
  $f = $s / 256.0
  # the bubble: a rounded box with a tail at the bottom left (fills the icon, like HomeDeck's house)
  $x = 8 * $f; $y = 18 * $f; $w = 240 * $f; $h = 176 * $f; $r = 52 * $f
  $path = New-Object System.Drawing.Drawing2D.GraphicsPath
  $path.AddArc([float]$x, [float]$y, [float]($r * 2), [float]($r * 2), 180, 90)
  $path.AddArc([float]($x + $w - $r * 2), [float]$y, [float]($r * 2), [float]($r * 2), 270, 90)
  $path.AddArc([float]($x + $w - $r * 2), [float]($y + $h - $r * 2), [float]($r * 2), [float]($r * 2), 0, 90)
  $path.AddLine([float]($x + $w - $r), [float]($y + $h), [float](104 * $f), [float]($y + $h))
  $path.AddLine([float](104 * $f), [float]($y + $h), [float](44 * $f), [float](246 * $f))
  $path.AddLine([float](44 * $f), [float](246 * $f), [float](58 * $f), [float]($y + $h))
  $path.AddArc([float]$x, [float]($y + $h - $r * 2), [float]($r * 2), [float]($r * 2), 90, 90)
  $path.CloseFigure()
  $p0 = New-Object System.Drawing.PointF 0, 0
  $p1 = New-Object System.Drawing.PointF 0, ([float](256 * $f))
  $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush $p0, $p1, ([System.Drawing.Color]::FromArgb(255, 0x9A, 0x82, 0xFF)), ([System.Drawing.Color]::FromArgb(255, 0x62, 0x3F, 0xF0))
  $g.FillPath($grad, $path)
  # three warm dots (a reply being written)
  $warm = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0xFF, 0xD3, 0x6E))
  $d = 38 * $f; $cy = ($y + $h / 2) - $d / 2
  foreach ($cx in 74, 128, 182) { $g.FillEllipse($warm, [float]($cx * $f - $d / 2), [float]$cy, [float]$d, [float]$d) }
  $g.Dispose(); $bmp
}

$big = New-Frame 256; $big.Save((Join-Path $Out 'icon-256.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = foreach ($s in $sizes) { $ms = New-Object IO.MemoryStream; (New-Frame $s).Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); ,$ms.ToArray() }
$fs = [IO.File]::Create((Join-Path $Out 'icon.ico')); $w = New-Object IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $d = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
  $w.Write([byte]$d); $w.Write([byte]$d); $w.Write([byte]0); $w.Write([byte]0); $w.Write([uint16]1); $w.Write([uint16]32)
  $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset); $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Close()
"icon written to $Out"
