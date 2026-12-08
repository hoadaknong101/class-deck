#Requires -RunAsAdministrator
<#
.SYNOPSIS
  Cài QLPM lên MÁY HỌC SINH từ student.json do Console GV xuất ra.
.DESCRIPTION
  1. Kiểm tra student.json (tên phòng, vân tay GV 64 hex). Bỏ roomKey nếu là file kiểu cũ.
  2. Chép Agent + Helper vào %ProgramFiles%\QLPM.
  3. Chép student.json vào %ProgramData%\QLPM, khóa ACL: chỉ SYSTEM/Administrators được ghi, Users chỉ đọc.
  4. Tạo Windows Service "QLPMHelper" chạy LocalSystem, tự khởi động lại khi lỗi.
  5. Tạo Scheduled Task "\QLPM\QLPM Agent" chạy lúc mỗi người dùng đăng nhập, quyền thường (Limited).
  Tiền đề an toàn: học sinh là standard user, KHÔNG có quyền admin.
.EXAMPLE
  .\install-student.ps1 -Config .\student.json -Source ..\artifacts\publish
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][string]$Config,
    [string]$Source = (Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts\publish'),
    [string]$InstallDir = (Join-Path $env:ProgramFiles 'QLPM'),
    [switch]$NoStart
)
$ErrorActionPreference = 'Stop'
$ServiceName = 'QLPMHelper'
$TaskPath = '\QLPM\'
$TaskName = 'QLPM Agent'
$DataDir = Join-Path $env:ProgramData 'QLPM'

# --- 1. Kiểm tra cấu hình ---
$cfg = Get-Content -LiteralPath $Config -Raw -Encoding UTF8 | ConvertFrom-Json
if ($cfg.roomId -notmatch '^[A-Za-z0-9_-]{1,32}$') { throw "roomId không hợp lệ: '$($cfg.roomId)'" }
$fp = ($cfg.teacherFingerprint -replace '[:\- ]', '').ToUpperInvariant()
if ($fp -notmatch '^[0-9A-F]{64}$') { throw 'teacherFingerprint phải là SHA-256 (64 ký tự hex).' }
if ($cfg.PSObject.Properties.Name -contains 'roomKey') {
    Write-Warning 'student.json có roomKey (định dạng cũ). QLPM không dùng khóa chung này; đã bỏ đi.'
}
$clean = [ordered]@{
    roomId             = $cfg.roomId
    teacherFingerprint = $fp
    teacherHost        = [string]$cfg.teacherHost
    teacherPort        = if ($cfg.teacherPort) { [int]$cfg.teacherPort } else { 7443 }
    discoveryPort      = if ($cfg.discoveryPort) { [int]$cfg.discoveryPort } else { 7444 }
}
# Người ký được phép phát hành bản cập nhật QLPM (ngoài người ký của bản đang cài), nếu có
$pubs = @($cfg.updatePublishers | ForEach-Object { ([string]$_ -replace '[:\- ]', '').ToUpperInvariant() } | Where-Object { $_ -match '^[0-9A-F]{64}$' })
if ($pubs.Count -gt 0) { $clean.updatePublishers = $pubs }

foreach ($part in 'Agent', 'Helper') {
    if (-not (Test-Path (Join-Path $Source "$part\QLPM.$part.exe"))) { throw "Thiếu $Source\$part\QLPM.$part.exe — chạy tools\build.ps1 trước." }
}

Write-Host "Cài QLPM cho phòng $($clean.roomId), vân tay GV $fp"

# --- Gỡ bản cũ nếu có (giữ dữ liệu) ---
Get-ScheduledTask -TaskPath $TaskPath -TaskName $TaskName -ErrorAction SilentlyContinue | Unregister-ScheduledTask -Confirm:$false
Get-Process -Name 'QLPM.Agent' -ErrorAction SilentlyContinue | Stop-Process -Force
if (Get-Service $ServiceName -ErrorAction SilentlyContinue) {
    Stop-Service $ServiceName -Force -ErrorAction SilentlyContinue
    sc.exe delete $ServiceName | Out-Null
    Start-Sleep -Seconds 2
}

# --- 2. Chép chương trình ---
foreach ($part in 'Agent', 'Helper') {
    $dest = Join-Path $InstallDir $part
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    Copy-Item -Path (Join-Path $Source "$part\*") -Destination $dest -Recurse -Force
}

# --- 3. Cấu hình + ACL (ProgramData mặc định cho Users tạo/ghi file → phải khóa lại) ---
New-Item -ItemType Directory -Force -Path $DataDir | Out-Null
icacls $DataDir /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-32-545:(OI)(CI)RX' | Out-Null
$clean | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $DataDir 'student.json') -Encoding UTF8

# --- 4. Helper Service (LocalSystem) ---
if (-not [System.Diagnostics.EventLog]::SourceExists($ServiceName)) {
    New-EventLog -LogName Application -Source $ServiceName
}
$helperExe = Join-Path $InstallDir 'Helper\QLPM.Helper.exe'
New-Service -Name $ServiceName -BinaryPathName "`"$helperExe`"" -DisplayName 'QLPM Helper' `
    -Description 'QLPM: thực thi lệnh quản trị đã được giáo viên ký.' -StartupType Automatic | Out-Null
sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/5000/restart/30000 | Out-Null

# --- 5. Agent: Scheduled Task lúc đăng nhập, nhóm Users (S-1-5-32-545), quyền thường ---
$action = New-ScheduledTaskAction -Execute (Join-Path $InstallDir 'Agent\QLPM.Agent.exe')
$trigger = New-ScheduledTaskTrigger -AtLogOn
$principal = New-ScheduledTaskPrincipal -GroupId 'S-1-5-32-545' -RunLevel Limited
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
    -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1) -MultipleInstances IgnoreNew
Register-ScheduledTask -TaskPath $TaskPath -TaskName $TaskName -Action $action -Trigger $trigger `
    -Principal $principal -Settings $settings -Force | Out-Null

if (-not $NoStart) {
    Start-Service $ServiceName
    Start-ScheduledTask -TaskPath $TaskPath -TaskName $TaskName -ErrorAction SilentlyContinue
}

Write-Host 'Xong.' -ForegroundColor Green
Write-Host "  Service:  $ServiceName ($((Get-Service $ServiceName).Status))"
Write-Host "  Task:     $TaskPath$TaskName (chạy khi đăng nhập)"
Write-Host "  Cấu hình: $DataDir\student.json"
Write-Host '  Nhắc lại: tài khoản học sinh phải là standard user.'
