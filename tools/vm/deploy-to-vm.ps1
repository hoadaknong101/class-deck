<#
.SYNOPSIS
  Đóng gói Agent + Helper mới nhất thành zip và chép vào máy ảo Hyper-V để thử.
.DESCRIPTION
  1. Publish Agent, Helper, Console (không cần admin).
  2. Gom Agent, Helper, install/uninstall-student.ps1, student.json vào D:\qlpm-dev\vm-setup rồi nén thành D:\qlpm-dev\qlpm-vm-setup.zip.
  3. Chép zip vào máy ảo bằng Copy-VMFile: bước này CẦN QUYỀN ADMIN, script tự bật hộp thoại UAC.
  Sau đó trong máy ảo: giải nén C:\QLPM-setup\qlpm-vm-setup-<Version>.zip, mở PowerShell (Admin), chạy .\install-student.ps1.
.EXAMPLE
  .\tools\vm\deploy-to-vm.ps1 -Version v11
#>
param(
    [Parameter(Mandatory)][string]$Version,
    [string]$VmName = 'QLPM-HS1',
    [string]$WorkDir = 'D:\qlpm-dev',
    [switch]$SkipBuild,
    # Chỉ đóng gói, không chép vào máy ảo (không hiện UAC); chép tay bằng Copy-VMFile sau
    [switch]$NoCopy
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$stage = Join-Path $WorkDir 'vm-setup'
$zip = Join-Path $WorkDir 'qlpm-vm-setup.zip'

if (-not $SkipBuild) {
    Get-Process QLPM.Console -ErrorAction SilentlyContinue | Stop-Process -Force
    & (Join-Path $root 'tools\build.ps1') -SkipTests
}

# Gom file: giữ student.json đã có (vân tay khóa GV của máy này)
New-Item -ItemType Directory -Force $stage | Out-Null
Remove-Item (Join-Path $stage 'publish') -Recurse -Force -ErrorAction SilentlyContinue
foreach ($p in 'Agent', 'Helper') {
    Copy-Item (Join-Path $root "artifacts\publish\$p") (Join-Path $stage "publish\$p") -Recurse -Force
}
Copy-Item (Join-Path $root 'tools\install-student.ps1'), (Join-Path $root 'tools\uninstall-student.ps1') $stage -Force
if (-not (Test-Path (Join-Path $stage 'student.json'))) {
    throw "Thiếu $stage\student.json: mở Console > Cài đặt > Xuất student.json… rồi lưu vào thư mục này."
}
Remove-Item $zip -Force -ErrorAction SilentlyContinue
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip
"Đã nén: $zip ({0:N1} MB)" -f ((Get-Item $zip).Length / 1MB)

if ($NoCopy) { return }

# Chép vào máy ảo: cần admin → chạy một PowerShell nâng quyền (hiện UAC)
$dest = "C:\QLPM-setup\qlpm-vm-setup-$Version.zip"
$log = Join-Path $WorkDir 'elevated.log'
$cmd = "try { Copy-VMFile -Name '$VmName' -SourcePath '$zip' -DestinationPath '$dest' -FileSource Host -CreateFullPath -Force; 'OK' } catch { 'LOI: ' + `$_ } | Out-File -Encoding utf8 '$log'"
Start-Process powershell -Verb RunAs -Wait -ArgumentList '-NoProfile', '-Command', $cmd
$result = Get-Content $log -Raw
if ($result -notmatch '^\s*OK') { throw "Chép vào máy ảo lỗi: $result" }
"Đã chép vào máy ảo $VmName : $dest"
