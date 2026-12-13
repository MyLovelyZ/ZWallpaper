# Draws the ZWallpaper app icon and writes a multi-size .ico (BMP frames <= 64 px, PNG frame at 256 px).
# Usage: pwsh tools/make-icon.ps1 [-Out src/ZWallpaper.App/Assets/zwallpaper.ico]
param(
    [string]$Out = "$PSScriptRoot/../src/ZWallpaper.App/Assets/zwallpaper.ico",
    [string]$Preview  # optional: also save a 256 px PNG here, for eyeballing
)

Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

function New-IconBitmap([int]$size) {
    $bmp = [System.Drawing.Bitmap]::new($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    # Rounded square with a violet -> blue gradient
    $m = [float]([Math]::Max(0.5, $size * 0.04))
    $s = [float]($size - 2 * $m)
    $r = [float]($s * 0.24)
    $path = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $path.AddArc($m, $m, 2 * $r, 2 * $r, 180, 90)
    $path.AddArc($m + $s - 2 * $r, $m, 2 * $r, 2 * $r, 270, 90)
    $path.AddArc($m + $s - 2 * $r, $m + $s - 2 * $r, 2 * $r, 2 * $r, 0, 90)
    $path.AddArc($m, $m + $s - 2 * $r, 2 * $r, 2 * $r, 90, 90)
    $path.CloseFigure()
    $rect = [System.Drawing.RectangleF]::new($m, $m, $s, $s)
    $brush = [System.Drawing.Drawing2D.LinearGradientBrush]::new(
        $rect, [System.Drawing.Color]::FromArgb(255, 139, 61, 255), [System.Drawing.Color]::FromArgb(255, 37, 99, 235), 45.0)
    $g.FillPath($brush, $path)

    # A bold white "Z"
    $pen = [System.Drawing.Pen]::new([System.Drawing.Color]::White, [float]($size * 0.13))
    $pen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $a = [float]($size * 0.31); $b = [float]($size * 0.69)
    $pts = [System.Drawing.PointF[]]@(
        [System.Drawing.PointF]::new($a, $a), [System.Drawing.PointF]::new($b, $a),
        [System.Drawing.PointF]::new($a, $b), [System.Drawing.PointF]::new($b, $b))
    $g.DrawLines($pen, $pts)

    $g.Dispose()
    return $bmp
}

function Get-DibBytes([System.Drawing.Bitmap]$bmp) {
    $size = $bmp.Width
    $data = $bmp.LockBits([System.Drawing.Rectangle]::new(0, 0, $size, $size),
        [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $stride = $data.Stride
    $pixels = [byte[]]::new($stride * $size)
    [System.Runtime.InteropServices.Marshal]::Copy($data.Scan0, $pixels, 0, $pixels.Length)
    $bmp.UnlockBits($data)

    $maskRow = [int]([Math]::Ceiling($size / 32.0) * 4)
    $ms = [System.IO.MemoryStream]::new()
    $w = [System.IO.BinaryWriter]::new($ms)
    # BITMAPINFOHEADER (height is doubled: XOR image + AND mask)
    $w.Write([int]40); $w.Write([int]$size); $w.Write([int]($size * 2))
    $w.Write([int16]1); $w.Write([int16]32); $w.Write([int]0)
    $w.Write([int]($size * $size * 4 + $maskRow * $size))
    $w.Write([int]0); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0)
    for ($y = $size - 1; $y -ge 0; $y--) { $w.Write($pixels, $y * $stride, $size * 4) }   # bottom-up BGRA
    $w.Write([byte[]]::new($maskRow * $size))                                                # AND mask (alpha wins)
    $w.Flush()
    return , $ms.ToArray()   # leading comma: return the byte[] as one object, don't unroll it
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$frames = foreach ($sz in $sizes) {
    $bmp = New-IconBitmap $sz
    if ($sz -ge 256) {
        $png = [System.IO.MemoryStream]::new()
        $bmp.Save($png, [System.Drawing.Imaging.ImageFormat]::Png)
        , [byte[]]$png.ToArray()
    } else {
        , [byte[]](Get-DibBytes $bmp)
    }
    $bmp.Dispose()
}

$ico = [System.IO.MemoryStream]::new()
$w = [System.IO.BinaryWriter]::new($ico)
$w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]$sizes.Count)    # ICONDIR
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {                                   # ICONDIRENTRY
    $dim = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([int16]1); $w.Write([int16]32)
    $w.Write([int]$frames[$i].Length); $w.Write([int]$offset)
    $offset += $frames[$i].Length
}
foreach ($f in $frames) { $w.Write([byte[]]$f) }
$w.Flush()

$full = [System.IO.Path]::GetFullPath($Out)
[System.IO.File]::WriteAllBytes($full, $ico.ToArray())
"Wrote $full ($($ico.Length) bytes)"

if ($Preview) {
    $bmp = New-IconBitmap 256
    $bmp.Save([System.IO.Path]::GetFullPath($Preview), [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}
