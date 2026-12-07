using System.Text.Json.Serialization;
using QLPM.Core.Config;

namespace QLPM.Core.Admin;

/// <summary>helper.room.move: đổi phòng của máy HS (ghi student.json). Máy vào phòng mới ngay, cùng khóa GV.</summary>
public sealed record RoomMoveArgs(string NewRoom)
{
    public string? Validate() => StudentConfig.IsValidRoomId(NewRoom) ? null : "bad-room";
}

/// <summary>Ổ đĩa cố định. Byte.</summary>
public sealed record DiskInfo(string Name, long Total, long Free, string? Label = null)
{
    [JsonIgnore]
    public double FreePercent => Total > 0 ? Free * 100.0 / Total : 0;
}

/// <summary>Card mạng đang hoạt động.</summary>
public sealed record NicInfo(string Name, string Mac, IReadOnlyList<string> Ipv4, string? Gateway, long SpeedMbps, bool Wireless, IReadOnlyList<string> Dns);

/// <summary>Kiểm tra mạng từ máy HS: ping cổng mạng, phân giải tên miền, ra Internet (mili giây; null = không được).</summary>
public sealed record NetCheck(int? GatewayPingMs, int? DnsMs, int? InternetMs, string? DnsName = null)
{
    [JsonIgnore]
    public bool GatewayOk => GatewayPingMs is not null;
    [JsonIgnore]
    public bool DnsOk => DnsMs is not null;
    [JsonIgnore]
    public bool InternetOk => InternetMs is not null;
}

/// <summary>Kết quả agent.inventory: cấu hình phần cứng, hệ điều hành và kiểm tra mạng của một máy.</summary>
public sealed record InventoryReport(
    string Machine,
    string? User,
    string Os,
    string Cpu,
    int Cores,
    long RamBytes,
    IReadOnlyList<DiskInfo> Disks,
    string? Gpu,
    string? Screen,
    IReadOnlyList<NicInfo> Nics,
    long UptimeSeconds,
    string? Manufacturer,
    string? Model,
    NetCheck Net,
    DateTimeOffset CheckedAt)
{
    [JsonIgnore]
    public DiskInfo? SystemDisk => Disks.FirstOrDefault(d => d.Name.StartsWith("C", StringComparison.OrdinalIgnoreCase)) ?? Disks.FirstOrDefault();
    [JsonIgnore]
    public NicInfo? MainNic => Nics.FirstOrDefault(n => n.Gateway is not null) ?? Nics.FirstOrDefault();
}

/// <summary>Các ngưỡng cảnh báo khi xem kết quả kiểm tra máy.</summary>
public static class InventoryHealth
{
    public const long MinRamBytes = 4L << 30;
    public const long MinFreeBytes = 5L << 30;
    public const double MinFreePercent = 10;
    public const int SlowGatewayMs = 50;
    public const long MinLinkMbps = 100;
    public const long LongUptimeSeconds = 7 * 24 * 3600;

    /// <summary>Danh sách cảnh báo (tiếng Việt, ngắn) cho một máy; trống = máy bình thường.</summary>
    public static IReadOnlyList<string> Warnings(InventoryReport r)
    {
        var list = new List<string>();
        if (r.SystemDisk is { } disk && (disk.Free < MinFreeBytes || disk.FreePercent < MinFreePercent))
            list.Add($"Ổ {disk.Name.TrimEnd('\\')} sắp đầy ({Gb(disk.Free)} trống)");
        if (r.RamBytes is > 0 and < MinRamBytes) list.Add($"RAM ít ({Gb(r.RamBytes)})");
        if (r.Nics.Count == 0) list.Add("Không có card mạng hoạt động");
        else if (r.MainNic is { SpeedMbps: > 0 and < MinLinkMbps } nic) list.Add($"Mạng chậm ({nic.SpeedMbps} Mbps)");
        if (!r.Net.GatewayOk) list.Add("Không ping được cổng mạng");
        else if (r.Net.GatewayPingMs > SlowGatewayMs) list.Add($"Ping cổng mạng cao ({r.Net.GatewayPingMs} ms)");
        if (!r.Net.DnsOk) list.Add("Lỗi phân giải tên miền (DNS)");
        if (!r.Net.InternetOk) list.Add("Không ra được Internet");
        if (r.UptimeSeconds > LongUptimeSeconds) list.Add($"Chưa khởi động lại {r.UptimeSeconds / 86400} ngày");
        return list;
    }

    public static string Gb(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.#} GB" : $"{bytes / (double)(1L << 20):0} MB";
}
