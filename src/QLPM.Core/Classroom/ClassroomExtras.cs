namespace QLPM.Core.Classroom;

/// <summary>
/// files.push: GV gửi tệp tới máy học sinh (file đã gửi trước qua blob), lưu vào C:\QLPM\Tệp từ giáo viên.
/// <see cref="Folder"/>: tên thư mục con trong đó (null = để thẳng vào thư mục đó).
/// </summary>
public sealed record FilePushArgs(List<AssignmentFile> Files, string? Folder = null, string? Note = null)
{
    public const long MaxBytes = 1L << 30; // 1 GB mỗi lần gửi

    public string? Validate()
    {
        if (Folder is not null && !AssignmentLimits.IsSafeName(Folder)) return "bad-folder";
        if ((Note?.Length ?? 0) > 300) return "bad-note";
        return AssignmentLimits.ValidateFiles(Files, MaxBytes, allowEmpty: false);
    }
}

/// <summary>app.browser.close: đóng trình duyệt trong phiên của HS. Force = không chờ trình duyệt tự đóng.</summary>
public sealed record BrowserCloseArgs(bool Force = false);

/// <summary>Các tiến trình trình duyệt được đóng (tên exe, không có .exe). browser = Cốc Cốc.</summary>
public static class BrowserProcesses
{
    public static readonly IReadOnlyList<string> Names =
    [
        "chrome", "msedge", "firefox", "opera", "opera_gx", "brave", "vivaldi", "browser", "iexplore", "yandex", "chromium", "waterfox", "tor",
    ];

    public static bool IsBrowser(string processName) => Names.Contains(processName, StringComparer.OrdinalIgnoreCase);
}

/// <summary>spotlight.show: máy HS hiện thông báo được giáo viên gọi. Text: câu GV muốn nói thêm (tùy chọn).</summary>
public sealed record SpotlightArgs(string? Text = null)
{
    public const int MaxText = 200;
    public string? Validate() => (Text?.Length ?? 0) > MaxText ? "text-too-long" : null;
}

/// <summary>Chọn máy ngẫu nhiên để gọi, ưu tiên máy chưa được gọi gần đây (vòng gọi lần lượt hết lớp mới lặp lại).</summary>
public sealed class SpotlightPicker
{
    private readonly HashSet<string> _called = new(StringComparer.OrdinalIgnoreCase);
    private readonly Random _random;

    public SpotlightPicker(Random? random = null) => _random = random ?? Random.Shared;

    public IReadOnlyCollection<string> Called => _called;

    /// <summary>Máy được gọi tiếp theo trong số <paramref name="candidates"/>; null nếu danh sách trống.</summary>
    public string? Next(IReadOnlyList<string> candidates)
    {
        if (candidates.Count == 0) return null;
        var fresh = candidates.Where(c => !_called.Contains(c)).ToList();
        if (fresh.Count == 0)
        {
            // cả lớp đã được gọi: bắt đầu vòng mới
            _called.Clear();
            fresh = candidates.ToList();
        }
        string pick = fresh[_random.Next(fresh.Count)];
        _called.Add(pick);
        return pick;
    }

    public void Reset() => _called.Clear();
}
