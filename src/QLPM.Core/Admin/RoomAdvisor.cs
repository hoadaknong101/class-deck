using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Serialization;

namespace QLPM.Core.Admin;

public enum AdviceLevel { Info, Warning, Urgent }

/// <summary>Một gợi ý xử lý: việc gì, vì sao, những máy nào.</summary>
public sealed record Advice(AdviceLevel Level, string Title, string Detail, IReadOnlyList<string> Machines);

/// <summary>
/// Gợi ý bảo trì cho cả phòng từ kết quả kiểm tra máy và sổ sửa chữa. Chạy bằng luật cố định trên máy GV: không gửi dữ liệu
/// đi đâu, kết quả giải thích được (mỗi gợi ý nói rõ dựa trên số liệu nào). Đây không phải mô hình học máy: nó không đoán
/// được lỗi mà số liệu không cho thấy (ổ cứng sắp hỏng, RAM lỗi…).
/// </summary>
public static class RoomAdvisor
{
    public static readonly TimeSpan StaleAfter = TimeSpan.FromDays(30);
    public static readonly TimeSpan RepairWindow = TimeSpan.FromDays(90);
    public const int FrequentRepairs = 3;
    public static readonly TimeSpan OpenRepairTooLong = TimeSpan.FromDays(14);
    public const long CriticalFreeBytes = 2L << 30;
    public const double WarmRoomCelsius = 60;

    public static IReadOnlyList<Advice> Analyze(IReadOnlyList<InventoryReport> reports, IReadOnlyList<RepairEntry> repairs, DateTimeOffset now)
    {
        var list = new List<Advice>();
        var fresh = reports.Where(r => now - r.CheckedAt <= StaleAfter).ToList();

        // Ổ đĩa
        var fullDisk = fresh.Where(r => r.SystemDisk is { } d && (d.Free < InventoryHealth.MinFreeBytes || d.FreePercent < InventoryHealth.MinFreePercent)).ToList();
        if (fullDisk.Count > 0)
        {
            bool critical = fullDisk.Any(r => r.SystemDisk!.Free < CriticalFreeBytes);
            list.Add(new Advice(critical ? AdviceLevel.Urgent : AdviceLevel.Warning, $"Ổ hệ thống sắp đầy ({fullDisk.Count} máy)",
                "Dọn thư mục Temp, Downloads và bài cũ của HS, chạy Disk Cleanup (cả mục Windows Update). Dưới 2 GB trống Windows " +
                "có thể không cập nhật hoặc không khởi động được." + (fullDisk.Count * 2 >= fresh.Count && fresh.Count >= 3
                    ? " Hơn nửa phòng bị: có thể ảnh máy gốc để ít chỗ trống, nên làm lại ảnh với ổ C lớn hơn." : ""),
                Names(fullDisk)));
        }

        // Nhiệt độ
        var measured = fresh.Where(r => r.MaxCelsius is not null).ToList();
        var hot = measured.Where(r => r.MaxCelsius >= InventoryHealth.HotCelsius).ToList();
        if (hot.Count > 0)
            list.Add(new Advice(AdviceLevel.Warning, $"Máy nóng ({hot.Count} máy)",
                "Vệ sinh bụi quạt CPU và khe gió, kiểm tra quạt còn quay, thay keo tản nhiệt nếu máy trên 3 năm. Máy nóng hay tự tắt " +
                "hoặc treo giữa giờ.", Names(hot)));
        if (measured.Count >= 3 && measured.Count(r => r.MaxCelsius >= WarmRoomCelsius) * 2 > measured.Count)
            list.Add(new Advice(AdviceLevel.Warning, "Cả phòng nóng",
                $"Hơn nửa số máy đo được trên {WarmRoomCelsius:0} °C: kiểm tra điều hòa và thông gió của phòng trước khi vệ sinh từng máy.",
                Names(measured.Where(r => r.MaxCelsius >= WarmRoomCelsius))));

        // Mạng: lỗi chung một cổng mạng (switch/router) hay lỗi riêng từng máy (dây, cổng switch)
        foreach (var group in fresh.Where(r => r.MainNic?.Gateway is not null).GroupBy(r => r.MainNic!.Gateway!))
        {
            var bad = group.Where(r => !r.Net.GatewayOk || r.Net.GatewayPingMs > InventoryHealth.SlowGatewayMs).ToList();
            if (bad.Count == 0) continue;
            int total = group.Count();
            if (total >= 3 && bad.Count * 2 > total)
                list.Add(new Advice(AdviceLevel.Urgent, $"Mạng chung có vấn đề (cổng {group.Key})",
                    $"{bad.Count}/{total} máy ping cổng mạng chậm hoặc không được: lỗi nằm ở switch, dây nối lên switch tổng hoặc router, " +
                    "không phải từng máy. Kiểm tra đèn switch, khởi động lại switch, xem có vòng lặp dây (loop) không.", Names(bad)));
            else
                list.Add(new Advice(AdviceLevel.Warning, $"Mạng chập chờn ở vài máy ({bad.Count})",
                    "Các máy khác cùng mạng vẫn bình thường: kiểm tra dây mạng, đầu bấm RJ45 và cổng switch của các máy này " +
                    "(thử đổi sang cổng khác).", Names(bad)));
        }
        var slowLink = fresh.Where(r => r.MainNic is { SpeedMbps: > 0 and < InventoryHealth.MinLinkMbps, Wireless: false }).ToList();
        if (slowLink.Count > 0)
            list.Add(new Advice(AdviceLevel.Warning, $"Card mạng chỉ chạy 10 Mbps ({slowLink.Count} máy)",
                "Thường do dây hỏng một cặp lõi hoặc đầu bấm lỏng. Thay dây Cat5e/Cat6 hoặc bấm lại đầu; chiếu màn hình và gửi bài " +
                "sẽ rất chậm trên các máy này.", Names(slowLink)));
        var gatewayOk = fresh.Where(r => r.Net.GatewayOk).ToList();
        if (gatewayOk.Count >= 2 && gatewayOk.All(r => !r.Net.DnsOk))
            list.Add(new Advice(AdviceLevel.Urgent, "Không phân giải được tên miền ở mọi máy",
                "Mạng nội bộ vẫn tốt nhưng DNS lỗi: kiểm tra máy chủ DNS/router, hoặc đặt DNS dự phòng trong trang Cấu hình mạng.",
                Names(gatewayOk)));
        else if (gatewayOk.Count >= 2 && gatewayOk.All(r => r.Net.DnsOk && !r.Net.InternetOk))
            list.Add(new Advice(AdviceLevel.Info, "Không máy nào ra được Internet",
                "DNS vẫn chạy nên mạng nội bộ ổn: đường truyền Internet mất, hoặc tường lửa trường đang chặn (có thể là cố ý).",
                Names(gatewayOk)));

        // Phần cứng, phần mềm
        var lowRam = fresh.Where(r => r.RamBytes is > 0 and < InventoryHealth.MinRamBytes).ToList();
        if (lowRam.Count > 0)
            list.Add(new Advice(AdviceLevel.Info, $"RAM dưới 4 GB ({lowRam.Count} máy)",
                "Windows 10/11 cùng trình duyệt sẽ chậm. Nâng lên 8 GB là cách rẻ nhất để máy chạy mượt hơn.", Names(lowRam)));
        var longUp = fresh.Where(r => r.UptimeSeconds > InventoryHealth.LongUptimeSeconds).ToList();
        if (longUp.Count > 0)
            list.Add(new Advice(AdviceLevel.Info, $"Lâu chưa khởi động lại ({longUp.Count} máy)",
                "Khởi động lại để Windows cài xong bản cập nhật và giải phóng bộ nhớ (lưu ý: Fast Startup khiến \"Shut down\" không " +
                "tính là khởi động lại).", Names(longUp)));
        var builds = fresh.Select(r => (r, Build: OsBuild(r.Os))).Where(x => x.Build is not null).ToList();
        if (builds.Count >= 3)
        {
            string common = builds.GroupBy(x => x.Build!).OrderByDescending(g => g.Count()).First().Key;
            var behind = builds.Where(x => string.CompareOrdinal(Pad(x.Build!), Pad(common)) < 0).Select(x => x.r).ToList();
            if (behind.Count > 0)
                list.Add(new Advice(AdviceLevel.Info, $"Windows cũ hơn các máy khác ({behind.Count} máy)",
                    $"Phần lớn phòng đang ở build {common}. Cập nhật các máy này cho đồng bộ (lỗi lạ ở một vài máy hay do lệch bản).",
                    Names(behind)));
        }

        // Sổ sửa chữa
        var recent = repairs.Where(e => now - e.ReportedAt <= RepairWindow).GroupBy(e => e.Machine, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() >= FrequentRepairs).Select(g => g.Key).ToList();
        if (recent.Count > 0)
            list.Add(new Advice(AdviceLevel.Warning, $"Hỏng nhiều lần trong 3 tháng ({recent.Count} máy)",
                $"Từ {FrequentRepairs} lần sửa trở lên: nên kiểm tra kỹ nguồn, RAM, ổ cứng hoặc đề xuất thay máy thay vì sửa lặt vặt.",
                recent.OrderBy(m => m, StringComparer.OrdinalIgnoreCase).ToList()));
        var waiting = repairs.Where(e => e.IsOpen && now - e.ReportedAt > OpenRepairTooLong).Select(e => e.Machine)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(m => m, StringComparer.OrdinalIgnoreCase).ToList();
        if (waiting.Count > 0)
            list.Add(new Advice(AdviceLevel.Warning, $"Lỗi báo hơn 2 tuần chưa xử lý ({waiting.Count} máy)",
                "Xem lại trong Sổ sửa chữa: cần mua linh kiện, báo kỹ thuật, hay đã sửa mà chưa đánh dấu Đã xong?", waiting));

        // Số liệu cũ / thiếu
        var stale = reports.Where(r => now - r.CheckedAt > StaleAfter).ToList();
        if (stale.Count > 0)
            list.Add(new Advice(AdviceLevel.Info, $"Kết quả kiểm tra đã cũ ({stale.Count} máy)",
                "Kiểm tra lại các máy này: gợi ý chỉ dựa trên số liệu trong 30 ngày gần nhất.", Names(stale)));
        if (fresh.Count > 0 && measured.Count == 0)
            list.Add(new Advice(AdviceLevel.Info, "Không đọc được nhiệt độ",
                "Các máy không khai báo cảm biến nhiệt cho Windows (thường gặp ở máy bàn). Muốn theo dõi nhiệt cần phần mềm của hãng " +
                "bo mạch; QLPM không cài driver đọc cảm biến.", []));

        return list.OrderByDescending(a => a.Level).ThenByDescending(a => a.Machines.Count).ToList();
    }

    private static List<string> Names(IEnumerable<InventoryReport> reports) =>
        reports.Select(r => r.Machine).OrderBy(m => m, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>"... (build 22631.4460)" hoặc "(build 22631)" → "22631.4460".</summary>
    internal static string? OsBuild(string os)
    {
        int i = os.LastIndexOf("build ", StringComparison.Ordinal);
        if (i < 0) return null;
        string b = new(os[(i + 6)..].TakeWhile(c => char.IsDigit(c) || c == '.').ToArray());
        return b.Length == 0 ? null : b;
    }

    private static string Pad(string build) => string.Join('.', build.Split('.').Select(p => p.PadLeft(8, '0')));

    /// <summary>Văn bản ngắn (để in, sao chép hoặc đưa cho mô hình cục bộ diễn giải).</summary>
    public static string ToText(IReadOnlyList<Advice> advice)
    {
        if (advice.Count == 0) return "Không có gợi ý: các máy đã kiểm tra đều bình thường.";
        var sb = new StringBuilder();
        foreach (var a in advice)
        {
            string tag = a.Level switch { AdviceLevel.Urgent => "[KHẨN]", AdviceLevel.Warning => "[NÊN LÀM]", _ => "[THAM KHẢO]" };
            sb.AppendLine($"{tag} {a.Title}");
            sb.AppendLine("  " + a.Detail);
            if (a.Machines.Count > 0) sb.AppendLine("  Máy: " + string.Join(", ", a.Machines));
        }
        return sb.ToString().TrimEnd();
    }
}

/// <summary>
/// Tùy chọn: nhờ một mô hình ngôn ngữ chạy NGAY TRÊN MÁY GV (máy chủ kiểu Ollama, API /api/generate) viết lại các gợi ý
/// thành kế hoạch xử lý dễ đọc. Chỉ chấp nhận địa chỉ loopback để số liệu phòng máy không rời máy GV. Mô hình có thể diễn
/// đạt sai: Console luôn hiện kèm các gợi ý gốc từ luật.
/// </summary>
public sealed class LocalModelAdvisor
{
    private readonly HttpClient _http;
    private readonly Uri _endpoint;
    private readonly string _model;

    private LocalModelAdvisor(HttpClient http, Uri endpoint, string model)
    {
        _http = http;
        _endpoint = endpoint;
        _model = model;
    }

    /// <summary>null + lỗi nếu địa chỉ không phải http(s) loopback hoặc tên mô hình sai.</summary>
    public static LocalModelAdvisor? Create(string? url, string? model, HttpClient http, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(url)) { error = "not-configured"; return null; }
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) { error = "bad-url"; return null; }
        if (!uri.IsLoopback) { error = "not-local"; return null; }
        if (string.IsNullOrWhiteSpace(model) || model.Length > 100 || model.Any(char.IsControl)) { error = "bad-model"; return null; }
        return new LocalModelAdvisor(http, new Uri(uri, "/api/generate"), model.Trim());
    }

    public static string BuildPrompt(string room, int machines, IReadOnlyList<Advice> advice) =>
        $"""
        Bạn là kỹ thuật viên phòng máy trường học. Phòng {room} có {machines} máy đã kiểm tra.
        Dưới đây là các phát hiện từ công cụ kiểm tra (chính xác, không được thêm số liệu hay tên máy khác):

        {RoomAdvisor.ToText(advice)}

        Viết kế hoạch xử lý bằng tiếng Việt cho giáo viên phụ trách phòng: xếp theo việc nên làm trước, mỗi việc một dòng,
        nói rõ ai làm được (giáo viên tự làm hay cần kỹ thuật viên), tối đa 200 từ. Không dùng thuật ngữ khó.
        """;

    public async Task<string> ExplainAsync(string prompt, CancellationToken ct)
    {
        using var response = await _http.PostAsJsonAsync(_endpoint, new GenerateRequest(_model, prompt, false), ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<GenerateResponse>(ct).ConfigureAwait(false);
        return body?.Response?.Trim() is { Length: > 0 } text ? text : throw new InvalidDataException("Mô hình không trả lời.");
    }

    private sealed record GenerateRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("prompt")] string Prompt,
        [property: JsonPropertyName("stream")] bool Stream);

    private sealed record GenerateResponse([property: JsonPropertyName("response")] string? Response);
}
