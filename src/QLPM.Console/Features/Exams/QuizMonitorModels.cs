using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using QLPM.Console.Common;
using Wpf.Ui.Controls;
using QLPM.Console.Features.Classroom;

namespace QLPM.Console.Features.Exams;

/// <summary>Trạng thái làm bài của một máy trong cửa sổ theo dõi.</summary>
public enum MonitorState { Waiting, Working, Submitted, Offline, Missed }

/// <summary>Một máy trong lưới theo dõi. Giữ nguyên đối tượng giữa các lần cập nhật để ảnh màn hình không nháy.</summary>
public sealed class MonitorCard(string machine, StudentRow? row) : INotifyPropertyChanged
{
    private string _student = "", _scoreText = "", _answeredText = "", _statusText = "";
    private MonitorState _state;
    private double _progress;
    private bool _handRaised;
    private int _violations;
    private string _violationText = "";

    public string Machine { get; } = machine;
    /// <summary>Hàng máy trên Phòng máy: cho ảnh màn hình trực tiếp (null nếu máy không còn trong phòng).</summary>
    private StudentRow? _row = row;
    /// <summary>Đổi khi phòng được mở lại (mỗi lần mở phòng tạo dòng máy mới).</summary>
    public StudentRow? Row { get => _row; set => Set(ref _row, value); }

    public string Student { get => _student; set => Set(ref _student, value); }
    public string ScoreText { get => _scoreText; set => Set(ref _scoreText, value, nameof(HasScore)); }
    public bool HasScore => _scoreText.Length > 0;
    public string AnsweredText { get => _answeredText; set => Set(ref _answeredText, value); }
    public double Progress { get => _progress; set => Set(ref _progress, value); }
    public string StatusText { get => _statusText; set => Set(ref _statusText, value); }
    public bool HandRaised { get => _handRaised; set => Set(ref _handRaised, value); }
    /// <summary>Số lần vi phạm khi thi nghiêm ngặt (rời cửa sổ thi, ứng dụng cấm, mất kết nối…).</summary>
    public int Violations
    {
        get => _violations;
        set
        {
            if (_violations == value) return;
            _violations = value;
            Raise(); Raise(nameof(HasViolations)); Raise(nameof(ViolationBadge)); Raise(nameof(NeedsAttention));
        }
    }
    public bool HasViolations => _violations > 0;
    public string ViolationBadge => $"{_violations} vi phạm";
    /// <summary>Các vi phạm gần nhất (tooltip).</summary>
    public string ViolationText { get => _violationText; set => Set(ref _violationText, value); }

    public MonitorState State
    {
        get => _state;
        set
        {
            if (_state == value) return;
            _state = value;
            Raise(); Raise(nameof(Tone)); Raise(nameof(StatusIcon)); Raise(nameof(NeedsAttention));
        }
    }

    public StatusTone Tone => _state switch
    {
        MonitorState.Working => StatusTone.Busy,
        MonitorState.Submitted => StatusTone.Good,
        MonitorState.Offline or MonitorState.Missed => StatusTone.Error,
        _ => StatusTone.Neutral,
    };
    public SymbolRegular StatusIcon => _state switch
    {
        MonitorState.Working => SymbolRegular.Edit24,
        MonitorState.Submitted => SymbolRegular.CheckmarkCircle24,
        MonitorState.Offline => SymbolRegular.PlugDisconnected24,
        MonitorState.Missed => SymbolRegular.DismissCircle24,
        _ => SymbolRegular.Clock24,
    };

    public bool NeedsAttention => _state is MonitorState.Offline or MonitorState.Missed || _handRaised || _violations > 0;

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private void Set<T>(ref T field, T value, string? also = null, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Raise(name);
        if (also is not null) Raise(also);
        if (name == nameof(HandRaised)) Raise(nameof(NeedsAttention));
    }
}

/// <summary>Thống kê một câu: số HS chọn từng đáp án.</summary>
public sealed record QuestionStat(string Label, string Text, bool Scored, double CorrectRate, int Answered, IReadOnlyList<ChoiceStat> Choices)
{
    public string RateText => Scored ? (Answered == 0 ? "chưa có ai" : $"{CorrectRate:0%} đúng") : $"{Answered} lượt";
    /// <summary>Theo tỉ lệ đúng: tốt từ 70%, cần để ý từ 40%, kém dưới 40%.</summary>
    public StatusTone Tone => !Scored || Answered == 0 ? StatusTone.Neutral : CorrectRate >= 0.7 ? StatusTone.Good : CorrectRate >= 0.4 ? StatusTone.Warn : StatusTone.Error;
}

public sealed record ChoiceStat(string Letter, string Text, int Count, int Total, bool IsCorrect, bool Scored, bool Leading)
{
    public double Share => Total == 0 ? 0 : (double)Count / Total;
    public GridLength FillWidth => new(Math.Max(0, Count), GridUnitType.Star);
    public GridLength RestWidth => new(Math.Max(Total == 0 ? 1 : 0, Total - Count), GridUnitType.Star);
    public string CountText => Total == 0 ? "0" : $"{Count} · {Share:0%}";
    /// <summary>Bài thi: đáp án đúng xanh lá, đáp án sai vàng. Bình chọn: lựa chọn dẫn đầu xanh dương, còn lại xám.</summary>
    public StatusTone Tone => Scored ? (IsCorrect ? StatusTone.Good : StatusTone.Warn) : Leading ? StatusTone.Busy : StatusTone.Neutral;
}
