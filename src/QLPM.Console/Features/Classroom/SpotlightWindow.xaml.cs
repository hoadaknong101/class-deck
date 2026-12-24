using System.Windows;
using System.Windows.Threading;
using QLPM.Console.Common;
using QLPM.Core.Classroom;

namespace QLPM.Console.Features.Classroom;

/// <summary>Một máy có thể được gọi: tên máy và người đang đăng nhập.</summary>
public sealed record SpotlightCandidate(string Machine, string? User);

/// <summary>
/// Gọi ngẫu nhiên: hiệu ứng quay qua tên các máy ~1,5 giây rồi dừng ở máy được chọn
/// (<see cref="SpotlightPicker"/>: hết lượt cả lớp mới gọi lại). Không modal: GV vẫn thao tác cửa sổ chính.
/// </summary>
public partial class SpotlightWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly SpotlightPicker _picker;
    private readonly Func<IReadOnlyList<SpotlightCandidate>> _candidates;
    private readonly Func<string, SpotlightArgs, Task<string?>> _notify;
    private readonly Action<string> _project;
    private readonly Action<string> _control;
    private readonly DispatcherTimer _timer = new();
    private readonly Random _random = new();
    private IReadOnlyList<SpotlightCandidate> _spinList = [];
    private SpotlightCandidate? _final;
    private int _ticks;
    private string? _current;

    public SpotlightWindow(SpotlightPicker picker, Func<IReadOnlyList<SpotlightCandidate>> candidates,
        Func<string, SpotlightArgs, Task<string?>> notify, Action<string> project, Action<string> control)
    {
        InitializeComponent();
        _picker = picker;
        _candidates = candidates;
        _notify = notify;
        _project = project;
        _control = control;
        _timer.Tick += Timer_Tick;
        Closed += (_, _) => _timer.Stop();
        UpdateRound();
        AllowActions(false);
    }

    private void AllowActions(bool ok)
    {
        ProjectButton.Allow(ok, "Quay chọn một máy trước.");
        ControlButton.Allow(ok, "Quay chọn một máy trước.");
    }

    /// <summary>Máy vừa được gọi (null khi chưa quay).</summary>
    public string? Current => _current;

    private void UpdateRound()
    {
        var all = _candidates();
        int called = all.Count(c => _picker.Called.Contains(c.Machine));
        RoundText.Text = all.Count == 0 ? "Chưa có máy nào đang kết nối." : $"Vòng này đã gọi {called}/{all.Count} máy đang kết nối.";
    }

    private void Spin_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = "";
        var list = _candidates();
        string? pick = _picker.Next(list.Select(c => c.Machine).ToList());
        if (pick is null)
        {
            ErrorText.Text = "Không có máy nào đang kết nối để gọi.";
            return;
        }
        _final = list.First(c => c.Machine == pick);
        _spinList = list;
        _current = null;
        _ticks = 0;
        SpinButton.IsEnabled = false;
        AllowActions(false);
        SubText.Text = "";
        if (list.Count == 1) { Finish(); return; }
        _timer.Interval = TimeSpan.FromMilliseconds(50);
        _timer.Start();
    }

    private void Timer_Tick(object? sender, EventArgs e)
    {
        _ticks++;
        if (_ticks >= 18) { _timer.Stop(); Finish(); return; }
        NameText.Text = _spinList[_random.Next(_spinList.Count)].Machine;
        _timer.Interval = TimeSpan.FromMilliseconds(50 + _ticks * _ticks * 1.2); // chậm dần
    }

    private async void Finish()
    {
        var pick = _final!;
        _current = pick.Machine;
        NameText.Text = pick.Machine;
        SubText.Text = string.IsNullOrWhiteSpace(pick.User) ? "" : pick.User;
        SpinButton.Content = "Gọi tiếp";
        SpinButton.IsEnabled = true;
        AllowActions(true);
        UpdateRound();
        System.Media.SystemSounds.Exclamation.Play();
        if (NotifyCheck.IsChecked != true) return;
        var args = new SpotlightArgs(string.IsNullOrWhiteSpace(NoteInput.Text) ? null : NoteInput.Text.Trim());
        string? error = await _notify(pick.Machine, args);
        if (error is not null && _current == pick.Machine) ErrorText.Text = $"Không báo được cho {pick.Machine}: {error}";
    }

    private void NewRound_Click(object sender, RoutedEventArgs e)
    {
        _picker.Reset();
        UpdateRound();
    }

    private void Project_Click(object sender, RoutedEventArgs e)
    {
        if (_current is not null) _project(_current);
    }

    private void Control_Click(object sender, RoutedEventArgs e)
    {
        if (_current is not null) _control(_current);
    }
}
