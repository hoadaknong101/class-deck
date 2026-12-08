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

/// <summary>Nhiệt độ một vùng ACPI (°C). Không phải nhiệt độ nhân CPU.</summary>
public sealed record ThermalReading(string Zone, double Celsius);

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
    DateTimeOffset CheckedAt,
    IReadOnlyList<ThermalReading>? Temperatures = null)
{
    /// <summary>Nhiệt độ cao nhất trong các vùng đo được; null = máy không báo (thường gặp, xem ThermalReader).</summary>
    [JsonIgnore]
    public double? MaxCelsius => Temperatures is { Count: > 0 } t ? t.Max(x => x.Celsius) : null;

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
    /// <summary>Vùng ACPI thường thấp hơn nhân CPU 10–20 °C: 80 °C ở vùng này đã là nóng thật.</summary>
    public const double HotCelsius = 80;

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
        if (r.MaxCelsius is >= HotCelsius and var hot) list.Add($"Nóng ({hot:0} °C)");
        if (r.UptimeSeconds > LongUptimeSeconds) list.Add($"Chưa khởi động lại {r.UptimeSeconds / 86400} ngày");
        return list;
    }

    public static string Gb(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.#} GB" : $"{bytes / (double)(1L << 20):0} MB";
}

/// <summary>
/// Cài phần mềm hàng loạt theo đợt: <see cref="CanaryCount"/> máy cài thử trước (phải thành công hết), sau đó các đợt
/// <see cref="BatchSize"/> máy (0 = các máy còn lại một đợt). <see cref="StopOnFailure"/>: đợt nào có máy lỗi thì dừng các đợt sau.
/// </summary>
public sealed record RolloutOptions(int CanaryCount = 1, int BatchSize = 0, bool StopOnFailure = true, int PauseSeconds = 0)
{
    public const int MaxCanary = 10;
    public const int MaxPauseSeconds = 3600;

    public RolloutOptions Normalize() => this with
    {
        CanaryCount = Math.Clamp(CanaryCount, 0, MaxCanary),
        BatchSize = Math.Max(0, BatchSize),
        PauseSeconds = Math.Clamp(PauseSeconds, 0, MaxPauseSeconds),
    };
}

/// <summary>Một đợt cài: số thứ tự (từ 1), có phải đợt cài thử không, các máy.</summary>
public sealed record RolloutWave<T>(int Number, bool Canary, IReadOnlyList<T> Targets);

public static class RolloutPlan
{
    /// <summary>Chia các máy thành đợt theo thứ tự cho sẵn. Chỉ một máy thì không cần cài thử riêng.</summary>
    public static List<RolloutWave<T>> Waves<T>(IReadOnlyList<T> targets, RolloutOptions options)
    {
        var o = options.Normalize();
        var waves = new List<RolloutWave<T>>();
        int index = 0;
        if (o.CanaryCount > 0 && targets.Count > 1)
        {
            int canary = Math.Min(o.CanaryCount, targets.Count - 1); // luôn còn máy cho đợt sau
            waves.Add(new RolloutWave<T>(1, true, targets.Take(canary).ToList()));
            index = canary;
        }
        int size = o.BatchSize <= 0 ? int.MaxValue : o.BatchSize;
        while (index < targets.Count)
        {
            var batch = targets.Skip(index).Take(size).ToList();
            waves.Add(new RolloutWave<T>(waves.Count + 1, false, batch));
            index += batch.Count;
        }
        return waves;
    }

    /// <summary>Có cài tiếp đợt sau không: đợt cài thử phải thành công hết; đợt thường lỗi thì dừng nếu chọn StopOnFailure.</summary>
    public static bool ShouldContinue(bool canaryWave, int failedInWave, RolloutOptions options) =>
        failedInWave == 0 || (!canaryWave && !options.StopOnFailure);

    /// <summary>Mô tả ngắn cho GV xem trước: "Đợt 1 (cài thử): 1 máy · Đợt 2–4: 10 máy mỗi đợt".</summary>
    public static string Describe<T>(IReadOnlyList<RolloutWave<T>> waves)
    {
        if (waves.Count == 0) return "Không có máy nào.";
        if (waves.Count == 1) return $"Cài cùng lúc {waves[0].Targets.Count} máy (tối đa 5 máy nhận file cùng lúc).";
        var parts = new List<string>();
        foreach (var w in waves)
            parts.Add($"Đợt {w.Number}{(w.Canary ? " (cài thử)" : "")}: {w.Targets.Count} máy");
        return string.Join(" · ", parts.Count > 6 ? parts.Take(5).Append($"… tổng {waves.Count} đợt") : parts);
    }
}
