<#
.SYNOPSIS
  Phần việc hệ thống của trình cài QLPM Giáo viên. Trình cài (Inno Setup) gọi script này với quyền admin.
.DESCRIPTION
  -Action Install    Bỏ chặn file tải về, tạo luật firewall cho Console (TCP TLS + UDP dò phòng) ở mọi profile,
                     xóa luật cũ/luật chặn do Windows tự tạo, kiểm tra cổng và card mạng.
  -Action Uninstall  Xóa luật firewall của Console.

  Thư mục bài nộp (specs/005-thu-muc-bai-nop). Đường dẫn đi qua file chứ không qua dòng lệnh: thiết lập cũ do tài khoản thường ghi được,
  không được để chữ trong đó thành lệnh chạy bằng quyền admin.
  -Action ReadFolder     Ghi thư mục đang dùng ra -Summary.
  -Action CheckFolder    Kiểm vị trí thư mục trong -FolderFile, chưa ghi gì. Mã 1: từ chối, 2: cảnh báo, chữ ở -Summary.
  -Action PrepareFolder  Kiểm vị trí, tạo thư mục, cấp quyền ghi nếu vừa tạo, ghi thử, lưu thiết lập.
  -Action ProbeFolder    Ghi thử vào thư mục đang dùng (chạy bằng tài khoản giáo viên).
#>
param(
    [Parameter(Mandatory)][ValidateSet('Install', 'Uninstall', 'ReadFolder', 'CheckFolder', 'PrepareFolder', 'ProbeFolder')][string]$Action,
    [string]$AppDir = (Join-Path $env:ProgramFiles 'QLPM'),
    [int]$TlsPort = 47743,
    [int]$DiscoveryPort = 47744,
    # Máy HS được kết nối tới: mạng con của máy này và các dải IP nội bộ (RFC 1918), để máy HS ở Wi-Fi/VLAN khác trong
    # trường vẫn vào được. Chỉ cho mạng con: -RemoteAddress LocalSubnet
    [string[]]$RemoteAddress = @('LocalSubnet', '10.0.0.0/8', '172.16.0.0/12', '192.168.0.0/16'),
    [string]$FolderFile,
    [string]$DataRoot = $env:ProgramData, # đổi khi thử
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
        Profile = 'Any'; RemoteAddress = $RemoteAddress
    }
    New-NetFirewallRule @common -Name 'QLPM-Console-TCP-In' -DisplayName "QLPM Console - Kết nối máy học sinh (TCP $TlsPort)" `
        -Description 'QLPM: kênh TLS từ máy học sinh tới máy giáo viên. Do trình cài QLPM Giáo viên tạo, gỡ cài đặt sẽ xóa.' `
        -Protocol TCP -LocalPort $TlsPort | Out-Null
    New-NetFirewallRule @common -Name 'QLPM-Console-UDP-In' -DisplayName "QLPM Console - Dò phòng (UDP $DiscoveryPort)" `
        -Description 'QLPM: máy học sinh broadcast tìm máy giáo viên. Do trình cài QLPM Giáo viên tạo, gỡ cài đặt sẽ xóa.' `
        -Protocol UDP -LocalPort $DiscoveryPort | Out-Null
    Add-Summary "Firewall: mở TCP $TlsPort và UDP $DiscoveryPort cho Console, mọi profile (Domain, Private, Public), nhận từ $($RemoteAddress -join ', ')."

    $profiles = Get-NetConnectionProfile -ErrorAction SilentlyContinue
    foreach ($p in $profiles) { Add-Summary "Mạng '$($p.InterfaceAlias)': $($p.NetworkCategory)" }

    # Địa chỉ để điền "IP máy GV" trên máy HS khi mạng chặn broadcast (bỏ qua card ảo Hyper-V/WSL/VPN)
    $ips = Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object {
        $_.IPAddress -notlike '127.*' -and $_.IPAddress -notlike '169.254.*' -and $_.InterfaceAlias -notmatch '^vEthernet|VirtualBox|VMware|Loopback'
    } | ForEach-Object { "$($_.IPAddress) ($($_.InterfaceAlias))" }
    if ($ips) { Add-Summary "Địa chỉ IP máy này: $($ips -join ', ')" }

    # Cổng đã có chương trình khác giữ thì Console sẽ báo lỗi khi mở phòng (QLPM không chen vào cổng của chương trình khác).
    $busy = @(Get-NetTCPConnection -LocalPort $TlsPort -State Listen -ErrorAction SilentlyContinue | ForEach-Object { "TCP $TlsPort" + '|' + $_.OwningProcess }) +
            @(Get-NetUDPEndpoint -LocalPort $DiscoveryPort -ErrorAction SilentlyContinue | ForEach-Object { "UDP $DiscoveryPort" + '|' + $_.OwningProcess })
    foreach ($b in ($busy | Select-Object -Unique)) {
        $port, $procId = $b -split '\|'
        $name = (Get-Process -Id $procId -ErrorAction SilentlyContinue).ProcessName
        if ($name -ne 'QLPM.Console') {
            Add-Summary "CẢNH BÁO: cổng $port đang bị chương trình '$name' (PID $procId) dùng. Console sẽ không mở được cổng này; đổi cổng trong teacher.json nếu cần chạy song song."
        }
    }
    foreach ($proto in 'tcp', 'udp') {
        $p = if ($proto -eq 'tcp') { $TlsPort } else { $DiscoveryPort }
        $ranges = netsh int ipv4 show excludedportrange protocol=$proto 2>$null |
            ForEach-Object { if ($_ -match '^\s*(\d+)\s+(\d+)') { [pscustomobject]@{ Start = [int]$Matches[1]; End = [int]$Matches[2] } } }
        foreach ($r in $ranges) {
            if ($p -ge $r.Start -and $p -le $r.End) { Add-Summary "CẢNH BÁO: cổng $($proto.ToUpper()) $p nằm trong dải $($r.Start)-$($r.End) Windows giữ riêng (Hyper-V/WSL/Docker)." }
        }
    }
}

# ───── Thư mục bài nộp ─────
$DefaultFolder = Join-Path ($env:SystemDrive + '\') 'QLPM\Bài nộp'
$SettingsDir = Join-Path $DataRoot 'QLPM\giao-vien'
$SettingsFile = Join-Path $SettingsDir 'bai-nop.json'

function Test-Under([string]$path, [string]$folder) {
    $f = $folder.TrimEnd('\')
    $path -eq $f -or $path.StartsWith($f + '\', [StringComparison]::OrdinalIgnoreCase)
}

function Read-FolderSettings {
    if (-not (Test-Path -LiteralPath $SettingsFile -PathType Leaf)) { return $null }
    try {
        $s = [IO.File]::ReadAllText($SettingsFile) | ConvertFrom-Json
        if ($s.format -eq 1 -and $s.folder -is [string] -and $s.folder.Trim() -and $s.folder -notmatch '[\r\n]') { return $s }
    } catch { Write-Log "Không đọc được ${SettingsFile}: $($_.Exception.Message)" }
    $null
}

function Get-CurrentFolder {
    $s = Read-FolderSettings
    if ($s) { $s.folder } else { $DefaultFolder }
}

function Get-ChosenFolder {
    $text = [IO.File]::ReadAllText($FolderFile).Trim().Trim('"')
    if ($text -notmatch '^[A-Za-z]:\\') {
        if ($text.StartsWith('\\')) { throw 'Trình cài không nhận ổ mạng. Hãy chọn thư mục trên máy, rồi đổi sang ổ mạng trong QLPM Console, mục Cài đặt.' }
        throw 'Đường dẫn không hợp lệ. Hãy chọn một thư mục trên máy, ví dụ D:\QLPM\Bài nộp.'
    }
    $full = [IO.Path]::GetFullPath($text)
    if ($full.Length -le 3) { return (Join-Path $full 'QLPM\Bài nộp') }
    $full.TrimEnd('\')
}

# Ném lỗi khi không dùng được, trả các câu cảnh báo
function Test-FolderPlace([string]$folder) {
    if ($folder.Length -gt 100) { throw 'Đường dẫn dài quá 100 ký tự. Hãy chọn thư mục gần gốc ổ hơn.' }
    $drive = New-Object IO.DriveInfo ($folder.Substring(0, 1))
    if ($drive.DriveType -in 'NoRootDirectory', 'CDRom', 'Unknown' -or -not $drive.IsReady) { throw "Không tìm thấy ổ $($folder.Substring(0, 2)). Hãy chọn ổ khác." }
    if ($drive.DriveType -in 'Network', 'Removable') {
        throw 'Trình cài không nhận ổ mạng và ổ tháo được. Hãy chọn thư mục trên máy, rồi đổi trong QLPM Console, mục Cài đặt.'
    }
    if ($folder -ne $DefaultFolder) {
        $system = @($env:SystemRoot, $env:ProgramFiles, ${env:ProgramFiles(x86)}, (Split-Path $DefaultFolder), (Join-Path $DataRoot 'QLPM')) | Where-Object { $_ }
        foreach ($s in $system) { if (Test-Under $folder $s) { throw 'Đây là thư mục của Windows hoặc của phần mềm. Hãy chọn thư mục khác.' } }
        if ($folder -match '\\AppData\\Local\\QLPM(\\|$)') { throw 'Đây là thư mục của Windows hoặc của phần mềm. Hãy chọn thư mục khác.' }
    }
    # Liên kết có thể dẫn vào thư mục hệ thống sau khi đã kiểm: trình cài chạy bằng quyền admin nên không đi qua
    for ($p = $folder; $p -and $p.Length -gt 3; $p = Split-Path $p) {
        $item = Get-Item -LiteralPath $p -Force -ErrorAction SilentlyContinue
        if ($item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Thư mục đi qua liên kết `"$p`". Hãy chọn thư mục thật." }
        if ($item -and -not $item.PSIsContainer) { throw "`"$p`" là một file. Hãy chọn thư mục khác." }
    }
    $others = @($DefaultFolder)
    $s = Read-FolderSettings
    if ($s) { $others += $s.folder; $others += @($s.previous) }
    foreach ($o in $others) {
        if ($o -and $o -ne $folder -and ((Test-Under $folder $o) -or (Test-Under $o $folder))) {
            throw 'Thư mục này nằm trong, hoặc chứa, một thư mục bài nộp khác. Hãy chọn thư mục tách riêng.'
        }
    }
    if ($folder -match '^[A-Za-z]:\\Users\\') { 'Windows hay chặn ghi vào Documents, Desktop và OneDrive. Nên chọn thư mục khác, ví dụ D:\QLPM\Bài nộp.' }
    if ($drive.AvailableFreeSpace -lt 2GB) { 'Ổ này chỉ còn {0:0.#} GB trống.' -f ($drive.AvailableFreeSpace / 1GB) }
}

function Test-FolderWrite([string]$folder) {
    $probe = Join-Path $folder ('~ghi-thu-' + [guid]::NewGuid().ToString('N') + '.tmp')
    try {
        [IO.File]::WriteAllText($probe, $probe)
        if ([IO.File]::ReadAllText($probe) -ne $probe) { throw 'Đọc lại không khớp.' }
    } finally { if ([IO.File]::Exists($probe)) { [IO.File]::Delete($probe) } }
}

function Set-SubmissionFolder([string]$folder) {
    $null = Test-FolderPlace $folder
    if (-not (Test-Path -LiteralPath $folder)) {
        try { $null = [IO.Directory]::CreateDirectory($folder) } catch { throw "Không tạo được thư mục `"$folder`". Hãy chọn ổ hoặc thư mục khác. $($_.Exception.InnerException.Message)" }
        # Chỉ cấp quyền trên thư mục vừa tạo (FR-024). Ổ FAT32, exFAT không có quyền: icacls lỗi cũng không sao, bước ghi thử sẽ nói
        & icacls.exe $folder /grant '*S-1-5-32-545:(OI)(CI)M' | Out-Null
    }
    try { Test-FolderWrite $folder }
    catch { throw "Không ghi được vào `"$folder`". Windows hoặc phần mềm diệt virus có thể đang chặn. Hãy chọn thư mục khác. $($_.Exception.InnerException.Message)" }

    $old = Read-FolderSettings
    if (-not $old -and (Test-Path -LiteralPath $SettingsFile)) { Copy-Item -LiteralPath $SettingsFile "$SettingsFile.hong-$(Get-Date -Format yyyyMMdd-HHmmss)" }
    $previous = @(Get-CurrentFolder)
    if ($old) { $previous += @($old.previous) }
    $previous = @($previous | Where-Object { $_ -and $_ -ne $folder } | Select-Object -Unique)
    foreach ($d in (Split-Path $SettingsDir), $SettingsDir) {
        $item = Get-Item -LiteralPath $d -Force -ErrorAction SilentlyContinue
        if ($item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { [IO.Directory]::Delete($d) } # chỉ gỡ liên kết
        $null = [IO.Directory]::CreateDirectory($d)
    }
    # Console chạy bằng tài khoản thường và cũng ghi file này
    & icacls.exe $SettingsDir /grant '*S-1-5-32-545:(OI)(CI)M' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "icacls lỗi $LASTEXITCODE trên $SettingsDir" }
    $json = [ordered]@{ format = 1; folder = $folder; previous = $previous; changedAt = [DateTimeOffset]::UtcNow.ToString('o'); changedBy = 'setup' } | ConvertTo-Json
    $tmp = "$SettingsFile.tmp"
    if ([IO.File]::Exists($tmp)) { [IO.File]::Delete($tmp) }
    [IO.File]::WriteAllText($tmp, $json, (New-Object Text.UTF8Encoding($false)))
    if ([IO.File]::Exists($SettingsFile)) { [IO.File]::Delete($SettingsFile) }
    [IO.File]::Move($tmp, $SettingsFile)
}

$exit = 0
try {
    Write-Log "== teacher-setup $Action =="
    switch ($Action) {
        'Install' { Install-Qlpm }
        'Uninstall' { Remove-QlpmFirewall }
        'ReadFolder' { Add-Summary (Get-CurrentFolder) }
        'CheckFolder' {
            $folder = Get-ChosenFolder
            $warnings = @(Test-FolderPlace $folder)
            Add-Summary $folder
            foreach ($w in $warnings) { Add-Summary $w; $exit = 2 }
        }
        'PrepareFolder' { $folder = Get-ChosenFolder; Set-SubmissionFolder $folder; Add-Summary $folder }
        'ProbeFolder' { Test-FolderWrite (Get-CurrentFolder) }
    }
} catch {
    $exit = 1
    if ($Action -like '*Folder') { Add-Summary $_.Exception.Message } else { Add-Summary "LỖI: $($_.Exception.Message)" }
    Write-Log ($_ | Out-String)
}
if ($Summary) { [IO.File]::WriteAllLines($Summary, $script:summaryLines, (New-Object Text.UTF8Encoding($true))) }
exit $exit
