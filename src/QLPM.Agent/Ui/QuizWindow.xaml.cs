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
    /// <summary>Câu Đúng/Sai: mỗi ý một cặp nút Đúng / Sai.</summary>
    private readonly Dictionary<string, List<(WRadioButton True, WRadioButton False)>> _statements = new();
    /// <summary>Câu trả lời ngắn: ô gõ.</summary>
    private readonly Dictionary<string, Wpf.Ui.Controls.TextBox> _texts = new();
    private int Total => _choices.Count + _statements.Count + _texts.Count;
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
        // xáo câu trong từng phần (giữ thứ tự các phần: PHẦN I trước PHẦN II…)
        var questions = args.ShuffleQuestions && !IsPoll
            ? args.Questions.Select((q, i) => (q, i)).GroupBy(x => x.q.Part ?? "").OrderBy(g => g.Min(x => x.i))
                .SelectMany(g => g.OrderBy(_ => rng.Next()).Select(x => x.q)).ToList()
            : args.Questions;
        int number = 0;
        string? part = null;
        foreach (var q in questions)
        {
            number++;
            if (!IsPoll && q.Part is { Length: > 0 } p && p != part)
                QuestionPanel.Children.Add(new WTextBlock
                {
                    Text = p, FontWeight = System.Windows.FontWeights.Bold, FontSize = 16, TextWrapping = System.Windows.TextWrapping.Wrap,
                    Margin = new Thickness(0, number == 1 ? 0 : 8, 0, 8),
                });
            part = q.Part;
            var card = new WBorder { Style = (System.Windows.Style)FindResource("Card"), Margin = new Thickness(0, 0, 0, 12) };
            var box = new WStackPanel();
            if (!IsPoll)
            {
                string points = q.Points == 1 ? "" : $" · {q.Points:0.##} điểm";
                string how = q.IsTrueFalse ? " · chọn Đúng hoặc Sai cho từng ý" : q.IsShort ? " · gõ câu trả lời" : q.Multiple ? " · chọn tất cả đáp án đúng" : "";
                box.Children.Add(new WTextBlock { Text = $"Câu {number}{points}{how}", Style = (System.Windows.Style)FindResource("HintText") });
            }
            var stem = new WTextBlock { FontWeight = System.Windows.FontWeights.SemiBold, FontSize = 16, TextWrapping = System.Windows.TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) };
            QLPM.Maths.MathText.Fill(stem, q.Text);
            box.Children.Add(stem);
            if (QuizImage(q.Image) is { } image) box.Children.Add(image);

            if (q.IsShort)
            {
                var input = new Wpf.Ui.Controls.TextBox
                {
                    MaxLength = QuizKinds.MaxShortAnswer, PlaceholderText = "Gõ câu trả lời", MaxWidth = 520, HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                    MinWidth = 320, Margin = new Thickness(0, 4, 0, 0),
                };
                System.Windows.Automation.AutomationProperties.SetName(input, $"Câu trả lời câu {number}");
                if (session.Texts.TryGetValue(q.Id, out var savedText)) input.Text = savedText;
                input.TextChanged += (_, _) => Changed();
                box.Children.Add(input);
                _texts[q.Id] = input;
            }
            else if (q.IsTrueFalse)
            {
                var rows = new List<(WRadioButton, WRadioButton)>();
                for (int i = 0; i < q.Choices.Count; i++)
                {
                    var grid = new System.Windows.Controls.Grid { Margin = new Thickness(0, 4, 0, 0) };
                    grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition());
                    grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = System.Windows.GridLength.Auto });
                    var label = new WTextBlock { TextWrapping = System.Windows.TextWrapping.Wrap, VerticalAlignment = System.Windows.VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
                    QLPM.Maths.MathText.Fill(label, $"{(char)('a' + i)}) {q.Choices[i]}");
                    grid.Children.Add(label);
                    var pick = new WStackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
                    var yes = new WRadioButton { Content = "Đúng", GroupName = $"q-{q.Id}-{i}", MinWidth = 0, Margin = new Thickness(0, 0, 16, 0) };
                    var no = new WRadioButton { Content = "Sai", GroupName = $"q-{q.Id}-{i}", MinWidth = 0 };
                    if (session.Answers.TryGetValue(q.Id, out var savedTf))
                    {
                        yes.IsChecked = savedTf.Contains(QuizKinds.TrueFalseAnswer(i, true));
                        no.IsChecked = savedTf.Contains(QuizKinds.TrueFalseAnswer(i, false));
                    }
                    yes.Checked += (_, _) => Changed();
                    no.Checked += (_, _) => Changed();
                    pick.Children.Add(yes);
                    pick.Children.Add(no);
                    System.Windows.Controls.Grid.SetColumn(pick, 1);
                    grid.Children.Add(pick);
                    box.Children.Add(grid);
                    rows.Add((yes, no));
                }
                _statements[q.Id] = rows;
            }
            else
            {
                var order = Enumerable.Range(0, q.Choices.Count).ToList();
                if (args.ShuffleChoices && !IsPoll) order = order.OrderBy(_ => rng.Next()).ToList();
                var list = new List<(WToggle, int)>();
                for (int i = 0; i < order.Count; i++)
                {
                    var label = new WTextBlock { TextWrapping = System.Windows.TextWrapping.Wrap };
                    QLPM.Maths.MathText.Fill(label, $"{(char)('A' + i)}. {q.Choices[order[i]]}");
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
                _choices[q.Id] = list;
            }
            card.Child = box;
            QuestionPanel.Children.Add(card);
        }
        _tick.Tick += (_, _) => UpdateTimer();
        if (!IsPoll) { _tick.Start(); UpdateTimer(); }
        UpdateProgress();
        Closing += (_, e) => { if (!_done && !IsPoll) e.Cancel = true; };
        client.QuizFinished += OnFinished;
        Closed += (_, _) => { client.QuizFinished -= OnFinished; _tick.Stop(); };
    }

    private Dictionary<string, List<int>> Collect()
    {
        var result = _choices.Select(kv => (kv.Key, Picked: kv.Value.Where(c => c.Button.IsChecked == true).Select(c => c.Original).OrderBy(i => i).ToList()))
            .Where(x => x.Picked.Count > 0).ToDictionary(x => x.Key, x => x.Picked);
        foreach (var (id, rows) in _statements)
        {
            var picked = rows.SelectMany((r, i) => r.True.IsChecked == true ? [QuizKinds.TrueFalseAnswer(i, true)]
                : r.False.IsChecked == true ? new[] { QuizKinds.TrueFalseAnswer(i, false) } : []).ToList();
            if (picked.Count > 0) result[id] = picked;
        }
        return result;
    }

    private Dictionary<string, string> CollectTexts() =>
        _texts.Where(kv => kv.Value.Text.Trim().Length > 0).ToDictionary(kv => kv.Key, kv => kv.Value.Text.Trim());

    private int AnsweredCount() => QuizScoring.Answered(Collect(), CollectTexts());

    /// <summary>Ảnh của câu hỏi (base64 từ GV). Ảnh hỏng thì bỏ qua.</summary>
    private static System.Windows.Controls.Image? QuizImage(string? base64)
    {
        if (base64 is null) return null;
        try
        {
            var bmp = new System.Windows.Media.Imaging.BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bmp.StreamSource = new System.IO.MemoryStream(Convert.FromBase64String(base64));
            bmp.EndInit();
            bmp.Freeze();
            return new System.Windows.Controls.Image
            {
                Source = bmp, MaxHeight = 380, MaxWidth = 900, Stretch = System.Windows.Media.Stretch.Uniform,
                StretchDirection = System.Windows.Controls.StretchDirection.DownOnly, HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 10),
            };
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException or System.IO.IOException or ArgumentException) { return null; }
    }

    private void Changed()
    {
        if (_done || !IsLoaded) return;
        UpdateProgress();
        _client.SaveQuizAnswers(_session.Args.Id, NameBox.Text, Collect(), CollectTexts());
    }

    private void UpdateProgress() => ProgressText.Text = IsPoll ? "" : $"Đã làm {AnsweredCount()}/{Total} câu";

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
            int missing = Total - AnsweredCount();
            string text = missing > 0 ? $"Còn {missing} câu chưa làm. Vẫn nộp bài?" : "Nộp bài? Sau khi nộp không sửa được nữa.";
            if (!await AskAsync(Title, text, "Nộp bài")) return;
        }
        SubmitButton.IsEnabled = false;
        await _client.SubmitQuizAsync(_session.Args.Id, NameBox.Text, answers, CancellationToken.None, CollectTexts());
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
