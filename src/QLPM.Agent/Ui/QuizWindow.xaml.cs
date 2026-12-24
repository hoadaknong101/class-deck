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
    /// <summary>Câu điền khuyết: các ô trống theo thứ tự.</summary>
    private readonly Dictionary<string, List<Wpf.Ui.Controls.TextBox>> _fills = new();
    /// <summary>Câu sắp xếp: thứ tự hiện tại (chỉ số mục gốc) và đã sắp lần nào chưa.</summary>
    private readonly Dictionary<string, (List<int> Order, bool Touched)> _orders = new();
    /// <summary>Câu nối cột / phân loại: với mỗi dòng (theo chỉ số gốc) một ô chọn.</summary>
    private readonly Dictionary<string, System.Windows.Controls.ComboBox[]> _maps = new();
    private int Total => _choices.Count + _statements.Count + _texts.Count + _fills.Count + _orders.Count + _maps.Count;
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
        NameBox.Text = session.FixedName ?? client.StudentName;
        if (session.FixedName is not null)
        {
            // ca thi: tên đã chọn ở phòng chờ, GV giữ đúng tên này
            NameBox.IsReadOnly = true;
            NameBox.ToolTip = "Tên em đã chọn ở phòng chờ. Nhầm tên thì giơ tay báo giáo viên.";
        }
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
                Title += " (nghiêm ngặt)";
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
                        Text = "Chế độ thi nghiêm ngặt. Giáo viên được báo mỗi khi em rời cửa sổ này" +
                               (lockdown.CloseApps ? ", và các ứng dụng như trình duyệt, chat, Task Manager sẽ bị đóng" : "") +
                               (lockdown.BlockWeb ? ". Internet bị chặn trong giờ thi" : "") + ".",
                    },
                };
                QuestionPanel.Children.Add(notice);
            }
        }

        // mã đề: cùng hạt giống thì cùng thứ tự câu / phương án
        var rng = args.Seed is { } seed ? new Random(seed) : new Random();
        if (args.Code is { Length: > 0 } code) QuizTitle.Text += $"  ·  Mã đề {code}";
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
                string how = q.Kind switch
                {
                    QuizKinds.TrueFalse => " · chọn Đúng hoặc Sai cho từng ý",
                    QuizKinds.Short => " · gõ câu trả lời",
                    QuizKinds.Fill => " · điền vào chỗ trống",
                    QuizKinds.Order => " · dùng nút ▲ ▼ để sắp xếp theo đúng thứ tự",
                    QuizKinds.Match => " · nối mỗi dòng bên trái với một dòng bên phải",
                    QuizKinds.Group => " · chọn nhóm cho từng mục",
                    _ => q.Multiple ? " · chọn tất cả đáp án đúng" : "",
                };
                box.Children.Add(new WTextBlock { Text = $"Câu {number}{points}{how}", Style = (System.Windows.Style)FindResource("HintText") });
            }
            var stem = new WTextBlock { FontWeight = System.Windows.FontWeights.SemiBold, FontSize = 16, TextWrapping = System.Windows.TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) };
            if (q.IsFill) _fills[q.Id] = FillBlanks(stem, q, number);
            else QLPM.Maths.MathText.Fill(stem, q.Text);
            box.Children.Add(stem);
            if (QuizImage(q.Image) is { } image) box.Children.Add(image);

            if (q.IsFill)
            {
                // các ô đã nằm trong nội dung câu
            }
            else if (q.IsOrder)
            {
                var list = new WStackPanel();
                var order = session.Answers.TryGetValue(q.Id, out var savedOrder) && savedOrder.Count == q.Choices.Count ? savedOrder : Enumerable.Range(0, q.Choices.Count).ToList();
                _orders[q.Id] = (order, savedOrder is not null);
                BuildOrder(list, q);
                box.Children.Add(list);
            }
            else if (q.IsMapping)
            {
                box.Children.Add(MappingRows(q, rng, args.ShuffleChoices));
            }
            else if (q.IsShort)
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
        client.QuizPauseChanged += OnPauseChanged;
        client.QuizExtended += OnExtended;
        Closed += (_, _) => { client.QuizFinished -= OnFinished; client.QuizPauseChanged -= OnPauseChanged; client.QuizExtended -= OnExtended; _tick.Stop(); };
        if (args.NoCapture)
            // chống phần mềm quay / chụp màn hình: ảnh chụp cửa sổ thi ra màu đen (Windows 10 2004 trở lên)
            SourceInitialized += (_, _) => SetWindowDisplayAffinity(new System.Windows.Interop.WindowInteropHelper(this).Handle, WdaExcludeFromCapture);
        ApplyPause();
    }

    private const uint WdaExcludeFromCapture = 0x11;
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

    private void OnPauseChanged(QuizSession s)
    {
        if (s == _session) Dispatcher.BeginInvoke(ApplyPause);
    }

    private void OnExtended(QuizSession s)
    {
        if (s == _session) Dispatcher.BeginInvoke(UpdateTimer);
    }

    private void ApplyPause()
    {
        bool paused = _session.IsPaused;
        PauseOverlay.Visibility = paused ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        QuestionScroll.IsEnabled = !paused;
        SubmitButton.IsEnabled = !paused && !_done;
        UpdateTimer();
    }

    /// <summary>Nội dung câu điền khuyết: chữ (có công thức) xen ô gõ ở mỗi chỗ trống.</summary>
    private List<Wpf.Ui.Controls.TextBox> FillBlanks(WTextBlock stem, QuizQuestion q, int number)
    {
        var fg = (System.Windows.Media.Brush)FindResource("TextFillColorPrimaryBrush");
        var parts = q.Text.Split(QuizKinds.BlankToken);
        var saved = _session.Texts.TryGetValue(q.Id, out var t) ? t.Split('\n') : [];
        var boxes = new List<Wpf.Ui.Controls.TextBox>();
        stem.LineHeight = 40;
        for (int i = 0; i < parts.Length; i++)
        {
            QLPM.Maths.MathText.AddInlines(stem.Inlines, parts[i], 16, fg);
            if (i == parts.Length - 1) break;
            var input = new Wpf.Ui.Controls.TextBox
            {
                MinWidth = 150, MaxWidth = 320, MaxLength = QuizKinds.MaxShortAnswer, PlaceholderText = $"({i + 1})", FontWeight = System.Windows.FontWeights.Normal,
                Margin = new Thickness(4, 2, 4, 2), Text = i < saved.Length ? saved[i] : "",
            };
            WTextBlock.SetLineHeight(input, double.NaN); // không thừa kế dòng cao 40 của nội dung câu, ô sẽ cao gấp đôi
            System.Windows.Automation.AutomationProperties.SetName(input, $"Câu {number}, chỗ trống {i + 1}");
            input.TextChanged += (_, _) => Changed();
            stem.Inlines.Add(new System.Windows.Documents.InlineUIContainer(input) { BaselineAlignment = System.Windows.BaselineAlignment.Center });
            boxes.Add(input);
        }
        return boxes;
    }

    /// <summary>Câu sắp xếp: mỗi mục một dòng có số thứ tự và nút lên / xuống.</summary>
    private void BuildOrder(WStackPanel list, QuizQuestion q)
    {
        list.Children.Clear();
        var (order, _) = _orders[q.Id];
        for (int pos = 0; pos < order.Count; pos++)
        {
            int at = pos;
            var row = new System.Windows.Controls.Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new System.Windows.GridLength(36) });
            row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition());
            row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = System.Windows.GridLength.Auto });
            var num = new WTextBlock { Text = $"{pos + 1}.", FontWeight = System.Windows.FontWeights.SemiBold, VerticalAlignment = System.Windows.VerticalAlignment.Center };
            var label = new WTextBlock { TextWrapping = System.Windows.TextWrapping.Wrap, VerticalAlignment = System.Windows.VerticalAlignment.Center };
            QLPM.Maths.MathText.Fill(label, q.Choices[order[pos]]);
            var item = new WBorder
            {
                Child = label, Padding = new Thickness(10, 6, 10, 6), CornerRadius = new System.Windows.CornerRadius(6), BorderThickness = new Thickness(1),
            };
            item.SetResourceReference(WBorder.BorderBrushProperty, "CardStrokeColorDefaultBrush");
            item.SetResourceReference(WBorder.BackgroundProperty, "ControlFillColorDefaultBrush");
            var buttons = new WStackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0) };
            var up = new Wpf.Ui.Controls.Button { Content = "▲", IsEnabled = pos > 0, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 4, 0), ToolTip = "Lên" };
            var down = new Wpf.Ui.Controls.Button { Content = "▼", IsEnabled = pos < order.Count - 1, Padding = new Thickness(10, 4, 10, 4), ToolTip = "Xuống" };
            up.Click += (_, _) => MoveOrder(list, q, at, at - 1);
            down.Click += (_, _) => MoveOrder(list, q, at, at + 1);
            buttons.Children.Add(up);
            buttons.Children.Add(down);
            System.Windows.Controls.Grid.SetColumn(item, 1);
            System.Windows.Controls.Grid.SetColumn(buttons, 2);
            row.Children.Add(num);
            row.Children.Add(item);
            row.Children.Add(buttons);
            list.Children.Add(row);
        }
    }

    private void MoveOrder(WStackPanel list, QuizQuestion q, int from, int to)
    {
        var (order, _) = _orders[q.Id];
        if (to < 0 || to >= order.Count) return;
        (order[from], order[to]) = (order[to], order[from]);
        _orders[q.Id] = (order, true);
        BuildOrder(list, q);
        Changed();
    }

    /// <summary>Nối cột / phân loại: cột phải (hoặc các nhóm) đánh chữ a, b, c…; mỗi dòng trái chọn một mục.</summary>
    private System.Windows.UIElement MappingRows(QuizQuestion q, Random rng, bool shuffle)
    {
        var options = q.Options ?? [];
        bool match = q.Kind == QuizKinds.Match;
        var panel = new WStackPanel();
        if (match)
        {
            var right = new WStackPanel { Margin = new Thickness(0, 0, 0, 10) };
            right.Children.Add(new WTextBlock { Text = "Cột phải", Style = (System.Windows.Style)FindResource("HintText") });
            for (int j = 0; j < options.Count; j++)
            {
                var t = new WTextBlock { TextWrapping = System.Windows.TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) };
                QLPM.Maths.MathText.Fill(t, $"{(char)('a' + j)}. {options[j]}");
                right.Children.Add(t);
            }
            panel.Children.Add(right);
        }
        var order = Enumerable.Range(0, q.Choices.Count).ToList();
        if (shuffle && !match) order = order.OrderBy(_ => rng.Next()).ToList();
        var boxes = new System.Windows.Controls.ComboBox[q.Choices.Count];
        var saved = _session.Answers.GetValueOrDefault(q.Id);
        for (int k = 0; k < order.Count; k++)
        {
            int i = order[k];
            var row = new System.Windows.Controls.Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition());
            row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = System.Windows.GridLength.Auto });
            var label = new WTextBlock { TextWrapping = System.Windows.TextWrapping.Wrap, VerticalAlignment = System.Windows.VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
            QLPM.Maths.MathText.Fill(label, match ? $"{i + 1}. {q.Choices[i]}" : q.Choices[i]);
            var combo = new System.Windows.Controls.ComboBox { MinWidth = match ? 120 : 220, MaxWidth = 420 };
            combo.Items.Add(new System.Windows.Controls.ComboBoxItem { Content = match ? "— chọn —" : "— chọn nhóm —", Tag = -1 });
            for (int j = 0; j < options.Count; j++)
                combo.Items.Add(new System.Windows.Controls.ComboBoxItem { Content = match ? $"{(char)('a' + j)}" : options[j], Tag = j });
            int pick = saved is not null && i < saved.Count && saved[i] >= 0 && saved[i] < options.Count ? saved[i] + 1 : 0;
            combo.SelectedIndex = pick;
            combo.SelectionChanged += (_, _) => Changed();
            System.Windows.Automation.AutomationProperties.SetName(combo, $"{q.Choices[i]}");
            System.Windows.Controls.Grid.SetColumn(combo, 1);
            row.Children.Add(label);
            row.Children.Add(combo);
            panel.Children.Add(row);
            boxes[i] = combo;
        }
        _maps[q.Id] = boxes;
        return panel;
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
        foreach (var (id, (order, touched)) in _orders)
            if (touched) result[id] = [.. order];
        foreach (var (id, boxes) in _maps)
        {
            var map = boxes.Select(b => (b.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag is int j ? j : -1).ToList();
            if (map.Any(j => j >= 0)) result[id] = map;
        }
        return result;
    }

    private Dictionary<string, string> CollectTexts()
    {
        var result = _texts.Where(kv => kv.Value.Text.Trim().Length > 0).ToDictionary(kv => kv.Key, kv => kv.Value.Text.Trim());
        foreach (var (id, boxes) in _fills)
            if (boxes.Any(b => b.Text.Trim().Length > 0)) result[id] = string.Join("\n", boxes.Select(b => b.Text.Trim().ReplaceLineEndings(" ")));
        return result;
    }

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

    // Hộp thoại chung kiểu Fluent (src/Shared/FluentMessageBox.cs), cùng dáng với Console
    private Task<bool> AskAsync(string title, string text, string? yes) => Task.FromResult(yes is null
        ? QLPM.Ui.FluentMessageBox.Show(this, text, title, System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information) == System.Windows.MessageBoxResult.OK
        : QLPM.Ui.FluentMessageBox.Confirm(this, title, text, yes));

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
                : IsPoll ? "Đã gửi bình chọn. Cảm ơn em."
                : outcome.Score is { } s ? $"Đã nộp bài. Điểm: {s:0.##}/{outcome.MaxScore:0.##}" : "Đã nộp bài.";
            await AskAsync(Title, text, null);
            Close();
        });
    }
}
