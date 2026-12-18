<#
.SYNOPSIS
  Trình cài QLPM Học sinh gọi script này để liệt kê các phòng đang mở trong mạng LAN (Console QLPM đang chạy),
  để người cài chỉ cần chọn tên phòng, không cần student.json.
.DESCRIPTION
  Gửi gói dò {"t":"discover","room":"*"} tới broadcast của từng card mạng (và -Hosts nếu có), nghe trả lời trong
  -Seconds giây. Ghi mỗi phòng một dòng vào -Out (UTF-8): phòng|tên máy GV|IP|cổng TLS|vân tay.
  Chỉ để hiển thị: vân tay được kiểm tra lại khi Helper/Agent kết nối TLS.
#>
param(
    [int]$Port = 47744,
    [double]$Seconds = 2,
    [string[]]$Hosts = @(),
    [Parameter(Mandatory)][string]$Out
)
$ErrorActionPreference = 'Stop'
$lines = New-Object System.Collections.Generic.List[string]
$udp = New-Object System.Net.Sockets.UdpClient (New-Object System.Net.IPEndPoint ([System.Net.IPAddress]::Any, 0))
try {
    $udp.EnableBroadcast = $true
    try { [void]$udp.Client.IOControl([int]-1744830452, [byte[]](0, 0, 0, 0), $null) } catch { }   # SIO_UDP_CONNRESET off
    $request = [Text.Encoding]::UTF8.GetBytes('{"t":"discover","v":1,"room":"*"}')

    $targets = New-Object System.Collections.Generic.List[System.Net.IPAddress]
    $targets.Add([System.Net.IPAddress]::Broadcast)
    foreach ($nic in [System.Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces()) {
        if ($nic.OperationalStatus -ne 'Up' -or $nic.NetworkInterfaceType -eq 'Loopback') { continue }
        foreach ($ua in $nic.GetIPProperties().UnicastAddresses) {
            if ($ua.Address.AddressFamily -ne 'InterNetwork' -or -not $ua.IPv4Mask) { continue }
            $a = $ua.Address.GetAddressBytes(); $m = $ua.IPv4Mask.GetAddressBytes()
            $b = [byte[]](0..3 | ForEach-Object { $a[$_] -bor (255 -bxor $m[$_]) })
            $targets.Add((New-Object System.Net.IPAddress (, $b)))
        }
    }
    foreach ($h in $Hosts) {
        $ip = $null
        if ([System.Net.IPAddress]::TryParse($h, [ref]$ip)) { $targets.Add($ip) }
    }
    foreach ($t in ($targets | Select-Object -Unique)) {
        try { [void]$udp.Send($request, $request.Length, (New-Object System.Net.IPEndPoint ($t, $Port))) } catch { }
    }

    $deadline = [DateTime]::UtcNow.AddSeconds($Seconds)
    $seen = @{}
    while ([DateTime]::UtcNow -lt $deadline) {
        if ($udp.Available -le 0) { Start-Sleep -Milliseconds 50; continue }
        $remote = New-Object System.Net.IPEndPoint ([System.Net.IPAddress]::Any, 0)
        try { $data = $udp.Receive([ref]$remote) } catch { continue }
        try { $p = [Text.Encoding]::UTF8.GetString($data) | ConvertFrom-Json } catch { continue }
        if ($p.t -ne 'teacher' -or -not $p.room -or [int]$p.port -lt 1) { continue }
        $fp = ([string]$p.fp -replace '[:\- ]', '').ToUpperInvariant()
        if ($fp -notmatch '^[0-9A-F]{64}$') { continue }
        $room = [string]$p.room
        if ($room -notmatch '^[A-Za-z0-9_-]{1,32}$') { continue }
        $name = ([string]$p.name -replace '[|\r\n]', ' ').Trim()
        # Một máy GV có nhiều card (vd. Hyper-V) trả lời từ nhiều địa chỉ: giữ một dòng cho mỗi phòng + khóa.
        $key = "$room|$fp"
        if ($seen.ContainsKey($key)) { continue }
        $seen[$key] = $true
        $lines.Add(('{0}|{1}|{2}|{3}|{4}' -f $room, $name, $remote.Address, [int]$p.port, $fp))
    }
} finally {
    $udp.Close()
}
[IO.File]::WriteAllLines($Out, $lines, (New-Object Text.UTF8Encoding($true)))   # BOM: Inno đọc đúng tiếng Việt
exit 0
