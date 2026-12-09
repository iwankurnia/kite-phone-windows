<#
.SYNOPSIS
  Draws KiteOS Phone's icon (src\KitePhone\Assets\KitePhone.ico and KitePhone.png): a white circle with one bold
  gradient phone glyph, the look of the app icon family (Files, Gallery, Weather, Music, Video).
  Run once after changing the drawing; the result is kept in git.
#>
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$assets = Join-Path $PSScriptRoot '..\src\KitePhone\Assets'
New-Item -ItemType Directory -Force $assets | Out-Null

function New-IconBitmap([int]$size) {
    $s = $size / 256.0
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'
    # white circle with a soft edge line so it reads on white taskbars too
    $g.FillEllipse([System.Drawing.Brushes]::White, 6 * $s, 6 * $s, 244 * $s, 244 * $s)
    $edge = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(40, 0, 0, 0)), ([Math]::Max(1, 2 * $s))
    $g.DrawEllipse($edge, 6 * $s, 6 * $s, 244 * $s, 244 * $s)
    # the phone: a rounded body with a gradient from KiteOS blue to violet
    $x = 84 * $s; $y = 46 * $s; $w = 88 * $s; $h = 164 * $s; $r = 22 * $s
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($x, $y, 2 * $r, 2 * $r, 180, 90)
    $path.AddArc($x + $w - 2 * $r, $y, 2 * $r, 2 * $r, 270, 90)
    $path.AddArc($x + $w - 2 * $r, $y + $h - 2 * $r, 2 * $r, 2 * $r, 0, 90)
    $path.AddArc($x, $y + $h - 2 * $r, 2 * $r, 2 * $r, 90, 90)
    $path.CloseFigure()
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF $x, $y),
        (New-Object System.Drawing.PointF ($x + $w), ($y + $h)),
        ([System.Drawing.Color]::FromArgb(255, 0, 120, 212)), ([System.Drawing.Color]::FromArgb(255, 122, 76, 230))
    $g.FillPath($grad, $path)
    # the screen, cut out in white, and a punch-hole camera
    $sx = $x + 10 * $s; $sy = $y + 22 * $s; $sw = $w - 20 * $s; $sh = $h - 44 * $s
    if ($size -ge 32) {
        $g.FillRectangle([System.Drawing.Brushes]::White, $sx, $sy, $sw, $sh)
        $dot = 8 * $s
        $g.FillEllipse([System.Drawing.Brushes]::White, $x + $w / 2 - $dot / 2, $y + 8 * $s, $dot, $dot)
        # a window on the screen: the phone's app, shown on the computer
        $win = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0, 120, 212))
        $g.FillRectangle($win, $sx + 10 * $s, $sy + 22 * $s, $sw - 20 * $s, 12 * $s)
        $light = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(70, 0, 120, 212))
        $g.FillRectangle($light, $sx + 10 * $s, $sy + 34 * $s, $sw - 20 * $s, 50 * $s)
    } else {
        $g.FillRectangle([System.Drawing.Brushes]::White, $sx, $sy, $sw, $sh)
    }
    $g.Dispose()
    return $bmp
}

$sizes = 256, 64, 48, 32, 24, 16
$pngs = @()
foreach ($size in $sizes) {
    $bmp = New-IconBitmap $size
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    if ($size -eq 256) { $bmp.Save((Join-Path $assets 'KitePhone.png'), [System.Drawing.Imaging.ImageFormat]::Png) }
    $bmp.Dispose()
    $pngs += , $ms.ToArray()
}

# ICO with PNG-compressed entries
$out = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter $out
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $d = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $bw.Write([byte]$d); $bw.Write([byte]$d); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$pngs[$i].Length); $bw.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $bw.Write($p) }
$bw.Flush()
[IO.File]::WriteAllBytes((Join-Path $assets 'KitePhone.ico'), $out.ToArray())
Write-Host "Icon written to $assets"
