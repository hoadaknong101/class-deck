#Requires -RunAsAdministrator
<#
.SYNOPSIS
  Mở cổng cho Console trên MÁY GIÁO VIÊN: TCP 47743 (TLS) và UDP 47744 (dò phòng), chỉ cho mạng nội bộ. Trình cài QLPM Giáo viên (installer) đã làm việc này; script chỉ dùng khi chạy Console từ thư mục khác.
.PARAMETER ConsolePath
  Đường dẫn QLPM.Console.exe; luật chỉ áp cho chương trình này.
.PARAMETER Remove
  Xóa các luật đã tạo.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$ConsolePath = (Join-Path $env:ProgramFiles 'QLPM\Console\QLPM.Console.exe'),
    [int]$TlsPort = 47743,
    [int]$DiscoveryPort = 47744,
    [switch]$Remove
)
$ErrorActionPreference = 'Stop'
$group = 'QLPM'

Get-NetFirewallRule -Group $group -ErrorAction SilentlyContinue | Remove-NetFirewallRule
if ($Remove) { Write-Host 'Đã xóa luật firewall QLPM.'; return }

$common = @{ Group = $group; Direction = 'Inbound'; Action = 'Allow'; Profile = 'Any'; RemoteAddress = @('LocalSubnet', '10.0.0.0/8', '172.16.0.0/12', '192.168.0.0/16'); Program = $ConsolePath }
New-NetFirewallRule @common -DisplayName "QLPM Console TLS ($TlsPort/TCP)" -Protocol TCP -LocalPort $TlsPort | Out-Null
New-NetFirewallRule @common -DisplayName "QLPM Console dò phòng ($DiscoveryPort/UDP)" -Protocol UDP -LocalPort $DiscoveryPort | Out-Null
Write-Host "Đã mở TCP $TlsPort và UDP $DiscoveryPort cho $ConsolePath (mọi loại mạng, mọi Wi-Fi/mạng con nội bộ)."
