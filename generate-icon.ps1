$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

$sizes = @(16, 24, 32, 48, 64, 256)
$pngFrames = New-Object System.Collections.Generic.List[byte[]]

foreach ($size in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    $s = [float]$size / 64.0
    $bgBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 18, 18, 22))
    $borderPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 58, 58, 72), [Math]::Max(1.0, 2.5 * $s))
    $accentBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 76, 154, 255))
    $whiteBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)

    $pad = 3.0 * $s
    $diam = $size - ($pad * 2.0)
    $g.FillEllipse($bgBrush, $pad, $pad, $diam, $diam)
    $g.DrawEllipse($borderPen, $pad, $pad, $diam, $diam)

    $ys = @(21.0, 32.0, 43.0)
    $widths = @(24.0, 20.0, 24.0)

    for ($i = 0; $i -lt $ys.Length; $i++) {
        $cy = $ys[$i] * $s
        $dotR = [Math]::Max(1.0, 3.1 * $s)
        $g.FillEllipse($accentBrush, (19.0 * $s) - $dotR, $cy - $dotR, $dotR * 2.0, $dotR * 2.0)

        $barH = [Math]::Max(1.5, 4.8 * $s)
        $barW = $widths[$i] * $s
        $g.FillRectangle($whiteBrush, 26.0 * $s, $cy - ($barH / 2.0), $barW, $barH)
    }

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngFrames.Add($ms.ToArray())

    $ms.Dispose()
    $bgBrush.Dispose()
    $borderPen.Dispose()
    $accentBrush.Dispose()
    $whiteBrush.Dispose()
    $g.Dispose()
    $bmp.Dispose()
}

$outPath = Join-Path $PSScriptRoot "app.ico"
$fs = [System.IO.File]::Create($outPath)
$bw = New-Object System.IO.BinaryWriter($fs)

# ICONDIR
$bw.Write([uint16]0)
$bw.Write([uint16]1)
$bw.Write([uint16]$sizes.Length)

$offset = 6 + (16 * $sizes.Length)
for ($i = 0; $i -lt $sizes.Length; $i++) {
    $sz = $sizes[$i]
    $bytes = $pngFrames[$i]
    $bw.Write([byte]($(if ($sz -ge 256) { 0 } else { $sz })))
    $bw.Write([byte]($(if ($sz -ge 256) { 0 } else { $sz })))
    $bw.Write([byte]0)
    $bw.Write([byte]0)
    $bw.Write([uint16]1)
    $bw.Write([uint16]32)
    $bw.Write([uint32]$bytes.Length)
    $bw.Write([uint32]$offset)
    $offset += $bytes.Length
}

foreach ($bytes in $pngFrames) {
    $bw.Write($bytes)
}

$bw.Dispose()
$fs.Dispose()
Write-Host "app.ico created: $outPath"