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
    /// Dải IP để dò GV khi broadcast không tới được (máy HS và máy GV ở hai Wi-Fi/mạng con khác nhau trong cùng mạng
    /// trường), vd. "192.168.1.0/24, 192.168.2.0/24". Rỗng = chỉ broadcast. Console tự điền mạng của máy GV khi xuất.
    /// Xem <see cref="Net.IpRanges"/>.
    /// </summary>
    public string? DiscoveryRanges { get; set; }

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
        Fingerprint.IsValid(NextTeacherFingerprint) && !Fingerprint.Matches(NextTeacherFingerprint, TeacherFingerprint)
            ? [TeacherFingerprint, NextTeacherFingerprint!]
            : [TeacherFingerprint];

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
        if (!Fingerprint.IsValid(TeacherFingerprint))
            errors.Add("teacherFingerprint phải là SHA-256 (64 ký tự hex).");
        if (TeacherPort is < 1 or > 65535) errors.Add("teacherPort không hợp lệ.");
        if (DiscoveryPort is < 1 or > 65535) errors.Add("discoveryPort không hợp lệ.");
        if (Net.IpRanges.TryParse(DiscoveryRanges, out var rangeError) is null)
            errors.Add("discoveryRanges: " + rangeError);
        if (!string.IsNullOrEmpty(NextTeacherFingerprint) && !Fingerprint.IsValid(NextTeacherFingerprint))
            errors.Add("nextTeacherFingerprint phải là SHA-256 (64 ký tự hex).");
        if (UpdatePublishers is { } publishers && (publishers.Count > MaxUpdatePublishers || !publishers.All(Fingerprint.IsValid)))
            errors.Add($"updatePublishers: tối đa {MaxUpdatePublishers} vân tay SHA-256.");
        return errors;
    }

    public static bool IsValidRoomId(string? roomId) => RoomIdRegex().IsMatch(roomId ?? "");

    [GeneratedRegex("^[A-Za-z0-9_-]{1,32}$")]
    private static partial Regex RoomIdRegex();
}
