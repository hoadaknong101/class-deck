using System.Collections.ObjectModel;
using QLPM.Core.Agent;
using QLPM.Core.Protocol;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using MediaColor = System.Windows.Media.Color;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace QLPM.Agent;

/// <summary>
/// Cửa sổ chính của học sinh: trạng thái kết nối, giơ tay, nộp bài, mở thư mục bài tập,
/// danh sách bài được giao (kèm mã kiểm tra khi đã nộp) và tin nhắn của giáo viên.
/// Đóng cửa sổ chỉ ẩn đi; Agent vẫn chạy ở khay hệ thống.
/// </summary>
internal partial class StudentHomeWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly AgentClient _client;
    private readonly string _room;
    private readonly Action<ReceivedAssignment?> _openSubmit;
    private readonly ObservableCollection<AssignmentRow> _assignments = [];
    private readonly ObservableCollection<MessageRow> _messages = [];
    private readonly Dictionary<string, string> _receipts = new(StringComparer.Ordinal);
    private bool _exiting;

    public StudentHomeWindow(AgentClient client, string room, Action<ReceivedAssignment?> openSubmit)
    {
        InitializeComponent();
        // Logo ở thanh tiêu đề như Console (khung 16 px vẽ riêng)
        AppTitleBar.Icon = new Wpf.Ui.Controls.ImageIcon { Source = WpfHost.Logo(16, this), Width = 16, Height = 16 };
        _client = client;
        _room = room;
        _openSubmit = openSubmit;
        AssignmentGrid.ItemsSource = _assignments;
        MessageList.ItemsSource = _messages;
        UpdateState(client.State);
        UpdateHand(client.HandRaised);
        UpdateMonitoring(client.Monitoring);
        RefreshAssignments();
        HistoryList.ItemsSource = _history;
        RefreshHistory();
        client.Journal.Changed += () => Dispatcher.BeginInvoke(RefreshHistory);
        _ = LoadMachineKeyAsync();
    }

    private readonly ObservableCollection<MessageRow> _history = [];

    private void RefreshHistory()
    {
        _history.Clear();
        foreach (var e in _client.Journal.Entries.Reverse())
        {
            string time = e.Start.ToLocalTime().ToString("HH:mm") + "–" + (e.End is { } end ? end.ToLocalTime().ToString("HH:mm") : "nay");
            _history.Add(new MessageRow(time, e.Describe() + (e.End is null ? " (đang diễn ra)" : "")));
        }
        NoHistory.Visibility = _history.Count == 0 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    }

    private async Task LoadMachineKeyAsync()
    {
        string? fp = await _client.MachineKeyFingerprintAsync();
        MachineKeyText.Text = fp is null ? "Khóa máy: chưa có (Helper không chạy)" : "Khóa máy: " + QLPM.Core.Security.Fingerprint.Pretty(fp)[..24] + "…";
    }

    private ReceivedAssignment? SelectedAssignment() => (AssignmentGrid.SelectedItem as AssignmentRow)?.Assignment;

    private async void Hand_Click(object sender, System.Windows.RoutedEventArgs e) => await _client.SetHandRaisedAsync(!_client.HandRaised);
    private void Submit_Click(object sender, System.Windows.RoutedEventArgs e) => _openSubmit(SelectedAssignment());
    private void Folder_Click(object sender, System.Windows.RoutedEventArgs e) =>
        FolderOpener.Open((SelectedAssignment() ?? _client.Assignments.FirstOrDefault())?.Folder ?? QLPM.Core.QlpmPaths.ClassFilesDir);

    private void AssignmentGrid_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (SelectedAssignment() is { } a) _openSubmit(a);
    }

    // ───── Cập nhật từ AgentTray (đã ở luồng giao diện) ─────

    internal void UpdateState(AgentState state)
    {
        HelloText.Text = $"Xin chào, {_client.StudentName}";
        (StatusText.Text, StatusDot.Fill) = state switch
        {
            AgentState.Connected => ($"Phòng {_room} · đã kết nối giáo viên", Rgb(22, 163, 74)),
            AgentState.Connecting => ($"Phòng {_room} · đang kết nối…", Rgb(234, 179, 8)),
            AgentState.Searching => ($"Phòng {_room} · đang tìm máy giáo viên…", Rgb(234, 179, 8)),
            _ => ($"Phòng {_room} · mất kết nối, đang thử lại…", Rgb(220, 38, 38)),
        };
    }

    internal void UpdateHand(bool raised)
    {
        HandTitle.Text = raised ? "Hạ tay" : "Giơ tay";
        HandHint.Text = raised ? "Đang chờ giáo viên" : "Gọi giáo viên";
        HandButton.Tag = raised ? "active" : null;
        System.Windows.Automation.AutomationProperties.SetName(HandButton, HandTitle.Text);
    }

    internal void UpdateMonitoring(bool on) => MonitorBar.Visibility = on ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

    internal void RefreshAssignments()
    {
        string? selected = SelectedAssignment()?.Args.Id;
        _assignments.Clear();
        foreach (var a in _client.Assignments)
        {
            _assignments.Add(new AssignmentRow(a,
                a.ReceivedAt.ToLocalTime().ToString("HH:mm dd/MM"),
                a.Args.Due is { } due ? due.ToLocalTime().ToString("HH:mm dd/MM") : "không hạn",
                _receipts.TryGetValue(a.Args.Id, out var r) ? "✔ " + r : "chưa nộp"));
        }
        AssignmentGrid.SelectedItem = _assignments.FirstOrDefault(r => r.Assignment.Args.Id == selected);
    }

#if DEBUG
    /// <summary>Chỉ bản Debug (--demo-ui): hiện bài mẫu và trạng thái đã kết nối để chụp màn hình.</summary>
    internal void ShowDemo(IEnumerable<(ReceivedAssignment Assignment, string? Receipt)> items)
    {
        _assignments.Clear();
        foreach (var (a, receipt) in items)
            _assignments.Add(new AssignmentRow(a, a.ReceivedAt.ToLocalTime().ToString("HH:mm dd/MM"),
                a.Args.Due is { } due ? due.ToLocalTime().ToString("HH:mm dd/MM") : "không hạn", receipt is null ? "chưa nộp" : "✔ " + receipt));
        UpdateState(AgentState.Connected);
    }
#endif

    internal void OnSubmitted(SubmitOutcome outcome)
    {
        if (outcome.Ok && outcome.Receipt is not null) _receipts[outcome.Assignment.Args.Id] = outcome.Receipt;
        RefreshAssignments();
    }

    internal void AddMessage(MessageArgs message)
    {
        string text = (message.Text ?? "").Replace('\n', ' ');
        if (MessageArgs.IsSafeUrl(message.Url)) text += "  🔗 " + message.Url;
        _messages.Insert(0, new MessageRow(DateTime.Now.ToString("HH:mm"), text));
        while (_messages.Count > 100) _messages.RemoveAt(_messages.Count - 1);
        NoMessages.Visibility = System.Windows.Visibility.Collapsed;
    }

    internal void ShowHome()
    {
        UpdateState(_client.State);
        WpfHost.Show(this);
    }

    /// <summary>Đóng hẳn khi Agent thoát (bình thường nút X chỉ ẩn cửa sổ).</summary>
    internal void CloseForReal()
    {
        _exiting = true;
        Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_exiting) { e.Cancel = true; Hide(); return; }
        base.OnClosing(e);
    }

    private static Brush Rgb(byte r, byte g, byte b) => new SolidColorBrush(MediaColor.FromRgb(r, g, b));

    public sealed record AssignmentRow(ReceivedAssignment Assignment, string Received, string Due, string Submitted)
    {
        public string Title => Assignment.Args.Title;
    }

    public sealed record MessageRow(string Time, string Text);
}
