<#
.SYNOPSIS
  Phần việc hệ thống của trình cài QLPM Học sinh. Trình cài (Inno Setup) gọi script này với quyền admin.
.DESCRIPTION
  -Action Stop       Dừng Agent, Helper Service, xóa Scheduled Task (trước khi chép file mới).
  -Action Install    Ghi student.json + khóa ACL, tạo Helper Service, Scheduled Task, luật firewall, chạy và kiểm tra.
  -Action Uninstall  Gỡ mọi thứ ở trên (file chương trình do trình gỡ cài đặt xóa).
  Kết quả ngắn gọn (để hiện ở trang cuối của trình cài) ghi vào -Summary, nhật ký đầy đủ vào -Log.
#>
param(
    [Parameter(Mandatory)][ValidateSet('Stop', 'Install', 'Uninstall')][string]$Action,
    [string]$AppDir = (Join-Path $env:ProgramFiles 'QLPM'),
    [string]$RoomId,
    [string]$Fingerprint,
    [string]$TeacherHost = '',
    # student.json Console xuất: lấy thêm teacherHints/discoveryNetworks (dò GV ở Wi-Fi/VLAN khác)
    [string]$SourceConfig = '',
    # IP máy GV vừa thấy khi chọn phòng trong trình cài (ghi vào teacherHints, cách nhau bởi dấu phẩy)
    [string]$TeacherHints = '',
    [int]$TeacherPort = 47743,
    [int]$DiscoveryPort = 47744,
    [string]$Summary,
    [string]$Log,
    [switch]$KeepData
)
$ErrorActionPreference = 'Stop'
$ServiceName = 'QLPMHelper'
$TaskPath = '\QLPM\'
$TaskName = 'QLPM Agent'
$DataDir = Join-Path $env:ProgramData 'QLPM'
$AgentExe = Join-Path $AppDir 'Agent\QLPM.Agent.exe'
$HelperExe = Join-Path $AppDir 'Helper\QLPM.Helper.exe'
$FwGroup = 'QLPM Học sinh'
$FwRules = @('QLPM-Agent-UDP-In', 'QLPM-Helper-UDP-In')
$script:summaryLines = New-Object System.Collections.Generic.List[string]

function Write-Log([string]$msg) {
    $line = '{0:HH:mm:ss} {1}' -f (Get-Date), $msg
    if ($Log) { Add-Content -LiteralPath $Log -Value $line -Encoding UTF8 }
}
function Add-Summary([string]$msg) { $script:summaryLines.Add($msg); Write-Log "KQ: $msg" }

function Stop-Qlpm {
    Get-ScheduledTask -TaskPath $TaskPath -ErrorAction SilentlyContinue | Unregister-ScheduledTask -Confirm:$false -ErrorAction SilentlyContinue
    Get-Process -Name 'QLPM.Agent' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    if (Get-Service $ServiceName -ErrorAction SilentlyContinue) {
        Stop-Service $ServiceName -Force -ErrorAction SilentlyContinue
        & sc.exe delete $ServiceName | Out-Null
    }
    # Helper có thể còn tiến trình con (--input-proxy) giữ file
    Get-Process -Name 'QLPM.Helper' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    for ($i = 0; $i -lt 20 -and (Get-Service $ServiceName -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 250 }
    Write-Log 'Đã dừng Agent, Helper, xóa task.'
}

function Remove-QlpmFirewall {
    foreach ($n in $FwRules) { Get-NetFirewallRule -Name $n -ErrorAction SilentlyContinue | Remove-NetFirewallRule }
    Get-NetFirewallRule -Group $FwGroup -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    # Luật Windows tự tạo khi ai đó bấm Hủy ở hộp thoại "Windows Defender Firewall đã chặn...": thường là luật CHẶN,
    # mà luật chặn thắng luật cho phép. Xóa luật chặn gắn với exe Agent/Helper và luật cũ của bản đã cài.
    Get-NetFirewallApplicationFilter -ErrorAction SilentlyContinue |
        Where-Object { $_.Program -match '\\QLPM\.(Agent|Helper)\.exe$' } |
        Get-NetFirewallRule -ErrorAction SilentlyContinue |
        Where-Object { $FwRules -notcontains $_.Name -and ($_.Action -eq 'Block' -or ($_ | Get-NetFirewallApplicationFilter).Program -like "$AppDir\*") } |
        ForEach-Object { Write-Log "Xóa luật firewall cũ: $($_.DisplayName) ($($_.Action))"; $_ | Remove-NetFirewallRule }
}

function Install-Qlpm {
    # --- cấu hình ---
    if ($RoomId -notmatch '^[A-Za-z0-9_-]{1,32}$') { throw "Tên phòng không hợp lệ: '$RoomId'" }
    $fp = ($Fingerprint -replace '[:\- ]', '').ToUpperInvariant()
    # Trống = chưa ghép đôi: Helper tự ghép với máy GV duy nhất đang mở phòng này (xem TeacherPairing).
    if ($fp -and $fp -notmatch '^[0-9A-F]{64}$') { throw 'Vân tay GV phải gồm 64 ký tự hex, hoặc để trống để tự ghép.' }
    foreach ($f in $AgentExe, $HelperExe) { if (-not (Test-Path -LiteralPath $f)) { throw "Thiếu $f" } }

    # Bỏ dấu "tải từ Internet" (Mark of the Web) nếu bộ cài được giải nén kèm dấu này
    Get-ChildItem -LiteralPath $AppDir -Recurse -File -ErrorAction SilentlyContinue | Unblock-File -ErrorAction SilentlyContinue

    # ProgramData mặc định cho Users tạo/ghi file: khóa lại để HS không sửa được vân tay đã pin
    New-Item -ItemType Directory -Force -Path $DataDir | Out-Null
    & icacls.exe $DataDir /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-32-545:(OI)(CI)RX' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "icacls lỗi $LASTEXITCODE trên $DataDir" }
    $cfgPath = Join-Path $DataDir 'student.json'
    $old = $null
    if (Test-Path -LiteralPath $cfgPath) {
        try { $old = Get-Content -LiteralPath $cfgPath -Raw -Encoding UTF8 | ConvertFrom-Json }
        catch { Write-Log "student.json cũ không đọc được, ghi mới: $($_.Exception.Message)" }
    }
    # Cài lại cùng phòng mà không có vân tay: giữ khóa GV máy đã ghép trước đó (không bỏ ghép đôi).
    if (-not $fp -and $old -and [string]$old.roomId -eq $RoomId) {
        $keep = ([string]$old.teacherFingerprint -replace '[:\- ]', '').ToUpperInvariant()
        if ($keep -match '^[0-9A-F]{64}$') { $fp = $keep; Write-Log "Giữ vân tay GV đã ghép: $fp" }
    }
    $cfg = [ordered]@{
        roomId             = $RoomId
        teacherFingerprint = $fp
        teacherHost        = $TeacherHost.Trim()
        teacherPort        = $TeacherPort
        discoveryPort      = $DiscoveryPort
    }
    # Cài lại / nâng cấp (kể cả cập nhật từ Console): giữ các trường Helper đã ghi.
    # updatePublishers: người ký được phép phát hành bản cập nhật. next/previousTeacherFingerprint: đang đổi khóa GV,
    # chỉ giữ khi vẫn cùng khóa GV (cài bằng student.json của khóa khác là pin lại từ đầu).
    if ($old) {
        $hex = { param($v) ([string]$v -replace '[:\- ]', '').ToUpperInvariant() }
        $pubs = @($old.updatePublishers | ForEach-Object { & $hex $_ } | Where-Object { $_ -match '^[0-9A-F]{64}$' })
        if ($pubs.Count -gt 0) { $cfg.updatePublishers = $pubs }
        $oldFp = & $hex $old.teacherFingerprint
        $oldNext = & $hex $old.nextTeacherFingerprint
        if ($oldFp -eq $fp) {
            if ($oldNext -match '^[0-9A-F]{64}$') { $cfg.nextTeacherFingerprint = $oldNext }
            if ((& $hex $old.previousTeacherFingerprint) -match '^[0-9A-F]{64}$') { $cfg.previousTeacherFingerprint = & $hex $old.previousTeacherFingerprint }
        } elseif ($oldNext -eq $fp -and $oldFp -match '^[0-9A-F]{64}$') {
            $cfg.previousTeacherFingerprint = $oldFp   # cài bằng student.json của khóa mới giữa lúc đổi khóa
        }
    }
    # Dò GV qua mạng con: lấy từ file Console xuất, không có thì giữ của cấu hình đang dùng.
    $src = $null
    if ($SourceConfig -and (Test-Path -LiteralPath $SourceConfig)) {
        try { $src = Get-Content -LiteralPath $SourceConfig -Raw -Encoding UTF8 | ConvertFrom-Json }
        catch { Write-Log "Không đọc được $SourceConfig : $($_.Exception.Message)" }
    }
    foreach ($k in 'teacherHints', 'discoveryNetworks') {
        $v = @()
        if ($k -eq 'teacherHints' -and $TeacherHints) { $v += @($TeacherHints -split '[,; ]+') }
        if ($src -and $src.$k) { $v += @($src.$k) } elseif ($old -and $old.$k) { $v += @($old.$k) }
        $max = if ($k -eq 'teacherHints') { 8 } else { 16 }   # = DiscoveryPlan.MaxHints / MaxNetworks
        $v = @($v | ForEach-Object { ([string]$_).Trim() } | Where-Object { $_ -match '^[A-Za-z0-9.\-/:]{1,253}$' } | Select-Object -Unique | Select-Object -First $max)
        if ($v.Count -gt 0) { $cfg[$k] = $v }
    }
    $json = $cfg | ConvertTo-Json
    [IO.File]::WriteAllText($cfgPath, $json, (New-Object Text.UTF8Encoding($false)))
    Write-Log "Đã ghi student.json: phòng $RoomId, vân tay '$fp', host '$TeacherHost'"
    if (-not $fp) { Add-Summary "Phòng $RoomId`: chưa có vân tay máy GV, máy này sẽ tự ghép với máy GV duy nhất đang mở phòng $RoomId." }

    # --- Bản cũ (12/2026) từng bật SoftwareSASGeneration cho nút "Ctrl+Alt+Del" từ xa; chức năng đã bỏ nên trả lại
    # đúng giá trị QLPM đã đặt (có dấu SasPolicySet). Chính sách do trường tự đặt thì không đụng tới.
    if ((Get-ItemProperty -Path 'HKLM:\SOFTWARE\QLPM' -Name SasPolicySet -ErrorAction SilentlyContinue).SasPolicySet -eq 1) {
        Remove-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System' -Name SoftwareSASGeneration -ErrorAction SilentlyContinue
        Remove-ItemProperty -Path 'HKLM:\SOFTWARE\QLPM' -Name SasPolicySet -ErrorAction SilentlyContinue
        Write-Log 'Đã gỡ SoftwareSASGeneration do bản QLPM cũ đặt.'
    }

    # --- Helper Service (LocalSystem) ---
    if (-not [Diagnostics.EventLog]::SourceExists($ServiceName)) { New-EventLog -LogName Application -Source $ServiceName }
    New-Service -Name $ServiceName -BinaryPathName "`"$HelperExe`"" -DisplayName 'QLPM Helper' `
        -Description 'QLPM: thực thi lệnh quản trị đã được giáo viên ký.' -StartupType Automatic | Out-Null
    & sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/5000/restart/30000 | Out-Null
    Write-Log 'Đã tạo service QLPMHelper.'

    # --- Agent: chạy khi mỗi người dùng đăng nhập, quyền thường ---
    $taskAction = New-ScheduledTaskAction -Execute $AgentExe
    $trigger = New-ScheduledTaskTrigger -AtLogOn
    $principal = New-ScheduledTaskPrincipal -GroupId 'S-1-5-32-545' -RunLevel Limited
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
        -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1) -MultipleInstances IgnoreNew
    Register-ScheduledTask -TaskPath $TaskPath -TaskName $TaskName -Action $taskAction -Trigger $trigger `
        -Principal $principal -Settings $settings -Force | Out-Null
    Write-Log 'Đã tạo Scheduled Task.'

    # --- Firewall: mọi profile (Domain, Private, Public), chỉ dải IP nội bộ ---
    Remove-QlpmFirewall
    # Agent không mở cổng nghe nào. Luật này cho phép gói trả lời dò phòng (UDP unicast từ máy GV về cổng tạm của Agent)
    # kể cả khi chính sách nhóm tắt "unicast response to broadcast", và tránh hộp thoại hỏi firewall.
    New-NetFirewallRule -Name 'QLPM-Agent-UDP-In' -DisplayName 'QLPM Agent - Nhận trả lời dò máy GV (UDP)' -Group $FwGroup `
        -Description 'QLPM: máy giáo viên trả lời gói dò phòng. Do trình cài QLPM Học sinh tạo, gỡ cài đặt sẽ xóa.' `
        -Direction Inbound -Action Allow -Protocol UDP -Program $AgentExe -Profile Any -RemoteAddress LocalSubnet, 10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16 | Out-Null
    # Helper (SYSTEM) cũng dò máy GV khi máy chưa ghép đôi (cài chỉ với tên phòng).
    New-NetFirewallRule -Name 'QLPM-Helper-UDP-In' -DisplayName 'QLPM Helper - Nhận trả lời dò máy GV khi ghép đôi (UDP)' -Group $FwGroup `
        -Description 'QLPM: máy giáo viên trả lời gói dò phòng khi ghép đôi lần đầu. Do trình cài QLPM Học sinh tạo, gỡ cài đặt sẽ xóa.' `
        -Direction Inbound -Action Allow -Protocol UDP -Program $HelperExe -Profile Any -RemoteAddress LocalSubnet, 10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16 | Out-Null
    $profiles = (Get-NetConnectionProfile -ErrorAction SilentlyContinue | ForEach-Object { "$($_.InterfaceAlias): $($_.NetworkCategory)" }) -join ', '
    Add-Summary "Firewall: đã tạo luật cho Agent (mọi profile). Mạng hiện tại: $profiles"

    # --- chạy ---
    Start-Service $ServiceName
    Start-Sleep -Seconds 2
    $svc = Get-Service $ServiceName
    if ($svc.Status -eq 'Running') { Add-Summary 'Helper Service: đang chạy.' }
    else { Add-Summary "Helper Service: CHƯA chạy (trạng thái $($svc.Status)). Xem Event Viewer > Application > QLPMHelper." }

    Start-ScheduledTask -TaskPath $TaskPath -TaskName $TaskName -ErrorAction SilentlyContinue
    Add-Summary 'Agent: đã đăng ký chạy khi học sinh đăng nhập.'

    # --- dò thử máy GV bằng chính Agent (đi qua đúng luật firewall của Agent) ---
    $out = Join-Path $env:TEMP ("qlpm-probe-{0}.txt" -f [guid]::NewGuid().ToString('N'))
    $p = Start-Process -FilePath $AgentExe -ArgumentList '--probe', '--timeout', '4', '--out', "`"$out`"" -PassThru -WindowStyle Hidden
    if (-not $p.WaitForExit(45000)) { $p.Kill() }   # máy chưa ghép đôi: probe chờ Helper ghép (tối đa ~25 s)
    $res = if (Test-Path $out) { (Get-Content $out -Raw).Trim() } else { '' }
    Remove-Item $out -ErrorAction SilentlyContinue
    Write-Log "Probe: $res"
    switch -Regex ($res) {
        '^ok (\S+)' { Add-Summary "Kết nối thử: ĐÃ THẤY máy GV tại $($Matches[1])." }
        '^tcpfail (\S+)' { Add-Summary "Kết nối thử: thấy máy GV tại $($Matches[1]) nhưng không mở được cổng TLS. Kiểm tra firewall máy GV (cài lại bằng trình cài QLPM Giáo viên)." }
        '^notfound' {
            Add-Summary 'Kết nối thử: CHƯA thấy máy GV. Agent vẫn tự dò lại liên tục.'
            Add-Summary '  Kiểm tra: Console đang mở đúng phòng; máy GV cài bằng trình cài QLPM Giáo viên (để có luật firewall); hai máy cùng mạng nội bộ; Wi-Fi không bật cách ly máy khách (AP/client isolation). Máy HS ở Wi-Fi/VLAN khác máy GV: dùng student.json xuất từ Console bản mới (có sẵn IP máy GV), hoặc cài lại và điền địa chỉ IP máy GV.'
        }
        '^ambiguous (.*)' {
            Add-Summary "Kết nối thử: CÓ NHIỀU máy GV cùng mở phòng $RoomId ($($Matches[1])). Máy này KHÔNG tự ghép."
            Add-Summary '  Đặt tên phòng khác nhau cho từng máy GV, hoặc cài lại và chọn đúng máy GV trong danh sách phòng.'
        }
        '^unpaired' { Add-Summary "Kết nối thử: chưa ghép đôi xong với máy GV ($res). Helper vẫn tự thử lại mỗi 10 giây." }
        default { Add-Summary "Kết nối thử: không chạy được ($res)." }
    }

    # WebView2 (cửa sổ bài giảng)
    $wv = 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
    if (-not (Get-ItemProperty $wv -ErrorAction SilentlyContinue).pv) {
        Add-Summary 'Lưu ý: máy chưa có Microsoft Edge WebView2 Runtime, bài giảng HTML sẽ không mở được.'
    }
}

function Uninstall-Qlpm {
    Stop-Qlpm
    if ((Get-ItemProperty -Path 'HKLM:\SOFTWARE\QLPM' -Name SasPolicySet -ErrorAction SilentlyContinue).SasPolicySet -eq 1) {
        Remove-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System' -Name SoftwareSASGeneration -ErrorAction SilentlyContinue
        Remove-Item -Path 'HKLM:\SOFTWARE\QLPM' -Recurse -Force -ErrorAction SilentlyContinue
        Write-Log 'Đã gỡ SoftwareSASGeneration do QLPM đặt.'
    }
    Remove-QlpmFirewall
    if (-not $KeepData -and (Test-Path $DataDir)) {
        Remove-Item $DataDir -Recurse -Force -ErrorAction SilentlyContinue
        Write-Log "Đã xóa $DataDir"
    }
    if ([Diagnostics.EventLog]::SourceExists($ServiceName)) { Remove-EventLog -Source $ServiceName -ErrorAction SilentlyContinue }
}

$exit = 0
try {
    Write-Log "== student-setup $Action =="
    switch ($Action) {
        'Stop' { Stop-Qlpm }
        'Install' { Stop-Qlpm; Install-Qlpm }
        'Uninstall' { Uninstall-Qlpm }
    }
} catch {
    $exit = 1
    Add-Summary "LỖI: $($_.Exception.Message)"
    Write-Log ($_ | Out-String)
}
if ($Summary) { [IO.File]::WriteAllLines($Summary, $script:summaryLines, (New-Object Text.UTF8Encoding($true))) }
exit $exit
