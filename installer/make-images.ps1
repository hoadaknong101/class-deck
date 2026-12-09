<#
.SYNOPSIS
  Tạo ảnh cho trình cài: ảnh dọc trang chào/kết thúc (202x386 ở 100%, đúng khung của WizardStyle=modern) và ảnh nhỏ góc phải trên (58x58 ở 100%).
.DESCRIPTION
  Logo được VẼ LẠI bằng hình vector theo đúng assets\branding\qlpm-logo.svg (gradient, khung màn hình, chân đế, con trỏ),
  không phóng to từ PNG, nên nét ở mọi tỷ lệ. Mỗi ảnh xuất ở 100, 125, 150, 175, 200, 225, 250, 300%;
  Inno Setup tự chọn bản khớp với DPI màn hình. Chạy lại khi đổi logo.
#>
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$outDir = Join-Path $PSScriptRoot 'images'
New-Item -ItemType Directory -Force $outDir | Out-Null
Get-ChildItem $outDir -Filter *.bmp | Remove-Item
$Scales = 100, 125, 150, 175, 200, 225, 250, 300

function New-Canvas([int]$w, [int]$h) {
    $bmp = New-Object Drawing.Bitmap $w, $h, ([Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $bmp.SetResolution(96, 96)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.InterpolationMode = 'HighQualityBicubic'
    $g.TextRenderingHint = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.CompositingQuality = 'HighQuality'
    return $bmp, $g
}

function New-RoundRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object Drawing.Drawing2D.GraphicsPath
    $d = 2 * $r
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

# Vẽ logo (hệ tọa độ 64x64 của SVG) vào ô vuông (x, y, size)
function Draw-Logo($g, [float]$x, [float]$y, [float]$size) {
    $state = $g.Save()
    $g.TranslateTransform($x, $y)
    $g.ScaleTransform($size / 64, $size / 64)
    $brush = New-Object Drawing.Drawing2D.LinearGradientBrush (New-Object Drawing.PointF 3, 6), (New-Object Drawing.PointF 61, 58), ([Drawing.Color]::Black), ([Drawing.Color]::Black)
    $blend = New-Object Drawing.Drawing2D.ColorBlend 4
    $blend.Colors = @([Drawing.ColorTranslator]::FromHtml('#FBBF24'), [Drawing.ColorTranslator]::FromHtml('#F97316'),
                      [Drawing.ColorTranslator]::FromHtml('#E11D48'), [Drawing.ColorTranslator]::FromHtml('#9333EA'))
    $blend.Positions = [float[]]@(0, 0.38, 0.7, 1)
    $brush.InterpolationColors = $blend
    $brush.WrapMode = 'TileFlipXY'
    $g.FillPath($brush, (New-RoundRect 3 6 58 41 9))
    $g.FillPath($brush, (New-RoundRect 20 51 24 7 3.5))
    $pts = [Drawing.PointF[]]@(
        (New-Object Drawing.PointF 25.5, 14), (New-Object Drawing.PointF 25.5, 36), (New-Object Drawing.PointF 31.1, 30.9),
        (New-Object Drawing.PointF 34.9, 39.3), (New-Object Drawing.PointF 38.8, 37.6), (New-Object Drawing.PointF 35.1, 29.4),
        (New-Object Drawing.PointF 42.3, 29.4))
    $g.FillPolygon([Drawing.Brushes]::White, $pts)
    $g.Restore($state)
}

function Save-Side([string]$subtitle, [string]$name, [int]$pct) {
    # Kiểu "modern" của Inno hiện ảnh dọc ở 202x386 (100%); bố cục vẽ theo lưới 164x314 rồi phóng theo tỷ lệ
    $s = $pct / 100.0 * 202 / 164
    $w = [int][Math]::Round(202 * $pct / 100.0); $h = [int][Math]::Round(386 * $pct / 100.0)
    $bmp, $g = New-Canvas $w $h
    $rect = New-Object Drawing.Rectangle 0, 0, $w, $h
    $bg = New-Object Drawing.Drawing2D.LinearGradientBrush $rect, ([Drawing.Color]::FromArgb(255, 248, 241)), ([Drawing.Color]::FromArgb(255, 233, 238)), 90
    $g.FillRectangle($bg, $rect)
    # dải màu thương hiệu ở cạnh dưới
    $bh = [Math]::Max(2, [int][Math]::Round(6 * $s))
    $band = New-Object Drawing.Rectangle 0, ($h - $bh), $w, $bh
    $bb = New-Object Drawing.Drawing2D.LinearGradientBrush $band, ([Drawing.Color]::FromArgb(255, 153, 0)), ([Drawing.Color]::FromArgb(214, 31, 105)), 0
    $g.FillRectangle($bb, $band)

    $ls = 112 * $s
    Draw-Logo $g (($w - $ls) / 2) (46 * $s) $ls
    $fmt = New-Object Drawing.StringFormat; $fmt.Alignment = 'Center'
    $dark = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(38, 38, 48))
    $accent = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(222, 70, 60))
    $grey = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(110, 110, 120))
    $px = [Drawing.GraphicsUnit]::Pixel
    $f1 = New-Object Drawing.Font 'Segoe UI Semibold', ([float](24 * $s)), ([Drawing.FontStyle]::Regular), $px
    $f2 = New-Object Drawing.Font 'Segoe UI Semibold', ([float](16 * $s)), ([Drawing.FontStyle]::Regular), $px
    $f3 = New-Object Drawing.Font 'Segoe UI', ([float](11.5 * $s)), ([Drawing.FontStyle]::Regular), $px
    $g.DrawString('QLPM', $f1, $dark, (New-Object Drawing.RectangleF 0, (170 * $s), $w, (36 * $s)), $fmt)
    $g.DrawString($subtitle, $f2, $accent, (New-Object Drawing.RectangleF 0, (204 * $s), $w, (26 * $s)), $fmt)
    $g.DrawString('Quản lý phòng máy', $f3, $grey, (New-Object Drawing.RectangleF 0, (268 * $s), $w, (20 * $s)), $fmt)
    $bmp.Save((Join-Path $outDir "$name-$pct.bmp"), [Drawing.Imaging.ImageFormat]::Bmp)
    $g.Dispose(); $bmp.Dispose()
}

function Save-Small([int]$pct) {
    $s = $pct / 100.0
    $n = [int][Math]::Round(58 * $s)  # kiểu "modern": 58x58 ở 100%
    $bmp, $g = New-Canvas $n $n
    $g.Clear([Drawing.Color]::White)
    Draw-Logo $g (2 * $s) (2 * $s) ($n - 4 * $s)
    $bmp.Save((Join-Path $outDir "small-$pct.bmp"), [Drawing.Imaging.ImageFormat]::Bmp)
    $g.Dispose(); $bmp.Dispose()
}

foreach ($pct in $Scales) {
    Save-Side 'Giáo viên' 'side-gv' $pct
    Save-Side 'Học sinh' 'side-hs' $pct
    Save-Small $pct
}
Get-ChildItem $outDir | ForEach-Object { '{0,-22} {1,9:N0} B' -f $_.Name, $_.Length }
