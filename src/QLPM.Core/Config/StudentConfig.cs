using System.Text.Json;
using System.Text.RegularExpressions;
using QLPM.Core.Protocol;
using QLPM.Core.Security;

namespace QLPM.Core.Config;

/// <summary>
/// Cấu hình máy học sinh (student.json), do Console GV xuất ra và script cài đặt chép vào %ProgramData%\QLPM.
/// Khác bản gốc: KHÔNG có roomKey dùng chung. Gốc tin cậy duy nhất là vân tay khóa công khai GV.
/// </summary>
public sealed partial class StudentConfig
{
    public string RoomId { get; set; } = "";
    public string TeacherFingerprint { get; set; } = "";
    /// <summary>Để trống = dò GV theo tên phòng qua UDP broadcast.</summary>
    public string TeacherHost { get; set; } = "";
    public int TeacherPort { get; set; } = ProtocolConstants.DefaultTlsPort;
    public int DiscoveryPort { get; set; } = ProtocolConstants.DefaultDiscoveryPort;

    /// <summary>
    /// IP/tên máy GV lúc Console xuất file. Agent hỏi thẳng các địa chỉ này trước broadcast, nên vẫn thấy GV khi máy HS
    /// ở Wi-Fi/VLAN khác (broadcast không qua router). Chỉ là gợi ý: GV vẫn phải đúng vân tay.
    /// </summary>
    public List<string>? TeacherHints { get; set; }

    /// <summary>
    /// Dải mạng (CIDR, vd. "192.168.0.0/22") Agent quét thêm khi không thấy GV qua gợi ý và broadcast, cho trường hợp IP
    /// máy GV đổi (DHCP). Tổng tối đa <see cref="Discovery.DiscoveryPlan.MaxSweepAddresses"/> địa chỉ.
    /// </summary>
    public List<string>? DiscoveryNetworks { get; set; }

    /// <summary>
    /// Khóa GV mới đang chờ thay khóa hiện tại (lệnh helper.trust.rotate, ký bằng khóa hiện tại). Trong lúc chờ,
    /// máy tin cả hai khóa; lệnh ký hợp lệ đầu tiên bằng khóa mới sẽ đẩy nó lên thành khóa hiện tại.
    /// </summary>
    public string? NextTeacherFingerprint { get; set; }

    /// <summary>Khóa GV trước lần đổi gần nhất (chỉ để tra cứu, KHÔNG còn được tin).</summary>
    public string? PreviousTeacherFingerprint { get; set; }

    /// <summary>
    /// Vân tay khóa công khai của chứng chỉ ký mã được phép phát hành bản cập nhật QLPM, ngoài người ký của bản đang cài.
    /// </summary>
    public List<string>? UpdatePublishers { get; set; }

    public const int MaxUpdatePublishers = 8;

    /// <summary>Các khóa GV máy này đang tin: khóa hiện tại, và khóa mới nếu đang đổi khóa.</summary>
    public IReadOnlyList<string> TrustedTeacherFingerprints() =>
        !IsPaired ? []
        : Fingerprint.IsValid(NextTeacherFingerprint) && !Fingerprint.Matches(NextTeacherFingerprint, TeacherFingerprint)
            ? [TeacherFingerprint, NextTeacherFingerprint!]
            : [TeacherFingerprint];

    /// <summary>
    /// Đã có khóa GV. Cài máy HS chỉ với tên phòng (không có student.json, máy GV đang tắt) thì teacherFingerprint
    /// để trống: máy chưa tin GV nào, Helper từ chối mọi lệnh, Agent không kết nối, cho tới khi Helper ghép đôi
    /// (<see cref="Discovery.TeacherPairing"/>) với máy GV duy nhất của phòng.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsPaired => Fingerprint.IsValid(TeacherFingerprint);

    /// <summary>Ghi nhận khóa mới GV giới thiệu. Trả mã lỗi, null nếu nhận.</summary>
    public string? BeginTeacherRotation(string newFingerprint)
    {
        if (!Fingerprint.IsValid(newFingerprint)) return "bad-fingerprint";
        if (Fingerprint.Matches(newFingerprint, TeacherFingerprint)) return "same-key";
        NextTeacherFingerprint = Fingerprint.Normalize(newFingerprint);
        return null;
    }

    /// <summary>Lệnh hợp lệ ký bằng khóa mới: khóa mới thành khóa hiện tại, khóa cũ thôi được tin. true nếu đã đổi.</summary>
    public bool PromoteIfNext(string? signerFingerprint)
    {
        if (!Fingerprint.IsValid(NextTeacherFingerprint) || !Fingerprint.Matches(signerFingerprint, NextTeacherFingerprint)) return false;
        PreviousTeacherFingerprint = TeacherFingerprint;
        TeacherFingerprint = Fingerprint.Normalize(NextTeacherFingerprint);
        NextTeacherFingerprint = null;
        return true;
    }

    public static StudentConfig Load(string path)
    {
        using var stream = File.OpenRead(path);
        var config = JsonSerializer.Deserialize<StudentConfig>(stream, QlpmJson.Options)
                     ?? throw new InvalidDataException($"File cấu hình rỗng: {path}");
        config.MigrateLegacyPorts();
        return config;
    }

    /// <summary>
    /// student.json của bản 0.1.0 ghi 7443/7444, trùng cổng ứng dụng quản lý phòng máy khác. Đúng nguyên cặp cổng cũ thì
    /// dùng cổng mới (Console mới cũng tự chuyển teacher.json như vậy). true nếu đã đổi.
    /// </summary>
    public bool MigrateLegacyPorts()
    {
        if (TeacherPort != ProtocolConstants.LegacyTlsPort || DiscoveryPort != ProtocolConstants.LegacyDiscoveryPort) return false;
        TeacherPort = ProtocolConstants.DefaultTlsPort;
        DiscoveryPort = ProtocolConstants.DefaultDiscoveryPort;
        return true;
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, QlpmJson.Pretty));
    }

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (!RoomIdRegex().IsMatch(RoomId ?? ""))
            errors.Add("roomId phải gồm 1–32 ký tự chữ, số, '-' hoặc '_'.");
        if (!string.IsNullOrEmpty(TeacherFingerprint) && !Fingerprint.IsValid(TeacherFingerprint))
            errors.Add("teacherFingerprint phải là SHA-256 (64 ký tự hex), hoặc để trống để tự ghép với máy GV của phòng.");
        if (TeacherPort is < 1 or > 65535) errors.Add("teacherPort không hợp lệ.");
        if (DiscoveryPort is < 1 or > 65535) errors.Add("discoveryPort không hợp lệ.");
        foreach (var e in ValidateDiscovery(TeacherHints, DiscoveryNetworks)) errors.Add(e);
        if (!string.IsNullOrEmpty(NextTeacherFingerprint) && !Fingerprint.IsValid(NextTeacherFingerprint))
            errors.Add("nextTeacherFingerprint phải là SHA-256 (64 ký tự hex).");
        if (UpdatePublishers is { } publishers && (publishers.Count > MaxUpdatePublishers || !publishers.All(Fingerprint.IsValid)))
            errors.Add($"updatePublishers: tối đa {MaxUpdatePublishers} vân tay SHA-256.");
        return errors;
    }

    /// <summary>Kiểm tra teacherHints/discoveryNetworks (dùng chung cho teacher.json).</summary>
    public static IEnumerable<string> ValidateDiscovery(IReadOnlyCollection<string>? hints, IReadOnlyCollection<string>? networks)
    {
        if (hints is { } h)
        {
            if (h.Count > Discovery.DiscoveryPlan.MaxHints) yield return $"teacherHints: tối đa {Discovery.DiscoveryPlan.MaxHints} địa chỉ.";
            if (h.Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 253 || x.Any(char.IsWhiteSpace)))
                yield return "teacherHints: mỗi mục là một IP hoặc tên máy.";
        }
        if (networks is { } n)
        {
            if (n.Count > Discovery.DiscoveryPlan.MaxNetworks) yield return $"discoveryNetworks: tối đa {Discovery.DiscoveryPlan.MaxNetworks} dải.";
            long total = 0;
            foreach (var net in n)
            {
                if (!Discovery.DiscoveryPlan.TryParseCidr(net, out _, out var prefix))
                    yield return $"discoveryNetworks: '{net}' không phải dải IPv4 dạng 192.168.0.0/22 (tiền tố 16–32).";
                else total += Discovery.DiscoveryPlan.HostCount(prefix);
            }
            if (total > Discovery.DiscoveryPlan.MaxSweepAddresses)
                yield return $"discoveryNetworks: tổng {total} địa chỉ, vượt giới hạn {Discovery.DiscoveryPlan.MaxSweepAddresses} (≈ 4 dải /22).";
        }
    }

    public static bool IsValidRoomId(string? roomId) => RoomIdRegex().IsMatch(roomId ?? "");

    [GeneratedRegex("^[A-Za-z0-9_-]{1,32}$")]
    private static partial Regex RoomIdRegex();
}
