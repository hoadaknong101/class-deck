#Requires -RunAsAdministrator
<#
.SYNOPSIS
  Mở cổng cho Console trên MÁY GIÁO VIÊN: TCP 7443 (TLS) và UDP 7444 (dò phòng), chỉ cho mạng nội bộ.
.PARAMETER ConsolePath
  Đường dẫn QLPM.Console.exe; luật chỉ áp cho chương trình này.
.PARAMETER Remove
  Xóa các luật đã tạo.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$ConsolePath = (Join-Path $env:ProgramFiles 'QLPM\Console\QLPM.Console.exe'),
    [int]$TlsPort = 7443,
    [int]$DiscoveryPort = 7444,
    [switch]$Remove
)
$ErrorActionPreference = 'Stop'
$group = 'QLPM'

Get-NetFirewallRule -Group $group -ErrorAction SilentlyContinue | Remove-NetFirewallRule
if ($Remove) { Write-Host 'Đã xóa luật firewall QLPM.'; return }

$common = @{ Group = $group; Direction = 'Inbound'; Action = 'Allow'; Profile = 'Domain,Private'; RemoteAddress = 'LocalSubnet'; Program = $ConsolePath }
New-NetFirewallRule @common -DisplayName "QLPM Console TLS ($TlsPort/TCP)" -Protocol TCP -LocalPort $TlsPort | Out-Null
New-NetFirewallRule @common -DisplayName "QLPM Console dò phòng ($DiscoveryPort/UDP)" -Protocol UDP -LocalPort $DiscoveryPort | Out-Null
Write-Host "Đã mở TCP $TlsPort và UDP $DiscoveryPort cho $ConsolePath (mạng Domain/Private, cùng subnet)."
Write-Host 'Lưu ý: card mạng phòng máy phải ở chế độ Private hoặc Domain, không phải Public.'
