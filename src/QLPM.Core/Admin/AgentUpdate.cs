using QLPM.Core.Security;

namespace QLPM.Core.Admin;

/// <summary>Đổi khóa GV, bước 1: khóa mới mà máy HS sẽ tin thêm. Lệnh này ký bằng khóa hiện tại.</summary>
public sealed record TrustRotateArgs(string NewFingerprint)
{
    public string? Validate() => Fingerprint.IsValid(NewFingerprint) ? null : "bad-fingerprint";
}

/// <summary>Đọc từ file cài: kết quả kiểm chữ ký (null = hợp lệ và tin được), người ký, tên sản phẩm, phiên bản.</summary>
public sealed record PackageInfo(string? Trust, string? SignerName, string? SignerFingerprint, string? ProductName, Version? Version);

/// <summary>Điều kiện cập nhật trên máy này: người ký được phép và phiên bản đang cài.</summary>
public sealed record AgentUpdateContext(IReadOnlyList<string> Publishers, Version CurrentVersion);

/// <summary>
/// Luật nhận bản cập nhật QLPM Học sinh. Khác cài phần mềm thường: không có "cho phép gói chưa ký", và chữ ký phải
/// đến từ người ký đã pin (vân tay khóa công khai), không chỉ "một CA nào đó tin được".
/// </summary>
public static class AgentUpdatePolicy
{
    /// <summary>Tham số cố định cho bộ cài Inno Setup: GV không truyền thêm được gì.</summary>
    public const string Arguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-";

    /// <summary>VersionInfoProductName của bộ cài QLPM Học sinh (installer\QLPM-HocSinh.iss).</summary>
    public const string ProductName = "QLPM Học sinh";

    /// <returns>Mã lỗi, null nếu được cài.</returns>
    public static string? Check(PackageInfo info, AgentUpdateContext context, bool allowDowngrade)
    {
        // Tự ký (gốc chưa được Windows tin) vẫn nhận: điều kiện thật là khóa người ký nằm trong danh sách đã pin.
        // Chữ ký hỏng, hết hạn, bị thu hồi hay không có chữ ký thì không.
        if (info.Trust is not (null or "untrusted-root")) return "untrusted-" + info.Trust;
        if (!Fingerprint.IsValid(info.SignerFingerprint)) return "untrusted-no-signature";
        var publishers = context.Publishers.Where(Fingerprint.IsValid).ToList();
        if (publishers.Count == 0) return "no-publisher";
        if (!publishers.Any(p => Fingerprint.Matches(p, info.SignerFingerprint))) return "untrusted-publisher";
        if (!string.Equals(info.ProductName?.Trim(), ProductName, StringComparison.OrdinalIgnoreCase)) return "not-qlpm-student";
        if (info.Version is null) return "no-version";
        int cmp = Normalize(info.Version).CompareTo(Normalize(context.CurrentVersion));
        if (cmp == 0 && !allowDowngrade) return "same-version";
        if (cmp < 0 && !allowDowngrade) return "downgrade";
        return null;
    }

    public static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));

    /// <summary>Lời giải thích cho GV.</summary>
    public static string Describe(string? error) => error switch
    {
        "untrusted-publisher" => "người ký bộ cài không phải người ký QLPM đã pin trên máy",
        "no-publisher" => "máy chưa có người ký nào được pin (bản đang cài chưa ký, student.json không có updatePublishers)",
        "not-qlpm-student" => "file không phải bộ cài QLPM Học sinh",
        "same-version" => "máy đã ở đúng phiên bản này",
        "downgrade" => "bộ cài cũ hơn bản đang cài",
        "no-version" => "bộ cài không có số phiên bản",
        "untrusted-no-signature" => "bộ cài chưa ký",
        "untrusted-bad-digest" => "bộ cài đã bị sửa sau khi ký",
        "unsigned-update" => "cập nhật QLPM không được bỏ qua chữ ký",
        _ => error ?? "",
    };
}
