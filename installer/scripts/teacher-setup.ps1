<#
.SYNOPSIS
  Phần việc hệ thống của trình cài QLPM Giáo viên. Trình cài (Inno Setup) gọi script này với quyền admin.
.DESCRIPTION
  -Action Install    Bỏ chặn file tải về, tạo luật firewall cho Console (TCP TLS + UDP dò phòng) ở mọi profile,
                     xóa luật cũ/luật chặn do Windows tự tạo, kiểm tra cổng và card mạng.
  -Action Uninstall  Xóa luật firewall của Console.
#>
param(
    [Parameter(Mandatory)][ValidateSet('Install', 'Uninstall')][string]$Action,
    [string]$AppDir = (Join-Path $env:ProgramFiles 'QLPM'),
    [int]$TlsPort = 7443,
    [int]$DiscoveryPort = 7444,
    [string]$Summary,
    [string]$Log
)
$ErrorActionPreference = 'Stop'
$ConsoleExe = Join-Path $AppDir 'Console\QLPM.Console.exe'
$FwGroup = 'QLPM Giáo viên'
$FwRules = @('QLPM-Console-TCP-In', 'QLPM-Console-UDP-In')
$script:summaryLines = New-Object System.Collections.Generic.List[string]

function Write-Log([string]$msg) {
    $line = '{0:HH:mm:ss} {1}' -f (Get-Date), $msg
    if ($Log) { Add-Content -LiteralPath $Log -Value $line -Encoding UTF8 }
}
function Add-Summary([string]$msg) { $script:summaryLines.Add($msg); Write-Log "KQ: $msg" }

function Remove-QlpmFirewall {
    foreach ($n in $FwRules) { Get-NetFirewallRule -Name $n -ErrorAction SilentlyContinue | Remove-NetFirewallRule }
    # Nhóm của trình cài này, nhóm cũ của tools\teacher-firewall.ps1 và nhóm tạm lúc phát triển
    foreach ($g in $FwGroup, 'QLPM', 'QLPM-Dev') {
        Get-NetFirewallRule -Group $g -ErrorAction SilentlyContinue | ForEach-Object {
            Write-Log "Xóa luật firewall: $($_.DisplayName) [nhóm $g]"; $_ | Remove-NetFirewallRule
        }
    }
    # Luật Windows tự tạo khi bấm Hủy/Cho phép ở hộp thoại firewall lần đầu Console mở cổng. Hủy = luật CHẶN,
    # và luật chặn thắng luật cho phép, nên máy HS sẽ không bao giờ thấy GV dù đã có luật đúng.
    # Xóa mọi luật CHẶN gắn với QLPM.Console.exe và mọi luật khác gắn với exe đã cài; giữ luật cho phép của bản dev.
    Get-NetFirewallApplicationFilter -ErrorAction SilentlyContinue |
        Where-Object { $_.Program -match '\\QLPM\.Console\.exe$' } |
        Get-NetFirewallRule -ErrorAction SilentlyContinue |
        Where-Object { $FwRules -notcontains $_.Name -and ($_.Action -eq 'Block' -or ($_ | Get-NetFirewallApplicationFilter).Program -eq $ConsoleExe) } |
        ForEach-Object { Write-Log "Xóa luật firewall cũ: $($_.DisplayName) ($($_.Action), $($_.Profile))"; $_ | Remove-NetFirewallRule }
}

function Install-Qlpm {
    if (-not (Test-Path -LiteralPath $ConsoleExe)) { throw "Thiếu $ConsoleExe" }
    Get-ChildItem -LiteralPath (Split-Path $ConsoleExe) -Recurse -File -ErrorAction SilentlyContinue | Unblock-File -ErrorAction SilentlyContinue

    Remove-QlpmFirewall
    $common = @{
        Group = $FwGroup; Direction = 'Inbound'; Action = 'Allow'; Program = $ConsoleExe
        Profile = 'Any'; RemoteAddress = 'LocalSubnet'
    }
    New-NetFirewallRule @common -Name 'QLPM-Console-TCP-In' -DisplayName "QLPM Console - Kết nối máy học sinh (TCP $TlsPort)" `
        -Description 'QLPM: kênh TLS từ máy học sinh tới máy giáo viên. Do trình cài QLPM Giáo viên tạo, gỡ cài đặt sẽ xóa.' `
        -Protocol TCP -LocalPort $TlsPort | Out-Null
    New-NetFirewallRule @common -Name 'QLPM-Console-UDP-In' -DisplayName "QLPM Console - Dò phòng (UDP $DiscoveryPort)" `
        -Description 'QLPM: máy học sinh broadcast tìm máy giáo viên. Do trình cài QLPM Giáo viên tạo, gỡ cài đặt sẽ xóa.' `
        -Protocol UDP -LocalPort $DiscoveryPort | Out-Null
    Add-Summary "Firewall: mở TCP $TlsPort và UDP $DiscoveryPort cho Console, mọi profile (Domain, Private, Public), chỉ máy cùng subnet."

    $profiles = Get-NetConnectionProfile -ErrorAction SilentlyContinue
    foreach ($p in $profiles) { Add-Summary "Mạng '$($p.InterfaceAlias)': $($p.NetworkCategory)" }

    # Địa chỉ để điền "IP máy GV" trên máy HS khi mạng chặn broadcast (bỏ qua card ảo Hyper-V/WSL/VPN)
    $ips = Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object {
        $_.IPAddress -notlike '127.*' -and $_.IPAddress -notlike '169.254.*' -and $_.InterfaceAlias -notmatch '^vEthernet|VirtualBox|VMware|Loopback'
    } | ForEach-Object { "$($_.IPAddress) ($($_.InterfaceAlias))" }
    if ($ips) { Add-Summary "Địa chỉ IP máy này: $($ips -join ', ')" }

    $busy = Get-NetTCPConnection -LocalPort $TlsPort -State Listen -ErrorAction SilentlyContinue |
        Where-Object { (Get-Process -Id $_.OwningProcess -ErrorAction SilentlyContinue).ProcessName -ne 'QLPM.Console' }
    if ($busy) {
        $name = (Get-Process -Id $busy[0].OwningProcess -ErrorAction SilentlyContinue).ProcessName
        Add-Summary "CẢNH BÁO: cổng TCP $TlsPort đang bị chương trình '$name' chiếm. Console sẽ không mở được cổng này."
    }
}

$exit = 0
try {
    Write-Log "== teacher-setup $Action =="
    switch ($Action) {
        'Install' { Install-Qlpm }
        'Uninstall' { Remove-QlpmFirewall }
    }
} catch {
    $exit = 1
    Add-Summary "LỖI: $($_.Exception.Message)"
    Write-Log ($_ | Out-String)
}
if ($Summary) { [IO.File]::WriteAllLines($Summary, $script:summaryLines, (New-Object Text.UTF8Encoding($true))) }
exit $exit
