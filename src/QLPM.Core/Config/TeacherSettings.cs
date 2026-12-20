using System.Text.Json;
using QLPM.Core.Protocol;

namespace QLPM.Core.Config;

/// <summary>Thiết lập Console GV (%LocalAppData%\QLPM\teacher.json).</summary>
public sealed class TeacherSettings
{
    public string RoomId { get; set; } = "PHONG-1";
    public string TeacherName { get; set; } = Environment.MachineName;
    /// <summary>"0.0.0.0" = mọi card mạng. Dùng "127.0.0.1" khi thử trên một máy.</summary>
    public string ListenAddress { get; set; } = "0.0.0.0";
    public int TlsPort { get; set; } = ProtocolConstants.DefaultTlsPort;
    public int DiscoveryPort { get; set; } = ProtocolConstants.DefaultDiscoveryPort;
    /// <summary>
    /// Dải mạng (CIDR) có máy GV, ghi vào student.json khi xuất để máy HS ở Wi-Fi/VLAN khác quét tìm GV khi IP máy GV đổi.
    /// Rỗng = chỉ dùng IP hiện tại của máy GV và broadcast. Vd. ["192.168.0.0/22"].
    /// </summary>
    public List<string> DiscoveryNetworks { get; set; } = [];
    public int HeartbeatSeconds { get; set; } = ProtocolConstants.DefaultHeartbeatSeconds;
    /// <summary>Giao diện Console: "light", "dark" hoặc "system" (theo Windows).</summary>
    public string Theme { get; set; } = "system";
    /// <summary>Chất lượng ảnh màn hình: "auto" (theo số máy), "high", "medium", "low".</summary>
    public string ThumbQuality { get; set; } = "auto";
    /// <summary>Cách xem phòng máy lần trước: "tiles" (màn hình), "list" (danh sách), "map" (sơ đồ).</summary>
    public string RoomView { get; set; } = "tiles";
    /// <summary>Lớp đang dạy (vd. 10A1): bài nộp xếp theo lớp.</summary>
    public string ClassName { get; set; } = "";
    /// <summary>Mã bài mặc định khi giao bài (vd. BaiTap01).</summary>
    public string AssignmentCode { get; set; } = "";
    /// <summary>Khóa chuột/bàn phím học sinh trong lúc GV chiếu màn hình.</summary>
    public bool PresentLockInput { get; set; } = true;
    /// <summary>Mức chất lượng khi chiếu màn hình cho cả lớp: "low", "medium", "high" (xem StreamPresets).</summary>
    public string PresentQuality { get; set; } = StreamPresets.Medium;
    /// <summary>Mức chất lượng khi xem/điều khiển một máy HS.</summary>
    public string ControlQuality { get; set; } = StreamPresets.Medium;
    /// <summary>Thanh công cụ cửa sổ chính đang thu gọn (nhớ cho lần sau).</summary>
    public bool ToolbarCollapsed { get; set; }
    /// <summary>Thanh công cụ cửa sổ điều khiển máy HS đang thu gọn (nhớ cho lần sau).</summary>
    public bool ControlToolbarCollapsed { get; set; }
    /// <summary>Menu bên trái đang thu gọn (chỉ hiện icon).</summary>
    public bool SidebarCollapsed { get; set; }
    /// <summary>Phòng đã chuyển danh sách học sinh (trang Học sinh cũ) sang Quản lý lớp học.</summary>
    public List<string> RoomStudentsImported { get; set; } = [];
    /// <summary>Màn hình máy GV chiếu lần trước (id thiết bị, vd. \\.\DISPLAY2); rỗng = màn hình chính.</summary>
    public string PresentDisplay { get; set; } = "";
    /// <summary>
    /// Bắt buộc máy HS chứng minh khóa máy (do Helper giữ). Tắt chỉ khi thử nghiệm với Agent không có Helper:
    /// khi đó máy đã duyệt nhưng chưa pin khóa được tin theo tên máy như trước.
    /// </summary>
    public bool RequireMachineAuth { get; set; } = true;
    /// <summary>
    /// Cách chiếu màn hình GV: "auto" = H.264 cho máy hỗ trợ (máy cũ vẫn JPEG), "jpeg" = luôn JPEG như trước.
    /// </summary>
    public string PresentCodec { get; set; } = "auto";
    /// <summary>Nhóm multicast cho H.264; rỗng = gửi từng máy qua TLS (khi switch không hỗ trợ IGMP).</summary>
    public string MulticastGroup { get; set; } = "239.255.77.77";
    public int MulticastPort { get; set; } = ProtocolConstants.DefaultMulticastPort;
    /// <summary>TTL gói multicast: 1 = chỉ trong mạng LAN của phòng (không qua router).</summary>
    public int MulticastTtl { get; set; } = 1;
    /// <summary>
    /// Bật máy qua VLAN: độ dài tiền tố coi là "cùng mạng" cho máy HS ở mạng khác (Console không biết mặt nạ của mạng đó).
    /// 24 = 255.255.255.0.
    /// </summary>
    public int WakeSubnetPrefix { get; set; } = 24;
    /// <summary>Trợ lý AI: Ollama trên máy này hoặc Amazon Bedrock (API key cất riêng, mã hóa: xem AiKeyStore).</summary>
    public QLPM.Core.Ai.AiSettings Ai { get; set; } = new();

    /// <summary>Địa chỉ nhóm multicast hợp lệ (239.x/224.x…) hoặc null nếu tắt/sai.</summary>
    public System.Net.IPEndPoint? MulticastEndPoint() =>
        System.Net.IPAddress.TryParse(MulticastGroup, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
        (ip.GetAddressBytes()[0] & 0xF0) == 0xE0 && MulticastPort is > 0 and < 65536
            ? new System.Net.IPEndPoint(ip, MulticastPort) : null;

    /// <summary>
    /// teacher.json của bản 0.1.0 lưu sẵn 7443/7444/7445, trùng cổng ứng dụng quản lý phòng máy khác. Đúng nguyên bộ
    /// cổng cũ (tức là chưa ai đổi tay) thì chuyển sang cổng mới. true nếu đã đổi.
    /// </summary>
    public bool MigrateLegacyPorts()
    {
        var changed = false;
        if (TlsPort == ProtocolConstants.LegacyTlsPort && DiscoveryPort == ProtocolConstants.LegacyDiscoveryPort)
        {
            TlsPort = ProtocolConstants.DefaultTlsPort;
            DiscoveryPort = ProtocolConstants.DefaultDiscoveryPort;
            changed = true;
        }
        if (MulticastPort == ProtocolConstants.LegacyMulticastPort)
        {
            MulticastPort = ProtocolConstants.DefaultMulticastPort;
            changed = true;
        }
        return changed;
    }

    public static string DefaultPath => Path.Combine(QlpmPaths.UserDataDir, "teacher.json");

    public static TeacherSettings LoadOrDefault(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var loaded = JsonSerializer.Deserialize<TeacherSettings>(File.ReadAllText(path), QlpmJson.Options) ?? new();
                loaded.MigrateLegacyPorts();
                return loaded;
            }
        }
        catch (JsonException)
        {
            // file hỏng → dùng mặc định
        }
        return new TeacherSettings();
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, QlpmJson.Pretty));
    }
}
