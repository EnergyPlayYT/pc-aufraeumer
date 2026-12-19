# Zeichnet das Logo (Glaskugel mit Flüssigkeit) in allen Größen und speichert Logo.ico und Logo.png.
param([string]$Preview)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase

function Color($hex) { [Windows.Media.ColorConverter]::ConvertFromString($hex) }
function Gradient($from, $to) { New-Object Windows.Media.LinearGradientBrush (Color $from), (Color $to), 90 }

function Render([int]$size) {
  $visual = New-Object Windows.Media.DrawingVisual
  $dc = $visual.RenderOpen()
  $dc.PushTransform((New-Object Windows.Media.ScaleTransform ($size / 256), ($size / 256)))
  $center = New-Object Windows.Point 128, 128
  # Kleine Symbole brauchen einen kräftigeren Rand und weniger Details.
  $small = $size -le 32
  $rim = if ($small) { 20 } else { 10 }
  $radius = 124 - $rim / 2
  $ball = New-Object Windows.Media.EllipseGeometry $center, $radius, $radius

  $dc.DrawGeometry((Gradient '#FF17343B' '#FF071519'), $null, $ball)
  $dc.PushClip($ball)
  if (-not $small) {
    $dc.DrawGeometry((Gradient '#FF2F7FD0' '#FF1A4C8C'), $null, [Windows.Media.Geometry]::Parse('M0,132 C50,164 92,160 136,126 C180,92 216,96 256,122 L256,256 L0,256 Z'))
  }
  $dc.DrawGeometry((Gradient '#FF8CFBE8' '#FF12907F'), $null, [Windows.Media.Geometry]::Parse('M0,126 C44,88 88,96 128,130 C168,164 212,168 256,134 L256,256 L0,256 Z'))
  if (-not $small) {
    $dc.DrawEllipse((Gradient '#A0FFFFFF' '#00FFFFFF'), $null, (New-Object Windows.Point 128, 54), 62, 28)
  }
  $dc.Pop()
  $dc.DrawGeometry($null, (New-Object Windows.Media.Pen (Gradient '#FFE6FFFB' '#FF39CDBD'), $rim), $ball)
  $dc.Pop()
  $dc.Close()
  $bitmap = New-Object Windows.Media.Imaging.RenderTargetBitmap $size, $size, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
  $bitmap.Render($visual)
  $encoder = New-Object Windows.Media.Imaging.PngBitmapEncoder
  $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
  $stream = New-Object IO.MemoryStream
  $encoder.Save($stream)
  , $stream.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$images = @{}
foreach ($s in $sizes) { $images[$s] = Render $s }

$file = New-Object IO.MemoryStream
$w = New-Object IO.BinaryWriter $file
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
foreach ($s in $sizes) {
  $w.Write([byte]($s % 256)); $w.Write([byte]($s % 256)); $w.Write([uint16]0)   # 0 steht für 256
  $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$images[$s].Length); $w.Write([uint32]$offset)
  $offset += $images[$s].Length
}
foreach ($s in $sizes) { $w.Write([byte[]]$images[$s]) }
[IO.File]::WriteAllBytes("$PSScriptRoot\Logo.ico", $file.ToArray())
[IO.File]::WriteAllBytes("$PSScriptRoot\Logo.png", $images[256])   # für die README

if ($Preview) {
  # Alle Größen nebeneinander, oben auf dunklem, unten auf hellem Grund
  $visual = New-Object Windows.Media.DrawingVisual
  $dc = $visual.RenderOpen()
  $dc.DrawRectangle([Windows.Media.Brushes]::Black, $null, (New-Object Windows.Rect 0, 0, 720, 280))
  $dc.DrawRectangle([Windows.Media.Brushes]::WhiteSmoke, $null, (New-Object Windows.Rect 0, 280, 720, 280))
  foreach ($top in 12, 292) {
    $x = 12
    foreach ($s in 256, 128, 64, 48, 32, 24, 16) {
      $image = [Windows.Media.Imaging.BitmapFrame]::Create((New-Object IO.MemoryStream (, [byte[]]$images[$s])))
      $dc.DrawImage($image, (New-Object Windows.Rect $x, $top, $s, $s)); $x += $s + 16
    }
  }
  $dc.Close()
  $bitmap = New-Object Windows.Media.Imaging.RenderTargetBitmap 720, 560, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
  $bitmap.Render($visual)
  $encoder = New-Object Windows.Media.Imaging.PngBitmapEncoder
  $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
  $out = [IO.File]::Create($Preview); $encoder.Save($out); $out.Close()
}
