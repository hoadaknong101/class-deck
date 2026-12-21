using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using QLPM.Core.Agent;
using QLPM.Core.Classroom;

namespace QLPM.Agent;

/// <summary>
/// Phòng chờ ca thi trên máy HS: danh sách tên của lớp (HS chưa thi), HS bấm tên mình → máy GV giữ tên đó cho máy này và hiện
/// "Sẵn sàng". Tên bạn khác đã chọn thì xám. Cửa sổ đóng khi GV bấm Bắt đầu (cửa sổ làm bài hiện ra) hoặc hủy / thu ca thi.
/// </summary>
internal partial class QuizLobbyWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly AgentClient _client;
    private readonly QuizLobby _lobby;
    private bool _closing;

    public QuizLobbyWindow(AgentClient client, QuizLobby lobby)
    {
        InitializeComponent();
        _client = client;
        _lobby = lobby;
        var a = lobby.Args;
        Title = "Phòng chờ thi: " + a.Title;
        ExamTitle.Text = a.Title;
        ExamInfo.Text = string.Join("  ·  ", new[]
        {
            a.ClassName is { Length: > 0 } c ? "Lớp " + c : null,
            "Ca " + a.Session,
            a.QuestionCount > 0 ? a.QuestionCount + " câu" : null,
            a.DurationMinutes + " phút",
        }.Where(x => x is not null));
        OtherPanel.Visibility = a.AllowOther ? Visibility.Visible : Visibility.Collapsed;
        Closing += (_, e) => { if (!_closing) e.Cancel = true; }; // Alt+F4 không đóng được
        // Phòng hờ máy GV tắt ngang khi còn phòng chờ: sau 3 giờ không bắt đầu thì tự đóng, không để HS kẹt cửa sổ trên cùng.
        var expire = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromHours(3) };
        expire.Tick += (_, _) => { expire.Stop(); CloseLobby(); };
        expire.Start();
        Closed += (_, _) => expire.Stop();
        Render();
    }

    public string QuizId => _lobby.Args.Id;

    /// <summary>Đóng hẳn (GV bắt đầu / hủy ca).</summary>
    public void CloseLobby()
    {
        _closing = true;
        Close();
    }

    /// <summary>Gọi khi trạng thái phòng chờ đổi (luồng bất kỳ).</summary>
    public void OnUpdated() => Dispatcher.BeginInvoke(Render);

    private void Render()
    {
        bool ready = _lobby.Joined is not null;
        ReadyPanel.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        PickPanel.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        ReadyName.Text = _lobby.Joined ?? "";
        string? error = _lobby.Error is null ? null : _lobby.Error == "offline" ? "Chưa kết nối được máy giáo viên, thử lại sau giây lát." : QuizJoinErrors.Text(_lobby.Error);
        ErrorText.Text = error ?? "";
        ErrorText.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
        if (ready) return;

        string filter = QuizNames.Key(SearchBox.Text);
        var taken = _lobby.Taken.Select(QuizNames.Key).ToHashSet(StringComparer.Ordinal);
        Names.Items.Clear();
        int index = 0;
        foreach (var name in _lobby.Args.Roster)
        {
            index++;
            string key = QuizNames.Key(name);
            if (filter.Length > 0 && !key.Contains(filter, StringComparison.Ordinal)) continue;
            bool isTaken = taken.Contains(key);
            var button = new Wpf.Ui.Controls.Button
            {
                Width = 260, MinHeight = 56, Margin = new Thickness(0, 0, 10, 10), Padding = new Thickness(14, 8, 14, 8),
                HorizontalContentAlignment = System.Windows.HorizontalAlignment.Left, IsEnabled = !isTaken && !_lobby.Pending,
                Content = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = $"{index}. {name}", FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap },
                        new TextBlock { Text = isTaken ? "đã có bạn chọn" : "", FontSize = 12, Foreground = System.Windows.Media.Brushes.Gray,
                                        Visibility = isTaken ? Visibility.Visible : Visibility.Collapsed },
                    },
                },
            };
            System.Windows.Automation.AutomationProperties.SetName(button, name);
            button.Click += (_, _) => Pick(name);
            Names.Items.Add(button);
        }
        if (Names.Items.Count == 0)
            Names.Items.Add(new TextBlock
            {
                Style = (Style)FindResource("HintText"), FontSize = 15,
                Text = _lobby.Args.Roster.Count == 0 ? "Giáo viên chưa gửi danh sách lớp: gõ họ tên của em ở ô bên dưới."
                    : "Không thấy tên nào khớp. Xóa bớt chữ trong ô tìm.",
            });
    }

    private void Pick(string name)
    {
        _lobby.Error = null;
        if (_client.JoinQuizLobby(_lobby.Args.Id, name)) Render();
    }

    private void Search_Changed(object sender, TextChangedEventArgs e) => Render();

    private void Other_Click(object sender, RoutedEventArgs e)
    {
        string name = QuizNames.Clean(OtherName.Text);
        if (name.Length < 2) { _lobby.Error = QuizJoinErrors.BadName; Render(); return; }
        Pick(name);
    }

    private void Change_Click(object sender, RoutedEventArgs e)
    {
        _lobby.Error = null;
        _client.JoinQuizLobby(_lobby.Args.Id, null);
    }
}
