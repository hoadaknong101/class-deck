using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using Wpf.Ui.Controls;
using QLPM.Console.Features.Classroom;

namespace QLPM.Console.Features.Exams;

/// <summary>Trạng thái làm bài của một máy trong cửa sổ theo dõi.</summary>
public enum MonitorState { Waiting, Working, Submitted, Offline, Missed }

/// <summary>Màu và icon dùng chung cho cửa sổ theo dõi bài thi (đọc rõ cả giao diện sáng lẫn tối).</summary>
public static class MonitorPalette
{
    public static readonly Brush Green = Frozen(0x16, 0xA3, 0x4A);
    public static readonly Brush Blue = Frozen(0x25, 0x63, 0xEB);
    public static readonly Brush Gray = Frozen(0x94, 0xA3, 0xB8);
    public static readonly Brush Red = Frozen(0xDC, 0x26, 0x26);
    public static readonly Brush Amber = Frozen(0xD9, 0x77, 0x06);
    public static readonly Brush Purple = Frozen(0x7C, 0x3A, 0xED);

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public static Brush For(MonitorState s) => s switch
    {
        MonitorState.Working => Blue,
        MonitorState.Submitted => Green,
        MonitorState.Offline or MonitorState.Missed => Red,
        _ => Gray,
    };

    // Nền nhãn có chữ trắng: đậm hơn màu thanh tiến độ để chữ đạt tương phản 4,5:1
    private static readonly Brush PillGreen = Frozen(0x15, 0x80, 0x3D), PillGray = Frozen(0x64, 0x74, 0x8B);

    public static Brush Pill(MonitorState s) => s switch
    {
        MonitorState.Submitted => PillGreen,
        MonitorState.Waiting => PillGray,
        _ => For(s),
    };

    /// <summary>Màu theo tỉ lệ đúng: xanh từ 70%, cam từ 40%, đỏ dưới 40%.</summary>
    public static Brush ForRate(double rate) => rate >= 0.7 ? Green : rate >= 0.4 ? Amber : Red;
}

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
            Raise(); Raise(nameof(StatusBrush)); Raise(nameof(PillBrush)); Raise(nameof(StatusIcon)); Raise(nameof(NeedsAttention));
        }
    }

    public Brush StatusBrush => MonitorPalette.For(_state);
    public Brush PillBrush => MonitorPalette.Pill(_state);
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
    public Brush RateBrush => !Scored || Answered == 0 ? MonitorPalette.Gray : MonitorPalette.ForRate(CorrectRate);
}

public sealed record ChoiceStat(string Letter, string Text, int Count, int Total, bool IsCorrect, bool Scored, bool Leading)
{
    public double Share => Total == 0 ? 0 : (double)Count / Total;
    public GridLength FillWidth => new(Math.Max(0, Count), GridUnitType.Star);
    public GridLength RestWidth => new(Math.Max(Total == 0 ? 1 : 0, Total - Count), GridUnitType.Star);
    public string CountText => Total == 0 ? "0" : $"{Count} · {Share:0%}";
    /// <summary>Bài thi: đáp án đúng xanh lá, sai được chọn nhiều thì cam. Bình chọn: lựa chọn dẫn đầu màu tím, còn lại xanh dương.</summary>
    public Brush BarBrush => Scored ? (IsCorrect ? MonitorPalette.Green : MonitorPalette.Amber) : (Leading ? MonitorPalette.Purple : MonitorPalette.Blue);
    public Brush LetterBrush => Scored ? (IsCorrect ? MonitorPalette.Green : MonitorPalette.Gray) : (Leading ? MonitorPalette.Purple : MonitorPalette.Gray);
}
