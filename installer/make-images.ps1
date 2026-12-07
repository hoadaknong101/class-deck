<#
.SYNOPSIS
  Tạo ảnh cho trình cài (ảnh dọc trang chào/kết thúc và ảnh nhỏ góc phải trên) từ logo assets\branding\qlpm-logo-256.png.
  Mỗi ảnh có bản 100% và 200% để nét trên màn hình DPI cao. Chạy lại khi đổi logo.
#>
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$root = Split-Path -Parent $PSScriptRoot
$logo = [Drawing.Image]::FromFile((Join-Path $root 'assets\branding\qlpm-logo-256.png'))
$outDir = Join-Path $PSScriptRoot 'images'
New-Item -ItemType Directory -Force $outDir | Out-Null

function New-Canvas([int]$w, [int]$h) {
    $bmp = New-Object Drawing.Bitmap $w, $h, ([Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.InterpolationMode = 'HighQualityBicubic'
    $g.TextRenderingHint = 'AntiAliasGridFit'; $g.PixelOffsetMode = 'HighQuality'
    return $bmp, $g
}

function Save-Side([string]$subtitle, [string]$name, [int]$scale) {
    $w = 164 * $scale; $h = 314 * $scale
    $bmp, $g = New-Canvas $w $h
    $rect = New-Object Drawing.Rectangle 0, 0, $w, $h
    $bg = New-Object Drawing.Drawing2D.LinearGradientBrush $rect, ([Drawing.Color]::FromArgb(255, 248, 241)), ([Drawing.Color]::FromArgb(255, 233, 238)), 90
    $g.FillRectangle($bg, $rect)
    # dải màu thương hiệu ở cạnh dưới
    $band = New-Object Drawing.Rectangle 0, ($h - 6 * $scale), $w, (6 * $scale)
    $bb = New-Object Drawing.Drawing2D.LinearGradientBrush $band, ([Drawing.Color]::FromArgb(255, 153, 0)), ([Drawing.Color]::FromArgb(214, 31, 105)), 0
    $g.FillRectangle($bb, $band)

    $ls = 104 * $scale
    $g.DrawImage($logo, [int](($w - $ls) / 2), 52 * $scale, $ls, $ls)
    $fmt = New-Object Drawing.StringFormat; $fmt.Alignment = 'Center'
    $dark = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(38, 38, 48))
    $accent = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(222, 70, 60))
    $grey = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(110, 110, 120))
    $f1 = New-Object Drawing.Font 'Segoe UI Semibold', (22 * $scale), ([Drawing.FontStyle]::Regular), ([Drawing.GraphicsUnit]::Pixel)
    $f2 = New-Object Drawing.Font 'Segoe UI Semibold', (15 * $scale), ([Drawing.FontStyle]::Regular), ([Drawing.GraphicsUnit]::Pixel)
    $f3 = New-Object Drawing.Font 'Segoe UI', (11 * $scale), ([Drawing.FontStyle]::Regular), ([Drawing.GraphicsUnit]::Pixel)
    $g.DrawString('QLPM', $f1, $dark, (New-Object Drawing.RectangleF 0, (170 * $scale), $w, (32 * $scale)), $fmt)
    $g.DrawString($subtitle, $f2, $accent, (New-Object Drawing.RectangleF 0, (202 * $scale), $w, (24 * $scale)), $fmt)
    $g.DrawString('Quản lý phòng máy', $f3, $grey, (New-Object Drawing.RectangleF 0, (270 * $scale), $w, (18 * $scale)), $fmt)
    $bmp.Save((Join-Path $outDir "$name-$($scale * 100).bmp"), [Drawing.Imaging.ImageFormat]::Bmp)
    $g.Dispose(); $bmp.Dispose()
}

function Save-Small([int]$scale) {
    $s = 55 * $scale
    $bmp, $g = New-Canvas $s $s
    $g.Clear([Drawing.Color]::White)
    $pad = 3 * $scale
    $g.DrawImage($logo, $pad, $pad, $s - 2 * $pad, $s - 2 * $pad)
    $bmp.Save((Join-Path $outDir "small-$($scale * 100).bmp"), [Drawing.Imaging.ImageFormat]::Bmp)
    $g.Dispose(); $bmp.Dispose()
}

foreach ($sc in 1, 2) {
    Save-Side 'Giáo viên' 'side-gv' $sc
    Save-Side 'Học sinh' 'side-hs' $sc
    Save-Small $sc
}
$logo.Dispose()
Get-ChildItem $outDir | ForEach-Object { '{0,-22} {1,7:N0} B' -f $_.Name, $_.Length }
