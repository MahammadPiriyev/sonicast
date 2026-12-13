#Requires -Version 7
<#
.SYNOPSIS
    Regenerates the Sonicast application icon and installer images from the brand mark.
.DESCRIPTION
    The mark is the five rounded bars shown in the title bar, in the brand orange on a dark disc.
    Small icon sizes are drawn on whole pixels so the bars stay sharp in the taskbar and tray.
    Outputs are committed, so this only needs to run when the mark changes.
#>
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = Resolve-Path (Join-Path $PSScriptRoot '..' '..')
$iconPath = Join-Path $root 'src/Sonicast.Desktop/Assets/sonicast.ico'
$imageDir = Join-Path $root 'packaging/windows'
$orange = [Drawing.Color]::FromArgb(255, 0xFF, 0x7A, 0x1F)
$disc = [Drawing.Color]::FromArgb(255, 0x1F, 0x21, 0x27)
$canvas = [Drawing.Color]::FromArgb(255, 0x19, 0x1B, 0x21)

# Bar width, gap and full heights in pixels for the small sizes.
$snapped = @{
    16 = @{ Width = 2; Gap = 1; Heights = 4, 8, 12, 8, 4 }
    20 = @{ Width = 2; Gap = 1; Heights = 4, 10, 14, 10, 4 }
    24 = @{ Width = 2; Gap = 2; Heights = 6, 12, 16, 12, 6 }
    32 = @{ Width = 3; Gap = 2; Heights = 8, 14, 22, 14, 8 }
    40 = @{ Width = 4; Gap = 2; Heights = 10, 18, 26, 18, 10 }
    48 = @{ Width = 4; Gap = 3; Heights = 12, 22, 32, 22, 12 }
}

function Add-Bar([Drawing.Graphics]$g, [Drawing.Brush]$brush, [float]$x, [float]$y, [float]$w, [float]$h) {
    $path = [Drawing.Drawing2D.GraphicsPath]::new()
    $path.AddArc($x, $y, $w, $w, 180, 180)
    $path.AddArc($x, $y + $h - $w, $w, $w, 0, 180)
    $path.CloseFigure()
    $g.FillPath($brush, $path)
    $path.Dispose()
}

function Add-Mark([Drawing.Graphics]$g, [float]$left, [float]$top, [int]$size) {
    $brush = [Drawing.SolidBrush]::new($orange)
    if ($snapped.ContainsKey($size)) {
        $spec = $snapped[$size]
        $total = 5 * $spec.Width + 4 * $spec.Gap
        $x = $left + [math]::Floor(($size - $total) / 2)
        foreach ($h in $spec.Heights) {
            Add-Bar $g $brush $x ($top + ($size - $h) / 2) $spec.Width $h
            $x += $spec.Width + $spec.Gap
        }
    }
    else {
        $w = $size * 0.064
        $heights = 0.23, 0.43, 0.64, 0.43, 0.23
        for ($i = 0; $i -lt 5; $i++) {
            $center = $size * (0.5 + ($i - 2) * 0.127)
            $h = $size * $heights[$i]
            Add-Bar $g $brush ($left + $center - $w / 2) ($top + ($size - $h) / 2) $w $h
        }
    }
    $brush.Dispose()
}

function New-Canvas([int]$width, [int]$height, [Drawing.Color]$fill) {
    $bitmap = [Drawing.Bitmap]::new($width, $height, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($bitmap)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear($fill)
    return $bitmap, $g
}

function Add-Disc([Drawing.Graphics]$g, [float]$left, [float]$top, [float]$size) {
    $brush = [Drawing.SolidBrush]::new($disc)
    $g.FillEllipse($brush, $left, $top, $size, $size)
    $brush.Dispose()
}

function New-IconBitmap([int]$size) {
    $bitmap, $g = New-Canvas $size $size ([Drawing.Color]::Transparent)
    Add-Disc $g 0 0 $size
    Add-Mark $g 0 0 $size
    $g.Dispose()
    return $bitmap
}

# Icon directory entry payload: a 32-bit DIB for classic sizes, PNG for the large ones.
function Get-IconImage([Drawing.Bitmap]$bitmap) {
    $stream = [IO.MemoryStream]::new()
    $size = $bitmap.Width
    if ($size -ge 128) {
        $bitmap.Save($stream, [Drawing.Imaging.ImageFormat]::Png)
        return $stream.ToArray()
    }
    $writer = [IO.BinaryWriter]::new($stream)
    $maskStride = [int]([math]::Floor(($size + 31) / 32) * 4)
    $writer.Write([int]40); $writer.Write([int]$size); $writer.Write([int]($size * 2))
    $writer.Write([int16]1); $writer.Write([int16]32); $writer.Write([int]0)
    $writer.Write([int]($size * $size * 4 + $maskStride * $size))
    $writer.Write([int]0); $writer.Write([int]0); $writer.Write([int]0); $writer.Write([int]0)
    for ($y = $size - 1; $y -ge 0; $y--) {
        for ($x = 0; $x -lt $size; $x++) {
            $p = $bitmap.GetPixel($x, $y)
            $writer.Write([byte]$p.B); $writer.Write([byte]$p.G); $writer.Write([byte]$p.R); $writer.Write([byte]$p.A)
        }
    }
    $writer.Write([byte[]]::new($maskStride * $size))
    $writer.Flush()
    return $stream.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$images = foreach ($size in $sizes) {
    $bitmap = New-IconBitmap $size
    , (Get-IconImage $bitmap)
    $bitmap.Dispose()
}

$ico = [IO.MemoryStream]::new()
$writer = [IO.BinaryWriter]::new($ico)
$writer.Write([int16]0); $writer.Write([int16]1); $writer.Write([int16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dimension = [byte]($sizes[$i] % 256)
    $writer.Write($dimension); $writer.Write($dimension); $writer.Write([byte]0); $writer.Write([byte]0)
    $writer.Write([int16]1); $writer.Write([int16]32)
    $writer.Write([int]$images[$i].Length); $writer.Write([int]$offset)
    $offset += $images[$i].Length
}
foreach ($image in $images) { $writer.Write([byte[]]$image) }
$writer.Flush()
[IO.File]::WriteAllBytes($iconPath, $ico.ToArray())

# Installer images at 100 % and 200 %. Setup picks the best match for the display scale.
foreach ($scale in 1, 2) {
    $bitmap, $g = New-Canvas (164 * $scale) (314 * $scale) $canvas
    Add-Disc $g (34 * $scale) (84 * $scale) (96 * $scale)
    Add-Mark $g (34 * $scale) (84 * $scale) (96 * $scale)
    $font = [Drawing.Font]::new('Segoe UI Semibold', 22 * $scale, [Drawing.GraphicsUnit]::Pixel)
    $small = [Drawing.Font]::new('Segoe UI', 11 * $scale, [Drawing.GraphicsUnit]::Pixel)
    $format = [Drawing.StringFormat]::new()
    $format.Alignment = 'Center'
    $g.TextRenderingHint = 'AntiAliasGridFit'
    $ink = [Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(0xF1, 0xF2, 0xF4))
    $muted = [Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(0x9A, 0xA0, 0xAC))
    $g.DrawString('Sonicast', $font, $ink, [Drawing.RectangleF]::new(0, 196 * $scale, 164 * $scale, 32 * $scale), $format)
    $g.DrawString("One stream. Multiple devices.", $small, $muted,
        [Drawing.RectangleF]::new(0, 228 * $scale, 164 * $scale, 20 * $scale), $format)
    $g.Dispose()
    $flat = $bitmap.Clone([Drawing.Rectangle]::new(0, 0, $bitmap.Width, $bitmap.Height), [Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $flat.Save((Join-Path $imageDir "wizard-$($scale)00.bmp"), [Drawing.Imaging.ImageFormat]::Bmp)
    $flat.Dispose(); $bitmap.Dispose()

    $bitmap = New-IconBitmap (64 * $scale)
    $bitmap.Save((Join-Path $imageDir "wizard-small-$($scale)00.png"), [Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
}

"Wrote $iconPath and installer images to $imageDir"
