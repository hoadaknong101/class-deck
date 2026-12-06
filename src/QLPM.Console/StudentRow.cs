using System.ComponentModel;
using System.Runtime.CompilerServices;
using QLPM.Core.Protocol;
using QLPM.Core.Teacher;

namespace QLPM.Console;

/// <summary>Một dòng trong lưới máy HS.</summary>
public sealed class StudentRow : INotifyPropertyChanged
{
    private StudentInfo _info;
    private string _lastResult = "";

    public StudentRow(StudentInfo info) => _info = info;

    public string MachineName => _info.MachineName;
    public string UserName => _info.UserName;
    public string RemoteAddress => _info.RemoteAddress;
    public string AgentVersion => _info.AgentVersion;
    public bool Online => _info.Online;
    public string Status => _info.Online ? "Trực tuyến" : "Mất kết nối";
    public long HeartbeatSeq => _info.HeartbeatSeq;

    public string LastSeenText
    {
        get
        {
            var ago = DateTimeOffset.UtcNow - _info.LastSeen;
            return $"{_info.LastSeen.ToLocalTime():HH:mm:ss} ({Math.Max(0, (int)ago.TotalSeconds)}s trước)";
        }
    }

    public string HelperText => _info.HelperStatus switch
    {
        HelperStatuses.Ok => "Đang chạy",
        HelperStatuses.Unreachable => "Không liên lạc được",
        null => "Chưa rõ",
        var s => s,
    };

    public string LastResult
    {
        get => _lastResult;
        set { _lastResult = value; Raise(); }
    }

    public void Update(StudentInfo info)
    {
        _info = info;
        Raise(string.Empty); // làm mới mọi cột
    }

    public void Tick() => Raise(nameof(LastSeenText));

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
