using QLPM.Core.Agent;
using QLPM.Core.Classroom;
using WCheckBox = System.Windows.Controls.CheckBox;
using WRadioButton = System.Windows.Controls.RadioButton;
using WToggle = System.Windows.Controls.Primitives.ToggleButton;
using WTextBlock = System.Windows.Controls.TextBlock;
using WStackPanel = System.Windows.Controls.StackPanel;
using WBorder = System.Windows.Controls.Border;
using Thickness = System.Windows.Thickness;

namespace QLPM.Agent;

/// <summary>
/// Cửa sổ làm bài thi / bình chọn. Câu hỏi và lựa chọn được xáo trên từng máy (nếu GV bật);
/// câu trả lời luôn ghi theo chỉ số gốc. Mỗi lần chọn là lưu tạm lên máy GV.
/// </summary>
internal partial class QuizWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly AgentClient _client;
    private readonly QuizSession _session;
    private readonly Dictionary<string, List<(WToggle Button, int Original)>> _choices = new();
    private readonly System.Windows.Threading.DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _done;

    private bool IsPoll => _session.Args.Mode == QuizModes.Poll;

    public QuizWindow(AgentClient client, QuizSession session)
    {
        InitializeComponent();
        _client = client;
        _session = session;
        var args = session.Args;
        Title = (IsPoll ? "Bình chọn: " : "Bài thi: ") + args.Title;
        QuizTitle.Text = args.Title;
        NameBox.Text = client.StudentName;
        NameBox.TextChanged += (_, _) => Changed();
        SubmitButton.Content = IsPoll ? "Gửi bình chọn" : "Nộp bài";
        if (IsPoll)
        {
            TimerBox.Visibility = System.Windows.Visibility.Collapsed;
        }
        else
        {
            // Bài thi: toàn màn hình, không có nút đóng; chỉ đóng khi đã nộp (Alt+F4 cũng không đóng được).
            Bar.ShowClose = false;
            WindowState = System.Windows.WindowState.Maximized;
            if (args.Lockdown is { } lockdown)
            {
                // Thi nghiêm ngặt: luôn trên cùng, không thu nhỏ được; ExamLockdownHost lo phần chặn phím / đóng ứng dụng.
                Topmost = true;
                Bar.ShowMinimize = false;
                Bar.ShowMaximize = false;
                ResizeMode = System.Windows.ResizeMode.NoResize;
                Title = "🔒 " + Title;
                var notice = new WBorder
                {
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFE, 0xF3, 0xC7)),
                    BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xD9, 0x77, 0x06)),
                    BorderThickness = new Thickness(1), CornerRadius = new System.Windows.CornerRadius(6),
                    Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 12),
                    Child = new WTextBlock
                    {
                        TextWrapping = System.Windows.TextWrapping.Wrap,
                        Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x78, 0x35, 0x0F)),
                        Text = "🔒 Chế độ thi nghiêm ngặt. Giáo viên được báo mỗi khi bạn rời cửa sổ này" +
                               (lockdown.CloseApps ? ", và các ứng dụng như trình duyệt, chat, Task Manager sẽ bị đóng" : "") +
                               (lockdown.BlockWeb ? ". Internet bị chặn trong giờ thi" : "") + ".",
                    },
                };
                QuestionPanel.Children.Add(notice);
            }
        }

        var rng = new Random();
        var questions = args.ShuffleQuestions && !IsPoll ? args.Questions.OrderBy(_ => rng.Next()).ToList() : args.Questions;
        int number = 0;
        foreach (var q in questions)
        {
            number++;
            var card = new WBorder { Style = (System.Windows.Style)FindResource("Card"), Margin = new Thickness(0, 0, 0, 12) };
            var box = new WStackPanel();
            if (!IsPoll)
            {
                string points = q.Points == 1 ? "" : $" · {q.Points:0.##} điểm";
                string multi = q.Multiple ? " · chọn tất cả đáp án đúng" : "";
                box.Children.Add(new WTextBlock { Text = $"Câu {number}{points}{multi}", Style = (System.Windows.Style)FindResource("HintText") });
            }
            box.Children.Add(new WTextBlock { Text = q.Text, FontWeight = System.Windows.FontWeights.SemiBold, FontSize = 16, TextWrapping = System.Windows.TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) });
            var order = Enumerable.Range(0, q.Choices.Count).ToList();
            if (args.ShuffleChoices && !IsPoll) order = order.OrderBy(_ => rng.Next()).ToList();
            var list = new List<(WToggle, int)>();
            for (int i = 0; i < order.Count; i++)
            {
                var label = new WTextBlock { Text = $"{(char)('A' + i)}. {q.Choices[order[i]]}", TextWrapping = System.Windows.TextWrapping.Wrap };
                WToggle button = q.Multiple
                    // CheckBox WPF-UI có Padding trái 11 px: bỏ để ô vuông thẳng lề với RadioButton
                    ? new WCheckBox { Content = label, Margin = new Thickness(0, 4, 0, 0), Padding = new Thickness(0, 5, 0, 6), MinWidth = 0 }
                    : new WRadioButton { Content = label, GroupName = "q-" + q.Id, Margin = new Thickness(0, 4, 0, 0) };
                if (session.Answers.TryGetValue(q.Id, out var saved) && saved.Contains(order[i])) button.IsChecked = true;
                button.Checked += (_, _) => Changed();
                button.Unchecked += (_, _) => Changed();
                box.Children.Add(button);
                list.Add((button, order[i]));
            }
            card.Child = box;
            QuestionPanel.Children.Add(card);
            _choices[q.Id] = list;
        }

        _tick.Tick += (_, _) => UpdateTimer();
        if (!IsPoll) { _tick.Start(); UpdateTimer(); }
        UpdateProgress();
        Closing += (_, e) => { if (!_done && !IsPoll) e.Cancel = true; };
        client.QuizFinished += OnFinished;
        Closed += (_, _) => { client.QuizFinished -= OnFinished; _tick.Stop(); };
    }

    private Dictionary<string, List<int>> Collect() =>
        _choices.Select(kv => (kv.Key, Picked: kv.Value.Where(c => c.Button.IsChecked == true).Select(c => c.Original).OrderBy(i => i).ToList()))
            .Where(x => x.Picked.Count > 0).ToDictionary(x => x.Key, x => x.Picked);

    private void Changed()
    {
        if (_done || !IsLoaded) return;
        UpdateProgress();
        _client.SaveQuizAnswers(_session.Args.Id, NameBox.Text, Collect());
    }

    private void UpdateProgress() => ProgressText.Text = IsPoll ? "" : $"Đã làm {Collect().Count}/{_choices.Count} câu";

    private void UpdateTimer()
    {
        if (_session.EndsAt is not { } ends) { TimerBox.Visibility = System.Windows.Visibility.Collapsed; return; }
        var left = ends - DateTimeOffset.UtcNow;
        if (left < TimeSpan.Zero) left = TimeSpan.Zero;
        TimerText.Text = $"{(int)left.TotalMinutes:00}:{left.Seconds:00}";
    }

    private static async Task<bool> AskAsync(string title, string text, string? yes)
    {
        var box = new Wpf.Ui.Controls.MessageBox { Title = title, Content = text, CloseButtonText = yes is null ? "OK" : "Hủy" };
        if (yes is not null) { box.PrimaryButtonText = yes; box.IsPrimaryButtonEnabled = true; }
        var result = await box.ShowDialogAsync();
        return result == Wpf.Ui.Controls.MessageBoxResult.Primary;
    }

    private async void Submit_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        if (_done) return;
        if (string.IsNullOrWhiteSpace(NameBox.Text)) { await AskAsync(Title, "Hãy ghi họ tên trước khi nộp.", null); NameBox.Focus(); return; }
        var answers = Collect();
        if (IsPoll && answers.Count == 0) { await AskAsync(Title, "Hãy chọn một lựa chọn.", null); return; }
        if (!IsPoll)
        {
            int missing = _choices.Count - answers.Count;
            string text = missing > 0 ? $"Còn {missing} câu chưa làm. Vẫn nộp bài?" : "Nộp bài? Sau khi nộp không sửa được nữa.";
            if (!await AskAsync(Title, text, "Nộp bài")) return;
        }
        SubmitButton.IsEnabled = false;
        await _client.SubmitQuizAsync(_session.Args.Id, NameBox.Text, answers, CancellationToken.None);
    }

    private void OnFinished(QuizOutcome outcome)
    {
        if (outcome.Session != _session) return;
        Dispatcher.BeginInvoke(async () =>
        {
            _done = true;
            _tick.Stop();
            string text = outcome.Error == "queued"
                ? "Đã nộp. Bài sẽ được gửi tới giáo viên khi có kết nối lại."
                : !outcome.Ok ? "Nộp không thành công: " + outcome.Error
                : IsPoll ? "Đã gửi bình chọn. Cảm ơn!"
                : outcome.Score is { } s ? $"Đã nộp bài. Điểm: {s:0.##}/{outcome.MaxScore:0.##}" : "Đã nộp bài.";
            await AskAsync(Title, text, null);
            Close();
        });
    }
}
