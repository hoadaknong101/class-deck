using System.Text.RegularExpressions;
using QLPM.Core.Protocol;

namespace QLPM.Core.Classroom;

/// <summary>
/// Chế độ thi nghiêm ngặt (gửi kèm <see cref="QuizStartArgs.Lockdown"/>, chỉ cho bài thi). Máy HS:
/// cửa sổ thi phủ toàn màn hình, luôn trên cùng, che các màn hình phụ; chặn phím Win/Alt+Tab/Alt+Esc/Ctrl+Esc/PrintScreen;
/// xóa clipboard; đóng các ứng dụng bị cấm (trình duyệt, chat, điều khiển từ xa, Task Manager, chụp màn hình…);
/// báo GV mỗi lần rời cửa sổ thi, đóng ứng dụng, phát hiện máy ảo / phiên Remote Desktop / thiếu Helper.
/// <see cref="BlockWeb"/> do Console thực hiện bằng helper.web.policy (chặn Internet trong giờ thi).
/// <para>Không chống được: điện thoại, máy thứ hai, nhìn bài bạn, HS có quyền admin tự tắt Agent (GV thấy máy mất kết nối).</para>
/// </summary>
public sealed record ExamLockdown(
    bool BlockKeys = true,
    bool CloseApps = true,
    bool BlockWeb = true,
    bool ClearClipboard = true,
    bool CoverOtherScreens = true,
    IReadOnlyList<string>? ExtraBlockedApps = null,
    IReadOnlyList<string>? AllowedApps = null,
    bool LockSecureOptions = true)
{
    public const int MaxApps = 50;
    private static readonly Regex AppName = new("^[A-Za-z0-9][A-Za-z0-9._ -]{0,63}$", RegexOptions.CultureInvariant);

    /// <summary>
    /// Ứng dụng đóng khi thi (tên tiến trình, không có .exe). "browser" là Cốc Cốc / Yandex.
    /// msedgewebview2 KHÔNG có ở đây: Windows và chính Agent (bài giảng) dùng nó.
    /// </summary>
    public static readonly IReadOnlyList<string> DefaultBlockedApps =
    [
        // Trình duyệt
        "chrome", "msedge", "firefox", "opera", "brave", "vivaldi", "browser", "iexplore", "chromium", "arc",
        // Chat / gọi
        "zalo", "telegram", "discord", "skype", "teams", "ms-teams", "messenger", "whatsapp", "slack", "viber", "zoom",
        // Điều khiển từ xa
        "teamviewer", "anydesk", "ultraviewer", "rustdesk", "vncviewer", "mstsc",
        // AI trên máy
        "chatgpt", "claude", "copilot",
        // Công cụ hệ thống dễ dùng để thoát / chụp đề
        "taskmgr", "snippingtool", "screenclippinghost", "sharex", "obs64", "obs32",
    ];

    /// <summary>Không bao giờ đóng (kể cả GV thêm nhầm): Windows và QLPM.</summary>
    public static readonly IReadOnlySet<string> NeverClose = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "dwm", "csrss", "winlogon", "svchost", "lsass", "services", "smss", "wininit", "fontdrvhost", "sihost",
        "ctfmon", "conhost", "runtimebroker", "textinputhost", "searchhost", "startmenuexperiencehost", "shellexperiencehost",
        "logonui", "consent", "audiodg", "msedgewebview2", "system", "idle", "registry", "memory compression",
        "qlpm.agent", "qlpm.helper", "qlpm.console",
    };

    public string? Validate()
    {
        foreach (var list in new[] { ExtraBlockedApps, AllowedApps })
        {
            if (list is null) continue;
            if (list.Count > MaxApps) return "too-many-apps";
            foreach (var app in list)
            {
                string name = Normalize(app);
                if (!AppName.IsMatch(name)) return "bad-app:" + app;
                if (list == ExtraBlockedApps && NeverClose.Contains(name)) return "protected-app:" + app;
            }
        }
        return null;
    }

    /// <summary>"Chrome.EXE " → "chrome".</summary>
    public static string Normalize(string? app)
    {
        string s = (app ?? "").Trim();
        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        return s.ToLowerInvariant();
    }

    /// <summary>Danh sách sẽ đóng: mặc định + GV thêm − GV cho phép − không bao giờ đóng.</summary>
    public IReadOnlySet<string> BlockedApps()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!CloseApps) return set;
        foreach (var a in DefaultBlockedApps) set.Add(a);
        foreach (var a in ExtraBlockedApps ?? []) set.Add(Normalize(a));
        foreach (var a in AllowedApps ?? []) set.Remove(Normalize(a));
        set.ExceptWith(NeverClose);
        return set;
    }
}

/// <summary>Loại sự kiện thi máy HS báo lên (<see cref="ExamEventMessage.Kind"/>).</summary>
public static class ExamEventKinds
{
    /// <summary>Đã bật chế độ thi nghiêm ngặt (Detail: phím/ứng dụng/màn hình nào được khóa).</summary>
    public const string LockdownOn = "lockdown-on";
    /// <summary>Không bật được một phần (vd. hook bàn phím lỗi).</summary>
    public const string LockdownFailed = "lockdown-failed";
    public const string LockdownOff = "lockdown-off";
    /// <summary>HS rời cửa sổ thi (Detail: tiến trình đang ở trên cùng). Đã kéo lại.</summary>
    public const string FocusLost = "focus-lost";
    public const string AppClosed = "app-closed";
    /// <summary>Không đóng được (thường vì ứng dụng chạy quyền admin).</summary>
    public const string AppNotClosed = "app-not-closed";
    /// <summary>Phím bị chặn (Detail: tổ hợp). Gộp theo đợt.</summary>
    public const string KeyBlocked = "key-blocked";
    public const string VirtualMachine = "virtual-machine";
    public const string RemoteSession = "remote-session";
    public const string HelperMissing = "helper-missing";
    /// <summary>Máy chuyển sang màn hình bảo mật của Windows (Ctrl+Alt+Del, khóa máy, UAC): cửa sổ thi bị che.</summary>
    public const string SecureDesktop = "secure-desktop";
    /// <summary>Console ghi: máy mất kết nối giữa giờ thi.</summary>
    public const string Disconnected = "disconnected";

    /// <summary>Có tính là vi phạm (đếm, tô đỏ) hay chỉ là thông tin.</summary>
    public static bool IsViolation(string kind) => kind is FocusLost or AppClosed or AppNotClosed or VirtualMachine or RemoteSession
        or HelperMissing or Disconnected or LockdownFailed or SecureDesktop;

    public static string Describe(string kind, string? detail)
    {
        string d = string.IsNullOrEmpty(detail) ? "" : ": " + detail;
        return kind switch
        {
            LockdownOn => "Bật chế độ thi nghiêm ngặt" + d,
            LockdownFailed => "Không khóa đủ" + d,
            LockdownOff => "Tắt chế độ thi nghiêm ngặt",
            FocusLost => "Rời cửa sổ thi" + d,
            AppClosed => "Đã đóng ứng dụng cấm" + d,
            AppNotClosed => "Không đóng được ứng dụng cấm" + d,
            KeyBlocked => "Bấm phím bị chặn" + d,
            VirtualMachine => "Chạy trong máy ảo" + d,
            RemoteSession => "Đang dùng qua Remote Desktop",
            HelperMissing => "Helper không chạy (không kiểm soát đủ)",
            SecureDesktop => "Mở màn hình bảo mật của Windows (Ctrl+Alt+Del, khóa máy hoặc UAC)",
            Disconnected => "Mất kết nối giữa giờ thi",
            _ => kind + d,
        };
    }
}

/// <summary>Agent → Console: sự kiện trong giờ thi nghiêm ngặt. <see cref="Count"/> &gt; 1 khi đã gộp các lần lặp.</summary>
public sealed record ExamEventMessage(string QuizId, string Kind, string? Detail, int Count, DateTimeOffset At) : Message
{
    public string? Validate()
    {
        if (!StreamIds.IsValid(QuizId)) return "bad-id";
        if (string.IsNullOrWhiteSpace(Kind) || Kind.Length > 32) return "bad-kind";
        if (Detail is { Length: > 200 }) return "bad-detail";
        if (Count is < 1 or > 100_000) return "bad-count";
        return null;
    }
}
