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
    private int _unread;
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
        _ = LoadMachineKeyAsync();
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
        string? url = MessageArgs.IsSafeUrl(message.Url) ? message.Url : null;
        _messages.Insert(0, new MessageRow(DateTime.Now.ToString("HH:mm"), (message.Text ?? "").Trim(), url, IsNew: !IsActive));
        while (_messages.Count > 100) _messages.RemoveAt(_messages.Count - 1);
        NoMessages.Visibility = System.Windows.Visibility.Collapsed;
        if (!IsActive) { _unread++; UpdateUnread(); }
    }

    /// <summary>Số tin chưa xem (đếm khi cửa sổ không ở trước); mở cửa sổ ra thì coi như đã xem.</summary>
    private void UpdateUnread()
    {
        UnreadBadge.Visibility = _unread > 0 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        UnreadText.Text = $"{_unread} tin mới";
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (_unread == 0) return;
        _unread = 0;
        UpdateUnread();
        // bỏ dấu "Mới" sau khi HS đã thấy (giữ thêm vài giây cho dễ nhận ra tin nào vừa tới)
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            for (int i = 0; i < _messages.Count; i++)
                if (_messages[i].IsNew) _messages[i] = _messages[i] with { IsNew = false };
        };
        timer.Start();
    }

    /// <summary>Link chỉ mở khi HS bấm (đã kiểm tra http/https khi nhận).</summary>
    private void OpenLink_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        if ((sender as System.Windows.FrameworkElement)?.Tag is string url && MessageArgs.IsSafeUrl(url))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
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

    public sealed record MessageRow(string Time, string Text, string? Url = null, bool IsNew = false)
    {
        public bool HasLink => Url is not null;
    }
}
