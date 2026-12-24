using System.Net;
using QLPM.Core.Config;

namespace QLPM.Core.Agent;

public sealed class AgentOptions
{
    public required StudentConfig Config { get; init; }
    /// <summary>
    /// Đọc lại student.json từ đĩa. Dùng khi máy chưa ghép đôi với GV (cài chỉ với tên phòng): Helper ghép xong ghi
    /// vân tay vào file, Agent đọc lại rồi mới kết nối. Null = không đọc lại.
    /// </summary>
    public Func<StudentConfig?>? ReloadConfig { get; init; }
    public string MachineName { get; init; } = Environment.MachineName;
    public string UserName { get; init; } = Environment.UserDomainName + "\\" + Environment.UserName;
    public string AgentVersion { get; init; } = QlpmPaths.ProductVersion;
    public string OsVersion { get; init; } = Environment.OSVersion.VersionString;
    public string HelperPipeName { get; init; } = QlpmPaths.HelperPipeName;
    public TimeSpan DiscoveryTimeout { get; init; } = TimeSpan.FromSeconds(3);
    public TimeSpan MaxBackoff { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>Chờ máy GV trả lời bài thi đã nộp bao lâu thì coi là thất lạc và gửi lại.</summary>
    public TimeSpan QuizAckTimeout { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>Chỉ dùng cho test: đích gửi gói dò thay cho broadcast.</summary>
    public IEnumerable<IPEndPoint>? DiscoveryTargets { get; init; }
    public IPAddress? DiscoveryBindAddress { get; init; }
    /// <summary>Null = GdiScreenCapturer. Test truyền bộ chụp giả.</summary>
    public IScreenCapturer? ScreenCapturer { get; init; }
    /// <summary>Null = Win32InputInjector (SendInput). Test truyền bộ giả.</summary>
    public IInputInjector? InputInjector { get; init; }
    /// <summary>Null = màn hình thật (Win32). Test truyền danh sách giả để thử máy nhiều màn hình.</summary>
    public Func<IReadOnlyList<DisplayInfo>>? Displays { get; init; }
    public IReadOnlyList<string>? MacAddresses { get; init; }
    /// <summary>Ghi đè khả năng báo trong hello (test). Null = tự dò (có bộ giải nén H.264 thì báo h264 + mcast).</summary>
    public IReadOnlyList<string>? Caps { get; init; }
    /// <summary>Chỗ tạm của file GV đã chữa, xóa khi HS đóng cửa sổ (null: thư mục tạm của Windows).</summary>
    public string? ResultRoot { get; init; }
    public Func<Media.H264Decoder?>? DecoderFactory { get; init; }
    public TimeSpan MulticastTimeout { get; init; } = TimeSpan.FromSeconds(3);
    /// <summary>File lịch sử GV xem/điều khiển. Null = chỉ giữ trong bộ nhớ.</summary>
    public string? JournalPath { get; init; }
    /// <summary>Ký thách thức xác thực máy. Null = nhờ Helper qua pipe (khóa máy chỉ Helper đọc được). Test truyền bộ giả.</summary>
    public Func<Security.MachineAuthRequest, CancellationToken, Task<(Security.MachineAuthProof? Proof, string? Error)>>? MachineSigner { get; init; }
    /// <summary>Thư mục chứa bài được giao. Null = <see cref="QlpmPaths.AssignmentsDir"/> (C:\QLPM\Bài tập).</summary>
    public string? AssignmentRoot { get; init; }
    /// <summary>Thư mục giải nén bài giảng. Null = %LOCALAPPDATA%\QLPM\lessons.</summary>
    public string? LessonRoot { get; init; }
    /// <summary>Nơi lưu tệp GV gửi. Null = <see cref="QlpmPaths.TeacherFilesDir"/> (C:\QLPM\Tệp từ giáo viên).</summary>
    public string? TeacherFilesRoot { get; init; }
}
