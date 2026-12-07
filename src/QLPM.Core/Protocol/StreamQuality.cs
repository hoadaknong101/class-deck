using System.Net.NetworkInformation;

namespace QLPM.Core.Protocol;

/// <summary>
/// Một mức chất lượng hình: cỡ ảnh tối đa, khoảng cách giữa hai khung (FPS) và khoảng chất lượng JPEG
/// cho bộ nén thích ứng (gửi chậm thì giảm về <see cref="MinJpeg"/>, nhanh thì tăng tới <see cref="MaxJpeg"/>).
/// </summary>
public sealed record StreamPreset(string Key, string Name, int MaxWidth, int IntervalMs, int MinJpeg, int MaxJpeg)
{
    public double Fps => 1000.0 / IntervalMs;

    /// <summary>
    /// Cỡ JPEG ước tính của một khung 16:9 ở <see cref="MaxJpeg"/>. Đo trên màn hình Windows thường (2026-12):
    /// 1280×720 ≈ 90–105 KB, 1600×900 ≈ 125–150 KB, 1920×1080 ≈ 205–250 KB. Màn hình nhiều chữ nhỏ/ảnh chụp thì lớn hơn.
    /// </summary>
    public int EstimatedJpegBytes
    {
        get
        {
            double pixels = MaxWidth * (MaxWidth * 9.0 / 16);
            return (int)(pixels * (0.06 + 0.0008 * MaxJpeg));
        }
    }
}

/// <summary>Ba mức chất lượng, chọn riêng cho chiếu màn hình (tới cả lớp) và điều khiển một máy.</summary>
public static class StreamPresets
{
    public const string Low = "low", Medium = "medium", High = "high";
    public static readonly IReadOnlyList<string> Keys = [Low, Medium, High];

    /// <summary>Chiếu tới cả lớp: mỗi khung gửi riêng cho từng máy, nên băng thông nhân theo số máy.</summary>
    public static readonly StreamPreset PresentLow = new(Low, "Tiết kiệm", 1280, 200, 25, 55);
    public static readonly StreamPreset PresentMedium = new(Medium, "Cân bằng", 1600, 100, 30, 65);
    public static readonly StreamPreset PresentHigh = new(High, "Mượt, nét", 1920, 66, 35, 75);

    /// <summary>Điều khiển/xem một máy: chỉ một luồng, chịu được mức cao hơn.</summary>
    public static readonly StreamPreset ControlLow = new(Low, "Tiết kiệm", 1280, 200, 25, 60);
    public static readonly StreamPreset ControlMedium = new(Medium, "Cân bằng", 1600, 100, 30, 75);
    public static readonly StreamPreset ControlHigh = new(High, "Mượt, nét", 1920, 50, 40, 85);

    /// <summary>Khóa lạ hoặc rỗng → "medium".</summary>
    public static string Normalize(string? key) =>
        key?.Trim().ToLowerInvariant() is Low or Medium or High ? key.Trim().ToLowerInvariant() : Medium;

    public static StreamPreset Present(string? key) => Normalize(key) switch
    {
        Low => PresentLow,
        High => PresentHigh,
        _ => PresentMedium,
    };

    public static StreamPreset Control(string? key) => Normalize(key) switch
    {
        Low => ControlLow,
        High => ControlHigh,
        _ => ControlMedium,
    };
}

/// <summary>
/// Tính băng thông khi chiếu unicast (mỗi máy một bản): bytes/khung × số máy × khung/giây.
/// Giới hạn mặc định là một nửa tốc độ card mạng của máy GV, chừa phần còn lại cho ảnh lưới, lệnh, bài nộp.
/// </summary>
public static class Bandwidth
{
    /// <summary>Không đọc được tốc độ card → coi như mạng 100 Mbps.</summary>
    public const long UnknownLinkBps = 100_000_000;

    /// <summary>Cỡ trên dây của một khung: JPEG mã hóa base64 (+1/3) cộng phần JSON/TLS.</summary>
    public static long WireBytes(long jpegBytes) => (jpegBytes + 2) / 3 * 4 + 200;

    /// <summary>Ngân sách chiếu (bit/giây): một nửa tốc độ card, tối đa 1 Gbps.</summary>
    public static long DefaultBudgetBps(long? linkBps) =>
        Math.Min((linkBps is > 0 ? linkBps.Value : UnknownLinkBps) / 2, 1_000_000_000);

    /// <summary>Khoảng cách tối thiểu giữa hai khung để <paramref name="viewers"/> bản sao không vượt ngân sách.</summary>
    public static TimeSpan MinInterval(long wireBytes, int viewers, long budgetBps) =>
        viewers <= 0 || budgetBps <= 0 || wireBytes <= 0
            ? TimeSpan.Zero
            : TimeSpan.FromSeconds(wireBytes * 8.0 * viewers / budgetBps);

    /// <summary>Mbps khi hình thay đổi liên tục (trường hợp xấu nhất: video, cuộn trang, rê chuột liên tục).</summary>
    public static double WorstCaseMbps(StreamPreset preset, int viewers) =>
        WireBytes(preset.EstimatedJpegBytes) * 8.0 * Math.Max(0, viewers) * preset.Fps / 1e6;

    /// <summary>FPS thực tế tối đa khi hình thay đổi liên tục, sau khi áp ngân sách.</summary>
    public static double EffectiveFps(StreamPreset preset, int viewers, long budgetBps)
    {
        var min = MinInterval(WireBytes(preset.EstimatedJpegBytes), viewers, budgetBps);
        return min <= TimeSpan.Zero ? preset.Fps : Math.Min(preset.Fps, 1 / min.TotalSeconds);
    }

    /// <summary>
    /// Tốc độ card mạng LAN của máy này (bit/giây): card Ethernet/Wi-Fi vật lý đang chạy, có IPv4, ưu tiên card có gateway.
    /// Null nếu không đọc được.
    /// </summary>
    public static long? DetectLinkSpeedBps()
    {
        try
        {
            var nics = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up)
                .Where(n => n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.Wireless80211)
                .Where(n => !Net.NetworkInfo.LooksVirtual(n.Description) && !Net.NetworkInfo.LooksVirtual(n.Name))
                .Select(n => (Nic: n, Props: n.GetIPProperties()))
                .Where(x => x.Props.UnicastAddresses.Any(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork))
                .OrderByDescending(x => x.Props.GatewayAddresses.Any(g => g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork))
                .ThenByDescending(x => x.Nic.Speed)
                .ToList();
            long speed = nics.Count > 0 ? nics[0].Nic.Speed : 0;
            return speed > 0 ? speed : null;
        }
        catch (NetworkInformationException)
        {
            return null;
        }
    }

    /// <summary>"1 Gbps", "100 Mbps".</summary>
    public static string FormatBps(long bps) =>
        bps >= 1_000_000_000 ? $"{bps / 1e9:0.#} Gbps" : $"{bps / 1e6:0} Mbps";
}
