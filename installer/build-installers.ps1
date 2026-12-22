<#
.SYNOPSIS
  Build hai trình cài QLPM: artifacts\installer\QLPM-GiaoVien-Setup-<ver>.exe và QLPM-HocSinh-Setup-<ver>.exe.
.DESCRIPTION
  1. Publish Console/Agent/Helper self-contained, single-file (tools\build.ps1), trừ khi -SkipPublish.
  2. Biên dịch installer\QLPM-GiaoVien.iss và QLPM-HocSinh.iss bằng Inno Setup 6 (ISCC.exe).
  Cài Inno Setup: winget install JRSoftware.InnoSetup --scope user
  Phiên bản lấy từ <Version> trong Directory.Build.props.
  -CertThumbprint: ký Authenticode cả exe chương trình lẫn file cài (chưa có chứng chỉ thì SmartScreen sẽ cảnh báo).
#>
[CmdletBinding()]
param(
    [switch]$SkipPublish,
    [switch]$RunTests,
    [string]$CertThumbprint,
    [string]$TimestampUrl
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Không thấy Inno Setup 6. Cài: winget install JRSoftware.InnoSetup --scope user' }

[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = ($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
if (-not $version) { $version = '0.2.0' }

# Script cài lỗi cú pháp thì trình cài vẫn build được nhưng không cấu hình gì: chặn ngay ở đây.
$parseErrors = foreach ($ps in Get-ChildItem (Join-Path $PSScriptRoot 'scripts') -Filter *.ps1) {
    $errs = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile($ps.FullName, [ref]$null, [ref]$errs)
    foreach ($e in $errs) { "$($ps.Name):$($e.Extent.StartLineNumber): $($e.Message)" }
}
if ($parseErrors) { throw "Script cài đặt lỗi cú pháp:`n$($parseErrors -join "`n")" }

if (-not $SkipPublish) {
    Get-Process QLPM.Console, QLPM.Agent -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$root\artifacts\*" } | Stop-Process -Force
    $buildArgs = @{}
    if (-not $RunTests) { $buildArgs.SkipTests = $true }
    if ($CertThumbprint) { $buildArgs.CertThumbprint = $CertThumbprint; $buildArgs.TimestampUrl = $TimestampUrl }
    & (Join-Path $root 'tools\build.ps1') @buildArgs
}
foreach ($p in 'Console', 'Agent', 'Helper') {
    if (-not (Test-Path (Join-Path $root "artifacts\publish\$p\QLPM.$p.exe"))) { throw "Thiếu artifacts\publish\$p. Bỏ -SkipPublish." }
}

$out = Join-Path $root 'artifacts\installer'
New-Item -ItemType Directory -Force $out | Out-Null

# Ký ngay trong lúc ISCC biên dịch (SignTool của Inno): ký cả file cài lẫn trình gỡ cài đặt (unins000.exe),
# và Inno tự thử lại khi file đang bị Defender/indexer giữ ("The file is being used by another process").
$isccArgs = @('/Q', "/DAppVersion=$version")
if ($CertThumbprint) {
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" | Sort-Object FullName -Descending | Select-Object -First 1
    if (-not $signtool) { throw 'Không tìm thấy signtool.exe (cần Windows SDK).' }
    # $q = dấu nháy kép, $f = file cần ký (Inno thay khi chạy). Chuỗi nháy đơn để PowerShell không thay $q/$f.
    $cmd = '$q' + $signtool.FullName + '$q sign /sha1 ' + $CertThumbprint + ' /s My /fd SHA256'
    if ($TimestampUrl) { $cmd += " /tr $TimestampUrl /td SHA256" }
    $cmd += ' $f'
    $isccArgs += @("/Sqlpm=$cmd", '/DSign')
}
foreach ($iss in 'QLPM-GiaoVien.iss', 'QLPM-HocSinh.iss') {
    & $iscc @isccArgs (Join-Path $PSScriptRoot $iss)
    if ($LASTEXITCODE -ne 0) { throw "ISCC lỗi khi build $iss" }
}

$setups = Get-ChildItem $out -Filter "QLPM-*-Setup-$version.exe"
if ($CertThumbprint) {
    foreach ($s in $setups) {
        $sig = Get-AuthenticodeSignature $s.FullName
        '{0}: chữ ký {1} ({2})' -f $s.Name, $sig.Status, $sig.SignerCertificate.Subject
    }
} else {
    Write-Warning 'File cài CHƯA ký Authenticode: Windows SmartScreen sẽ cảnh báo "Windows protected your PC" khi chạy.'
}
$setups | ForEach-Object { '{0,-45} {1,6:N1} MB' -f $_.Name, ($_.Length / 1MB) }