using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using QLPM.Core.Protocol;
using QLPM.Core.Teacher;

namespace QLPM.Console.Features.Classroom;

/// <summary>Một máy trong phòng: có thể đang kết nối (có StudentInfo) hoặc chỉ biết qua danh sách đã lưu (đang tắt).</summary>
public sealed class StudentRow : INotifyPropertyChanged
{
    private StudentInfo? _info;
    private RosterEntry? _roster;
    private ImageSource? _thumbnail;
    private string? _unavailable;
    private string _lastResult = "";
    private bool _blanked;

    public StudentRow(string machineName) => MachineName = machineName;

    public string MachineName { get; }
    public string UserName => _info is { Online: true } ? _info.UserName : "";
    public string RemoteAddress => _info?.RemoteAddress ?? _roster?.LastAddress ?? "";
    public string AgentVersion => _info?.AgentVersion ?? "";
    /// <summary>Đang có kết nối (kể cả máy chờ duyệt).</summary>
    public bool Connected => _info?.Online == true;
    /// <summary>GV đã duyệt máy vào phòng (máy lạ lần đầu kết nối thì chưa).</summary>
    public bool Approved => _roster?.Approved ?? true;
    /// <summary>Đang kết nối nhưng chưa được duyệt: không nhận lệnh, không hiện màn hình.</summary>
    public bool Pending => Connected && !Approved;
    /// <summary>Đang kết nối VÀ đã duyệt: chỉ những máy này nhận lệnh của GV.</summary>
    public bool Online => Connected && Approved;
    public string Status => Online ? "Trực tuyến" : Pending ? "Chờ duyệt" : "Tắt / mất kết nối";
    public long HeartbeatSeq => _info?.HeartbeatSeq ?? 0;
    public bool HandRaised => Online && _info!.HandRaised;
    public IReadOnlyList<string> MacAddresses => _info?.MacAddresses is { Count: > 0 } m ? m : _roster?.MacAddresses ?? [];
    public string MacText => string.Join(", ", MacAddresses);
    public bool CanWake => !Connected && MacAddresses.Count > 0;

    /// <summary>Máy đang bị GV khóa màn hình (theo kết quả lệnh gần nhất; Agent tự mở khi mất kết nối).</summary>
    public bool Blanked
    {
        get => Online && _blanked;
        set { _blanked = value; Raise(); }
    }

    public DateTimeOffset? LastSeen => _info?.LastSeen ?? _roster?.LastSeen;

    public string LastSeenText
    {
        get
        {
            var last = _info?.LastSeen ?? _roster?.LastSeen;
            if (last is null) return "";
            var ago = DateTimeOffset.UtcNow - last.Value;
            string agoText = ago.TotalSeconds < 120 ? $"{Math.Max(0, (int)ago.TotalSeconds)}s" :
                             ago.TotalHours < 2 ? $"{(int)ago.TotalMinutes} phút" : $"{(int)ago.TotalHours} giờ";
            return $"{last.Value.ToLocalTime():HH:mm:ss} ({agoText} trước)";
        }
    }

    public string HelperText => !Online ? "" : _info!.HelperStatus switch
    {
        HelperStatuses.Ok => "Đang chạy",
        HelperStatuses.Unreachable => "Không liên lạc được",
        null => "Chưa rõ",
        var s => s,
    };

    public ImageSource? Thumbnail => Online ? _thumbnail : null;

    /// <summary>Chữ hiện trên ô khi không có ảnh.</summary>
    public string? TileNote => Pending ? "Máy mới, chờ duyệt.\nChọn máy rồi bấm Duyệt máy."
        : !Online ? "Đang tắt / mất kết nối"
        : _unavailable == "locked" ? "Màn hình đang khóa"
        : _thumbnail is null ? "Chờ ảnh màn hình…"
        : null;

    public string LastResult
    {
        get => _lastResult;
        set { _lastResult = value; Raise(); }
    }

    public void Update(StudentInfo info)
    {
        bool wasOnline = Connected;
        _info = info;
        if (wasOnline != info.Online) { _thumbnail = null; _unavailable = null; _blanked = false; }
        Raise(string.Empty);
    }

    public void UpdateRoster(RosterEntry entry)
    {
        _roster = entry;
        Raise(string.Empty);
    }

    public void SetThumbnail(ImageSource? image, string? unavailable)
    {
        if (image is not null) _thumbnail = image;
        _unavailable = unavailable;
        Raise(nameof(Thumbnail));
        Raise(nameof(TileNote));
    }

    public void ClearThumbnail()
    {
        _thumbnail = null;
        _unavailable = null;
        Raise(nameof(Thumbnail));
        Raise(nameof(TileNote));
    }

    private string? _studentName;
    private string? _repairNote;

    /// <summary>Học sinh ngồi máy này theo danh sách lớp (lớp đang dạy).</summary>
    public string? StudentName
    {
        get => _studentName;
        set { if (_studentName == value) return; _studentName = value; Raise(); Raise(nameof(SubLine)); Raise(nameof(HasStudent)); }
    }

    public bool HasStudent => !string.IsNullOrWhiteSpace(_studentName);

    /// <summary>Dòng phụ trên ô: tên học sinh theo danh sách, không có thì tài khoản đang đăng nhập.</summary>
    public string SubLine => !string.IsNullOrWhiteSpace(_studentName) ? _studentName! : UserName;

    /// <summary>Lỗi chưa sửa xong trong sổ sửa chữa (null = không có).</summary>
    public string? RepairNote
    {
        get => _repairNote;
        set { if (_repairNote == value) return; _repairNote = value; Raise(); Raise(nameof(HasRepair)); }
    }

    public bool HasRepair => _repairNote is not null;

    public void Tick() => Raise(nameof(LastSeenText));

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
