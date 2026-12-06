#Requires -RunAsAdministrator
<#
.SYNOPSIS
  Gỡ QLPM khỏi máy học sinh: Scheduled Task, Agent, Helper Service, thư mục cài đặt.
.PARAMETER KeepData
  Giữ %ProgramData%\QLPM (student.json, log Helper).
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$InstallDir = (Join-Path $env:ProgramFiles 'QLPM'),
    [switch]$KeepData
)
$ErrorActionPreference = 'Stop'
$ServiceName = 'QLPMHelper'

Get-ScheduledTask -TaskPath '\QLPM\' -ErrorAction SilentlyContinue | Unregister-ScheduledTask -Confirm:$false
Get-Process -Name 'QLPM.Agent' -ErrorAction SilentlyContinue | Stop-Process -Force

if (Get-Service $ServiceName -ErrorAction SilentlyContinue) {
    Stop-Service $ServiceName -Force -ErrorAction SilentlyContinue
    sc.exe delete $ServiceName | Out-Null
}
Start-Sleep -Seconds 2

if (Test-Path $InstallDir) { Remove-Item $InstallDir -Recurse -Force }
if (-not $KeepData) {
    $data = Join-Path $env:ProgramData 'QLPM'
    if (Test-Path $data) { Remove-Item $data -Recurse -Force }
}
Write-Host 'Đã gỡ QLPM.' -ForegroundColor Green
