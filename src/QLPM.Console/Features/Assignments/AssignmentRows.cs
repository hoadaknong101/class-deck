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
        var (done, total) = AssignmentStatus.Progress(record);
        string progress = $"{done}/{total}{(record.Roster.Count > 0 ? " em" : "")} đã nộp" + (record.Args.Due is { } due ? $" · hạn {When(due, now)}" : "");
        string state = AssignmentStatus.StateText(record, now, giving);
        var tone = giving ? StatusTone.Busy : record.IsClosed(now) ? StatusTone.Neutral : record.Args.Due is { } d && now > d ? StatusTone.Warn : StatusTone.Good;
        Set(ref _data, new Data(record.Args.Title, info, progress, state, tone));
    }

    public const string NoTitle = "(chưa đặt tên)";

    /// <summary>Bản nháp đứng chung danh sách với bài đã giao khi lọc "Bản nháp".</summary>
    public bool IsDraft { get; init; }

    public void Update(AssignmentDraft draft) => Set(ref _data, new Data(draft.Title.Length > 0 ? draft.Title : NoTitle,
        string.Join(" · ", new[] { draft.ClassName, $"Lưu lúc {draft.SavedAt.ToLocalTime():HH:mm dd/MM}" }.Where(t => !string.IsNullOrEmpty(t))),
        draft.Files.Count == 0 ? "không có file kèm" : $"{draft.Files.Count} file kèm", "Bản nháp", StatusTone.Neutral));

    /// <summary>"08:45", khác ngày thì "08:45 23/12".</summary>
    public static string When(DateTimeOffset time, DateTimeOffset now)
    {
        var local = time.ToLocalTime();
        return local.ToString(local.Date == now.ToLocalTime().Date ? "HH:mm" : "HH:mm dd/MM");
    }
}

/// <summary>Một dòng của bảng chi tiết: một máy, hoặc một em khi xem theo học sinh.</summary>
public sealed class DetailItem(string key) : LiveItem
{
    private sealed record Data(int Order, string Machine, bool Off, string Number, string Student, string With, string Code, string Status, AssignmentGroups Groups,
        SubmissionRecord? Last, string Time);
    private sealed record GradeData(string Key, decimal? Score, string State, string Text);
    private Data _data = new(0, "", false, "", "", "", "", "", AssignmentGroups.None, null, "");
    private GradeData _grade = new("", null, AssignmentGrading.Ungraded, "");

    /// <summary>Tên máy, hoặc khóa của em. Dòng giữ nguyên đối tượng khi bảng làm mới.</summary>
    public string Key { get; } = key;
    public int Order => _data.Order;
    /// <summary>Trống khi em chưa chọn tên và chưa nộp ở máy nào.</summary>
    public string Machine => _data.Machine;
    public string MachineText => (_data.Off ? Machine + " (tắt)" : Machine) + (_data.With.Length > 0 ? " · chung với " + _data.With : "");
    public string Number => _data.Number;
    public string Student => _data.Student;
    public string Status => _data.Status;
    public string Time => _data.Time;
    public DateTimeOffset? ReceivedAt => _data.Last?.ReceivedAt;
    public string Files => _data.Last is { } s ? string.Join(", ", s.Files) : "";
    public string Receipt => _data.Last?.Receipt ?? "";
    public AssignmentGroups Groups => _data.Groups;
    public SubmissionRecord? Last => _data.Last;

    /// <summary>Khóa chấm, trống khi dòng này không chấm được (đang xem theo máy).</summary>
    public string GradeKey => _grade.Key;
    public decimal? Score => _grade.Score;
    public string ScoreText => AssignmentGrading.ScoreText(_grade.Score);
    public string GradeText => _grade.Text;
    public string GradeState => _grade.State;
    public bool HasNewerWork { get; private set; }

    /// <param name="holder">Máy đang giữ tên em này khi nhận theo tên.</param>
    public void UpdateGrade(GradeTarget? target, string? holder, int maxSubmitMB)
    {
        HasNewerWork = target?.HasNewerWork == true;
        Set(ref _grade, target is null ? new GradeData("", null, AssignmentGrading.Ungraded, "") : new GradeData(target.Key, target.Grade?.Score, AssignmentGrading.StateOf(target),
            AssignmentGrading.StateText(target, maxSubmitMB) + (HasNewerWork ? " · có bài mới" : "") + (holder is null ? "" : $" · đang xem ở {holder}")));
    }

    public StatusTone Tone => _data.Code switch
    {
        AssignmentStatus.Submitted or AssignmentStatus.Collected => StatusTone.Good,
        AssignmentStatus.Late => StatusTone.Warn,
        AssignmentStatus.Collecting or AssignmentStatus.Sending => StatusTone.Busy,
        AssignmentStatus.CollectFailed or AssignmentStatus.Failed or AssignmentStatus.Overdue => StatusTone.Error,
        _ => StatusTone.Neutral,
    };

    public void Update(int order, AssignmentRow row, bool off, DateTimeOffset now) =>
        Set(ref _data, new Data(order, row.Machine, off, "", row.Students, "", row.Code, row.Text, row.Groups, row.Last, TimeText(row.Last, now)));

    public void Update(int order, AssignmentStudentRow row, bool off, DateTimeOffset now) =>
        Set(ref _data, new Data(order, row.Machine, off && row.Machine.Length > 0, row.No?.ToString() ?? "", row.Kind switch
        {
            StudentRowKind.Outside => row.Name + " (ngoài danh sách)",
            StudentRowKind.Unknown => "Chưa rõ học sinh",
            _ => row.Name,
        }, row.With ?? "", row.Code, row.Text, row.Groups, row.Last, TimeText(row.Last, now)));

    // Bản sao của sổ giữ nguyên đối tượng SubmissionRecord không đổi, nên so sánh record là đủ để biết dòng có đổi
    private static string TimeText(SubmissionRecord? last, DateTimeOffset now) =>
        last is null ? "" : last.ReceivedAt.ToLocalTime() is var t && t.Date == now.ToLocalTime().Date ? t.ToString("HH:mm") : last.ReceivedAt.ToLocalTime().ToString("dd/MM");
}
