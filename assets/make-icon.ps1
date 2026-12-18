# Draws TouchPanel's icon (assets\TouchPanel.ico): a dark cut-corner panel with corner brackets and three LED meter
# bars, in the app's colours. Each size is drawn on its own (not scaled down), so small sizes stay crisp.
#   powershell -ExecutionPolicy Bypass -File assets\make-icon.ps1
Add-Type -AssemblyName System.Drawing
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$accent = [System.Drawing.Color]::FromArgb(255, 92, 184, 255)
$light  = [System.Drawing.Color]::FromArgb(255, 216, 240, 255)
$pngs = @()
foreach ($s in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.Clear([System.Drawing.Color]::Transparent)
    $u = $s / 16.0                                    # one "pixel" of the 16 px design
    $m = [Math]::Max(0.5, $u * 0.5); $cut = $s * 0.22
    # panel: cut corners top-right and bottom-left
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $pts = @(
        (New-Object System.Drawing.PointF($m, $m)), (New-Object System.Drawing.PointF(($s - $m - $cut), $m)),
        (New-Object System.Drawing.PointF(($s - $m), ($m + $cut))), (New-Object System.Drawing.PointF(($s - $m), ($s - $m))),
        (New-Object System.Drawing.PointF(($m + $cut), ($s - $m))), (New-Object System.Drawing.PointF($m, ($s - $m - $cut))))
    $p.AddPolygon([System.Drawing.PointF[]]$pts)
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush ((New-Object System.Drawing.PointF(0, 0)), (New-Object System.Drawing.PointF(0, $s)),
        [System.Drawing.Color]::FromArgb(255, 20, 34, 58), [System.Drawing.Color]::FromArgb(255, 6, 11, 20))
    $g.FillPath($bg, $p)
    $edge = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(110, 128, 176, 255)), ([Math]::Max(1, $s * 0.014))
    $g.DrawPath($edge, $p)
    # corner brackets (top-left, bottom-right)
    if ($s -ge 24) {
        $bw = [Math]::Max(1.5, $s * 0.036); $bl = $s * 0.26; $o = $m + $bw / 2
        $pen = New-Object System.Drawing.Pen $accent, $bw
        $g.DrawLines($pen, [System.Drawing.PointF[]]@((New-Object System.Drawing.PointF($o, ($o + $bl))), (New-Object System.Drawing.PointF($o, $o)), (New-Object System.Drawing.PointF(($o + $bl), $o))))
        $e = $s - $o
        $g.DrawLines($pen, [System.Drawing.PointF[]]@((New-Object System.Drawing.PointF($e, ($e - $bl))), (New-Object System.Drawing.PointF($e, $e)), (New-Object System.Drawing.PointF(($e - $bl), $e))))
    }
    # three meter bars, segmented at larger sizes
    $heights = 0.42, 0.66, 0.52
    $barW = $s * 0.14; $gap = $s * 0.075; $x0 = ($s - (3 * $barW + 2 * $gap)) / 2; $bottom = $s * 0.78; $maxH = $s * 0.58
    for ($i = 0; $i -lt 3; $i++) {
        $h = $maxH * $heights[$i]; $x = $x0 + $i * ($barW + $gap); $top = $bottom - $h
        $br = New-Object System.Drawing.Drawing2D.LinearGradientBrush ((New-Object System.Drawing.PointF(0, $bottom)), (New-Object System.Drawing.PointF(0, ($top - 1))), $accent, $light)
        if ($s -ge 48) {
            $seg = [Math]::Max(2, $s * 0.045); $sp = [Math]::Max(1, $s * 0.02)
            for ($y = $bottom - $seg; $y -ge $top - 0.5; $y -= ($seg + $sp)) { $g.FillRectangle($br, [float]$x, [float]$y, [float]$barW, [float]$seg) }
        } else { $g.FillRectangle($br, [float]$x, [float]$top, [float]$barW, [float]$h) }
    }
    $g.Dispose()
    if ($s -ge 256) { $ms = New-Object System.IO.MemoryStream; $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $pngs += , $ms.ToArray() }
    else {
        # classic icon entry: BITMAPINFOHEADER + 32-bit BGRA rows bottom-up + 1-bit AND mask (all 0: alpha decides)
        $ms = New-Object System.IO.MemoryStream; $bw = New-Object System.IO.BinaryWriter $ms
        $bw.Write([uint32]40); $bw.Write([int32]$s); $bw.Write([int32]($s * 2)); $bw.Write([uint16]1); $bw.Write([uint16]32)
        $bw.Write([uint32]0); $bw.Write([uint32]0); $bw.Write([int32]0); $bw.Write([int32]0); $bw.Write([uint32]0); $bw.Write([uint32]0)
        for ($y = $s - 1; $y -ge 0; $y--) { for ($x = 0; $x -lt $s; $x++) { $c = $bmp.GetPixel($x, $y); $bw.Write([byte]$c.B); $bw.Write([byte]$c.G); $bw.Write([byte]$c.R); $bw.Write([byte]$c.A) } }
        $maskRow = [int]([Math]::Ceiling($s / 32.0) * 4); $bw.Write((New-Object byte[] ($maskRow * $s)))
        $bw.Flush(); $pngs += , $ms.ToArray()
        if ($s -eq 64) { $ms2 = New-Object System.IO.MemoryStream; $bmp.Save($ms2, [System.Drawing.Imaging.ImageFormat]::Png); $preview64 = $ms2.ToArray() }
    }
    $bmp.Dispose()
}
# ICO container with PNG images (Windows Vista and later)
$out = Join-Path $PSScriptRoot 'TouchPanel.ico'
$fs = [System.IO.File]::Create($out); $w = New-Object System.IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $d = if ($s -ge 256) { 0 } else { $s }
    $w.Write([byte]$d); $w.Write([byte]$d); $w.Write([byte]0); $w.Write([byte]0); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset); $offset += $pngs[$i].Length
}
foreach ($b in $pngs) { $w.Write($b) }
$w.Close()
# a preview PNG for the README
[System.IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'TouchPanel-256.png'), $pngs[-1])
Write-Host "wrote $out"
