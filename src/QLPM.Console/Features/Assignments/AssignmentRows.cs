using System.ComponentModel;
using QLPM.Core.Classroom;

namespace QLPM.Console.Features.Assignments;

/// <summary>Màu của nhãn trạng thái. XAML đổi thành bút theo giao diện sáng, tối.</summary>
public enum StatusTone { Neutral, Good, Busy, Warn, Error }

/// <summary>Đối tượng hiển thị đổi tại chỗ, để danh sách giữ dòng đang chọn và vị trí cuộn khi có bài nộp mới.</summary>
public abstract class LiveItem : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Báo mọi thuộc tính đổi, chỉ khi nội dung thật sự khác.</summary>
    protected void Set<T>(ref T field, T value)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
}

/// <summary>Một bài trong danh sách bên trái.</summary>
public sealed class AssignmentItem(string id) : LiveItem
{
    private sealed record Data(string Title, string Info, string Progress, string State, StatusTone Tone);
    private Data _data = new("", "", "", "", StatusTone.Neutral);

    public string Id { get; } = id;
    public string Title => _data.Title;
    public string Info => _data.Info;
    public string Progress => _data.Progress;
    public string State => _data.State;
    public StatusTone Tone => _data.Tone;
    public string AccessibleName => $"{Title}, {Info}, {Progress}, {State}";

    public void Update(AssignmentRecord record, DateTimeOffset now, bool giving, bool showRoom)
    {
        string info = string.Join(" · ", new[] { record.ClassName, record.GivenAt.ToLocalTime().ToString("HH:mm dd/MM"), showRoom ? record.RoomId : null }.Where(t => !string.IsNullOrEmpty(t)));
        int total = record.Machines.Union(record.Recipients.Select(r => r.Machine), StringComparer.OrdinalIgnoreCase)
            .Union(record.Submissions.Select(s => s.Machine), StringComparer.OrdinalIgnoreCase).Count();
        string progress = $"{AssignmentStatus.SubmittedCount(record)}/{total} đã nộp" + (record.Args.Due is { } due ? $" · hạn {When(due, now)}" : "");
        string state = AssignmentStatus.StateText(record, now, giving);
        var tone = giving ? StatusTone.Busy : record.IsClosed(now) ? StatusTone.Neutral : record.Args.Due is { } d && now > d ? StatusTone.Warn : StatusTone.Good;
        Set(ref _data, new Data(record.Args.Title, info, progress, state, tone));
    }

    /// <summary>"08:45", khác ngày thì "08:45 23/12".</summary>
    public static string When(DateTimeOffset time, DateTimeOffset now)
    {
        var local = time.ToLocalTime();
        return local.ToString(local.Date == now.ToLocalTime().Date ? "HH:mm" : "HH:mm dd/MM");
    }
}

/// <summary>Một máy trong bảng chi tiết bài.</summary>
public sealed class MachineItem(string machine) : LiveItem
{
    private sealed record Data(AssignmentRow Row, bool Off, string Time);
    private Data _data = new(new AssignmentRow(machine, "", "", AssignmentGroups.None, null, 0), false, "");

    public string Machine { get; } = machine;
    public string MachineText => _data.Off ? Machine + " (tắt)" : Machine;
    public string Student => _data.Row.Last?.StudentName ?? "";
    public string Status => _data.Row.Text;
    public string Time => _data.Time;
    public DateTimeOffset? ReceivedAt => _data.Row.Last?.ReceivedAt;
    public string Files => _data.Row.Last is { } s ? string.Join(", ", s.Files) : "";
    public string Receipt => _data.Row.Last?.Receipt ?? "";
    public AssignmentGroups Groups => _data.Row.Groups;
    public SubmissionRecord? Last => _data.Row.Last;

    public StatusTone Tone => _data.Row.Code switch
    {
        AssignmentStatus.Submitted or AssignmentStatus.Collected => StatusTone.Good,
        AssignmentStatus.Late => StatusTone.Warn,
        AssignmentStatus.Collecting or AssignmentStatus.Sending => StatusTone.Busy,
        AssignmentStatus.CollectFailed or AssignmentStatus.Failed or AssignmentStatus.Overdue => StatusTone.Error,
        _ => StatusTone.Neutral,
    };

    public void Update(AssignmentRow row, bool off, DateTimeOffset now)
    {
        string time = row.Last is not { } s ? "" : s.ReceivedAt.ToLocalTime() is var t && t.Date == now.ToLocalTime().Date ? t.ToString("HH:mm") : t.ToString("dd/MM");
        // Bản sao của sổ tạo SubmissionRecord cũ nguyên đối tượng, nên so sánh record là đủ để biết dòng có đổi
        Set(ref _data, new Data(row, off, time));
    }
}
