<#
.SYNOPSIS
  Draws KiteOS Phone's icon (src\KitePhone\Assets\KitePhone.ico and KitePhone.png): a phone in front of an app
  window, KiteOS's own drawing (kite-shell's icons/KiteOS/scalable/apps/kite-phone.svg, kite-phone 1.3.14; owner,
  2026-12-15: every app's icon in the style of Start and Task view). The SVG's paths and colours as a WPF drawing, so
  nothing has to be installed. Run once after changing the drawing; the result is kept in git.
#>
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase, PresentationFramework
$assets = Join-Path $PSScriptRoot '..\src\KitePhone\Assets'
New-Item -ItemType Directory -Force $assets | Out-Null

$window = 'M34.5 32H63.5A6.5 6.5 0 0 1 70 38.5V63.5A6.5 6.5 0 0 1 63.5 70H34.5A6.5 6.5 0 0 1 28 63.5V38.5A6.5 6.5 0 0 1 34.5 32Z'
$phone = 'M58.5 28H71.5A7.5 7.5 0 0 1 79 35.5V72.5A7.5 7.5 0 0 1 71.5 80H58.5A7.5 7.5 0 0 1 51 72.5V35.5A7.5 7.5 0 0 1 58.5 28Z'
$bar = 'M60.5 70.2L69.5 70.2A1.8 1.8 0 0 1 69.5 73.8L60.5 73.8A1.8 1.8 0 0 1 60.5 70.2Z'
$title = 'M35.5 38.7L42 38.7A1.8 1.8 0 0 1 42 42.3L35.5 42.3A1.8 1.8 0 0 1 35.5 38.7Z'

function Gradient($x1, $y1, $x2, $y2, $from, $to, $end = 1) {
    "<LinearGradientBrush MappingMode='Absolute' StartPoint='$x1,$y1' EndPoint='$x2,$y2'>" +
    "<GradientStop Offset='0' Color='$from'/><GradientStop Offset='$end' Color='$to'/></LinearGradientBrush>"
}
function Fill($path, $brush) {
    "<GeometryDrawing Geometry='$path'><GeometryDrawing.Brush>$brush</GeometryDrawing.Brush></GeometryDrawing>"
}
# a line along the inside of CLIP
function Line($path, $clip, $width, $brush) {
    "<DrawingGroup ClipGeometry='$clip'><GeometryDrawing Geometry='$path'><GeometryDrawing.Pen>" +
    "<Pen Thickness='$width' LineJoin='Round'><Pen.Brush>$brush</Pen.Brush></Pen>" +
    "</GeometryDrawing.Pen></GeometryDrawing></DrawingGroup>"
}
$white = "<SolidColorBrush Color='#FFFFFF'/>"
$shade = "<SolidColorBrush Color='#1F2633'/>"
$xaml = "<DrawingGroup xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" +
    "<DrawingGroup Opacity='0.31'><DrawingGroup.Transform><TranslateTransform Y='1.615'/></DrawingGroup.Transform>" +
    (Fill $window $shade) + (Fill $phone $shade) + '</DrawingGroup>' +
    (Fill $window (Gradient 28 32 70 70 '#95C6F1' '#8BA5E5')) +
    (Line $window $window 3.4 (Gradient 28 32 42.7 70 '#BFFFFFFF' '#00FFFFFF' 0.6)) +
    (Line $phone $window 5 $white) + (Fill $phone $white) +
    (Fill $phone (Gradient 51 28 79 80 '#3F97E6' '#2C5CD0')) +
    (Line $phone $phone 3.4 (Gradient 51 28 60.8 80 '#BFFFFFFF' '#00FFFFFF' 0.6)) +
    (Fill $bar $white) + (Fill $title $white) + '</DrawingGroup>'
$drawing = [System.Windows.Markup.XamlReader]::Parse($xaml)

function New-Png([int]$size) {
    $visual = New-Object System.Windows.Media.DrawingVisual
    $dc = $visual.RenderOpen()
    $k = $size / 64.0
    # the SVG's own transform: 1.2 times round its middle (54, 54), on a 64 unit square
    $dc.PushTransform((New-Object System.Windows.Media.MatrixTransform (1.2 * $k), 0, 0, (1.2 * $k),
        ((32 - 1.2 * 54) * $k), ((32 - 1.2 * 54) * $k)))
    $dc.DrawDrawing($drawing)
    $dc.Close()
    $bmp = New-Object System.Windows.Media.Imaging.RenderTargetBitmap $size, $size, 96, 96, ([System.Windows.Media.PixelFormats]::Pbgra32)
    $bmp.Render($visual)
    $enc = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
    $enc.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bmp))
    $ms = New-Object System.IO.MemoryStream
    $enc.Save($ms)
    return , $ms.ToArray()
}

# every size Windows asks for at 100 to 250 %, so none is stretched
$sizes = 256, 128, 96, 80, 64, 48, 40, 32, 24, 20, 16
$pngs = @()
foreach ($size in $sizes) { $pngs += , (New-Png $size) }
[IO.File]::WriteAllBytes((Join-Path $assets 'KitePhone.png'), $pngs[0])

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
