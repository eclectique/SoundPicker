<#
.SYNOPSIS
  Draws the SoundPicker icon (a speaker on a green tile) and writes it as a multi-size .ico.
  Sizes up to 64 px are stored as 32-bit bitmaps, 256 px as PNG, which is what Windows expects.
#>
param([Parameter(Mandatory)][string]$Path)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function New-IconBitmap([int]$size) {
    $s = [single]$size
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality

    $m = $s * 0.04; $w = $s - 2 * $m; $d = $s * 0.44
    $tile = New-Object System.Drawing.Drawing2D.GraphicsPath
    $tile.AddArc($m, $m, $d, $d, 180, 90)
    $tile.AddArc($m + $w - $d, $m, $d, $d, 270, 90)
    $tile.AddArc($m + $w - $d, $m + $w - $d, $d, $d, 0, 90)
    $tile.AddArc($m, $m + $w - $d, $d, $d, 90, 90)
    $tile.CloseFigure()
    $fill = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF 0, 0), (New-Object System.Drawing.PointF 0, $s),
        ([System.Drawing.Color]::FromArgb(255, 46, 170, 96)), ([System.Drawing.Color]::FromArgb(255, 15, 123, 15))
    $g.FillPath($fill, $tile)

    $speaker = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF ($s * 0.18), ($s * 0.39)),
        (New-Object System.Drawing.PointF ($s * 0.31), ($s * 0.39)),
        (New-Object System.Drawing.PointF ($s * 0.48), ($s * 0.23)),
        (New-Object System.Drawing.PointF ($s * 0.48), ($s * 0.77)),
        (New-Object System.Drawing.PointF ($s * 0.31), ($s * 0.61)),
        (New-Object System.Drawing.PointF ($s * 0.18), ($s * 0.61)))
    $g.FillPolygon([System.Drawing.Brushes]::White, $speaker)

    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), ([single][Math]::Max(1.2, $s * 0.075))
    $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $g.DrawArc($pen, $s * 0.37, $s * 0.36, $s * 0.28, $s * 0.28, -50, 100)
    if ($size -ge 20) { $g.DrawArc($pen, $s * 0.27, $s * 0.24, $s * 0.52, $s * 0.52, -50, 100) }
    $g.Dispose()
    $bmp
}

function Get-DibBytes($bmp) {
    $w = $bmp.Width; $h = $bmp.Height
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter $ms
    $bw.Write([uint32]40); $bw.Write([int32]$w); $bw.Write([int32]($h * 2))
    $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]0); $bw.Write([uint32]0)
    $bw.Write([int32]0); $bw.Write([int32]0); $bw.Write([uint32]0); $bw.Write([uint32]0)
    for ($y = $h - 1; $y -ge 0; $y--) {
        for ($x = 0; $x -lt $w; $x++) {
            $c = $bmp.GetPixel($x, $y)
            $bw.Write([byte]$c.B); $bw.Write([byte]$c.G); $bw.Write([byte]$c.R); $bw.Write([byte]$c.A)
        }
    }
    $bw.Write((New-Object byte[] ([int]([Math]::Ceiling($w / 32.0) * 4) * $h)))   # empty AND mask
    $bw.Flush()
    , $ms.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$frames = @()
foreach ($size in $sizes) {
    $bmp = New-IconBitmap $size
    if ($size -ge 256) {
        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $frames += , $ms.ToArray()
    }
    else { $frames += , (Get-DibBytes $bmp) }
    $bmp.Dispose()
}

$fs = [System.IO.File]::Create($Path)
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dim = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$frames[$i].Length); $bw.Write([uint32]$offset)
    $offset += $frames[$i].Length
}
foreach ($frame in $frames) { $bw.Write([byte[]]$frame) }
$bw.Close()
