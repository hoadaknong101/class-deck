using QLPM.Ui;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using QLPM.Core.Classroom;
using QLPM.Core.Protocol;

namespace QLPM.Console.Features.Exams;

/// <summary>
/// Thống kê &amp; bảng xếp hạng của kỳ thi (gộp mọi ca), có thể gộp các lớp thi cùng đề. Bục 3 hạng đầu, 8 chỉ số, phổ điểm,
/// xếp loại, bảng hạng chi tiết; tự cập nhật khi HS nộp bài. Chiếu toàn màn hình (F11, có ẩn điểm), lưu ảnh PNG, xuất Excel, in.
/// </summary>
public sealed class RankingWindow : Wpf.Ui.Controls.FluentWindow
{
    private sealed record ScopeItem(string? RunId, string Text) { public override string ToString() => Text; }
    private sealed record Choice(string Key, string Text) { public override string ToString() => Text; }

    private readonly QuizBook _book;
    private readonly QuizPage.IHost _host;
    private readonly string _runId;
    private readonly ComboBox _scope = new() { MinWidth = 220 };
    private readonly ComboBox _show = new() { MinWidth = 140 };
    private readonly ComboBox _praise = new() { MinWidth = 80 };
    private readonly CheckBox _hide = new() { Content = "Ẩn điểm khi chiếu", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private readonly Wpf.Ui.Controls.TitleBar _bar;
    private readonly FrameworkElement _toolbar;
    private readonly StackPanel _board = new() { Margin = new Thickness(24, 16, 24, 24) };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private string _fingerprint = "";
    private QuizStatsResult? _stats;
    private string _title = "", _subtitle = "";
    private bool _fullScreen;

    public RankingWindow(QuizBook book, QuizPage.IHost host, string runId, string? scopeRunId)
    {
        _book = book;
        _host = host;
        _runId = runId;
        Title = "Thống kê & bảng xếp hạng";
        Width = 1100;
        Height = 780;
        MinWidth = 760;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ExtendsContentIntoTitleBar = true;
        WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.Mica;

        // lớp: kỳ thi này, hoặc mọi lớp thi cùng đề
        var first = book.SessionsOf(runId).FirstOrDefault();
        var runs = book.Runs.Where(g => first is not null && (g[0].RunId == runId || (first.PaperId is not null && g[0].PaperId == first.PaperId)))
            .OrderBy(g => g[0].ClassName, StringComparer.CurrentCulture).ToList();
        if (runs.Count > 1) _scope.Items.Add(new ScopeItem(null, $"Tất cả các lớp thi đề này ({runs.Count} lớp)"));
        foreach (var g in runs)
            _scope.Items.Add(new ScopeItem(g[0].RunId, (g[0].ClassName is { Length: > 0 } c ? "Lớp " + c : "Không theo lớp") + $" · {g[0].StartedAt.ToLocalTime():dd/MM}"));
        _scope.SelectedItem = _scope.Items.OfType<ScopeItem>().FirstOrDefault(i => i.RunId == (scopeRunId ?? runId)) ?? (_scope.Items.Count > 0 ? _scope.Items[0] : null);

        foreach (var c in new[] { new Choice("all", "Tất cả"), new Choice("top10", "Top 10"), new Choice("praise", "Được tuyên dương"), new Choice("weak", "Cần cố gắng (< 5)") })
            _show.Items.Add(c);
        _show.SelectedIndex = 0;
        System.Windows.Automation.AutomationProperties.SetName(_scope, "Lớp");
        System.Windows.Automation.AutomationProperties.SetName(_show, "Hiện học sinh");
        System.Windows.Automation.AutomationProperties.SetName(_praise, "Mức điểm tuyên dương");
        foreach (var v in new[] { 7.0, 7.5, 8.0, 8.5, 9.0, 9.5, 10.0 })
            _praise.Items.Add(new Choice(v.ToString(System.Globalization.CultureInfo.InvariantCulture), $"≥ {v:0.#} điểm"));
        _praise.SelectedIndex = 2;
        _scope.SelectionChanged += (_, _) => Render(force: true);
        _show.SelectionChanged += (_, _) => Render(force: true);
        _praise.SelectionChanged += (_, _) => Render(force: true);
        _hide.Click += (_, _) => Render(force: true);

        _toolbar = BuildToolbar();
        _bar = new Wpf.Ui.Controls.TitleBar { Title = Title };
        var root = new DockPanel();
        DockPanel.SetDock(_bar, Dock.Top);
        root.Children.Add(_bar);
        DockPanel.SetDock(_toolbar, Dock.Top);
        root.Children.Add(_toolbar);
        root.Children.Add(new ScrollViewer { Content = _board, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Content = root;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F11 || (e.Key == Key.Escape && _fullScreen)) { ToggleFullScreen(); e.Handled = true; }
        };
        _timer.Tick += (_, _) => Render(force: false);
        Loaded += (_, _) => { Render(force: true); _timer.Start(); };
        Closed += (_, _) => _timer.Stop();
    }

    private FrameworkElement BuildToolbar()
    {
        var panel = new WrapPanel { Margin = new Thickness(20, 0, 20, 4) };
        void Label(string text) => panel.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 6, 0) });
        Label("Lớp");
        panel.Children.Add(_scope);
        Label("Hiển thị");
        panel.Children.Add(_show);
        Label("Tuyên dương từ");
        panel.Children.Add(_praise);
        panel.Children.Add(_hide);
        Wpf.Ui.Controls.Button Btn(string text, Wpf.Ui.Controls.SymbolRegular icon, RoutedEventHandler click, bool primary = false)
        {
            var b = new Wpf.Ui.Controls.Button
            {
                Content = text, Icon = new Wpf.Ui.Controls.SymbolIcon(icon), Margin = new Thickness(8, 4, 0, 4),
            };
            if (primary) b.Style = (Style)FindResource("PrimaryButton");
            b.Click += click;
            panel.Children.Add(b);
            return b;
        }
        panel.Children.Add(new Border { Width = 8 });
        Btn("Công bố điểm", Wpf.Ui.Controls.SymbolRegular.Megaphone24, Publish_Click, primary: true);
        Btn("Chiếu toàn màn hình (F11)", Wpf.Ui.Controls.SymbolRegular.FullScreenMaximize24, (_, _) => ToggleFullScreen());
        Btn("Lưu ảnh PNG", Wpf.Ui.Controls.SymbolRegular.Image24, Png_Click);
        Btn("Xuất Excel", Wpf.Ui.Controls.SymbolRegular.DocumentTable24, Excel_Click, primary: true);
        Btn("In", Wpf.Ui.Controls.SymbolRegular.Print24, Print_Click);
        return panel;
    }

    private IEnumerable<string> ScopeRuns()
    {
        if ((_scope.SelectedItem as ScopeItem)?.RunId is { } one) return [one];
        return _scope.Items.OfType<ScopeItem>().Where(i => i.RunId is not null).Select(i => i.RunId!);
    }

    private double PraiseFrom => double.TryParse((_praise.SelectedItem as Choice)?.Key, System.Globalization.NumberStyles.Float,
        System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 8;

    /// <summary>Dữ liệu xếp hạng: mỗi HS (danh sách lớp + HS ngoài danh sách đã thi) một dòng, điểm thang 10 theo cách lấy điểm của kỳ thi.</summary>
    private (List<RankInput> Inputs, List<QuizRecord> Sessions) Collect()
    {
        var inputs = new List<RankInput>();
        var sessions = new List<QuizRecord>();
        var classes = _host.Classes();
        foreach (var run in ScopeRuns())
        {
            var list = _book.SessionsOf(run);
            if (list.Count == 0) continue;
            sessions.AddRange(list);
            var cls = classes.FirstOrDefault(c => c.Id == list[0].ClassId);
            foreach (var e in _book.RunResults(run, cls is null ? null : QuizNames.Roster(cls.Students.Select(s => s.FullName))))
            {
                double? s10 = null;
                TimeSpan? time = null;
                if (e is { Record: { } rec, Result: { Final: true, Score: { } score } r })
                {
                    s10 = ExamPaper.ToScale10(score, rec.Key.Sum(k => k.Question.Points));
                    time = rec.InLobby ? null : rec.WorkTime(r.UpdatedAt);
                }
                inputs.Add(new RankInput(e.StudentName, e.Record?.ClassName ?? list[0].ClassName, s10, time, e.Record?.Session, e.Machine));
            }
        }
        return (inputs, sessions);
    }

    private void Render(bool force)
    {
        var (inputs, sessions) = Collect();
        string fp = string.Join("|", sessions.Select(s => $"{s.Args.Id}:{s.Results.Values.Count(r => r.Final)}:{s.StoppedAt?.Ticks}"));
        if (!force && fp == _fingerprint) return;
        _fingerprint = fp;
        var stats = _stats = QuizStatsResult.Compute(inputs, PraiseFrom);
        bool hide = _hide.IsChecked == true;
        bool live = sessions.Any(s => s.StoppedAt is null);
        var first = sessions.FirstOrDefault();
        var classNames = sessions.Select(s => s.ClassName).Where(c => c is { Length: > 0 }).Distinct().ToList();
        _title = first?.Args.Title ?? "Kỳ thi";
        _subtitle = string.Join(" • ", new[]
        {
            classNames.Count == 0 ? null : classNames.Count == 1 ? "Lớp " + classNames[0] : $"{classNames.Count} lớp",
            first is null ? null : $"{first.StartedAt.ToLocalTime():dd/MM/yyyy}",
            $"{sessions.Count} ca",
            $"Đã nộp {stats.Submitted}/{stats.Total}",
        }.Where(x => x is not null));

        _board.Children.Clear();
        // ── tiêu đề ──
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        if (live)
        {
            var badge = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26)), CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 3, 10, 3),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "● ĐANG THI", Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, FontSize = 12 },
            };
            DockPanel.SetDock(badge, Dock.Right);
            head.Children.Add(badge);
        }
        var titles = new StackPanel();
        titles.Children.Add(new TextBlock { Text = "Bảng thành tích", FontSize = 26, FontWeight = FontWeights.Bold });
        titles.Children.Add(Secondary(_title + "  •  " + _subtitle, 14));
        head.Children.Add(titles);
        _board.Children.Add(head);

        // ── bục 3 hạng đầu ──
        _board.Children.Add(Podium(stats.Ranking, hide));

        // ── chỉ số ──
        var tiles = new UniformGrid { Columns = 8, Margin = new Thickness(0, 16, 0, 0) };
        string F(double? v) => v is { } x ? x.ToString("0.##") : "—";
        tiles.Children.Add(Tile("Đã nộp", $"{stats.Submitted}/{stats.Total}", "#2563EB"));
        tiles.Children.Add(Tile("Trung bình", F(stats.Average), "#16A34A"));
        tiles.Children.Add(Tile("Trung vị", F(stats.Median), "#0D9488"));
        tiles.Children.Add(Tile("TG trung bình", stats.AverageTime is { } t ? $"{(int)t.TotalMinutes}′{t.Seconds:00}″" : "—", "#4F46E5"));
        tiles.Children.Add(Tile("Cao nhất", hide ? "•••" : F(stats.Highest), "#7C3AED"));
        tiles.Children.Add(Tile("Thấp nhất", hide ? "•••" : F(stats.Lowest), "#64748B"));
        tiles.Children.Add(Tile("Đạt (≥ 5)", stats.Submitted == 0 ? "—" : $"{stats.PassRate:0%}", "#D97706"));
        tiles.Children.Add(Tile("Giỏi (≥ 8)", stats.Submitted == 0 ? "—" : $"{stats.GoodRate:0%}", "#DB2777"));
        _board.Children.Add(tiles);

        // ── phổ điểm + xếp loại ──
        var charts = new Grid { Margin = new Thickness(0, 16, 0, 0) };
        charts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        charts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        charts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        var hist = Card("Phổ điểm", Histogram(stats.Histogram));
        var grades = Card("Xếp loại", Grades(stats));
        Grid.SetColumn(grades, 2);
        charts.Children.Add(hist);
        charts.Children.Add(grades);
        _board.Children.Add(charts);

        // ── bảng xếp hạng ──
        string show = (_show.SelectedItem as Choice)?.Key ?? "all";
        var rows = show switch
        {
            "top10" => stats.Ranking.Where(r => r.Rank <= 10),
            "praise" => stats.Ranking.Where(r => r.Praised),
            "weak" => stats.Ranking.Where(r => r.Score10 < 5),
            _ => stats.Ranking.AsEnumerable(),
        };
        _board.Children.Add(Card($"Bảng xếp hạng chi tiết ({rows.Count()} HS)", RankTable(rows.ToList(), hide, classNames.Count > 1)));
        if (stats.Total > stats.Submitted)
            _board.Children.Add(Secondary($"{stats.Total - stats.Submitted} HS chưa nộp / chưa thi không có trong bảng xếp hạng. " +
                                          "Cùng điểm: làm nhanh hơn xếp trên; cùng điểm và thời gian thì đồng hạng.", 12));
    }

    // ═══════════════ Các khối ═══════════════

    private static Brush Hex(string hex) => (Brush)new BrushConverter().ConvertFromString(hex)!;

    private TextBlock Secondary(string text, double size)
    {
        var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        return t;
    }

    private Border Card(string title, UIElement body)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 10) });
        panel.Children.Add(body);
        var card = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(16), Margin = new Thickness(0, 0, 0, 12), Child = panel, BorderThickness = new Thickness(1) };
        card.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        return card;
    }

    private Border Tile(string label, string value, string color)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = value, FontSize = 24, FontWeight = FontWeights.Bold, Foreground = Hex(color) });
        panel.Children.Add(Secondary(label, 12));
        var b = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 8, 0), Child = panel,
            BorderThickness = new Thickness(0, 0, 0, 3), BorderBrush = Hex(color),
        };
        b.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        return b;
    }

    private FrameworkElement Podium(IReadOnlyList<RankRow> ranking, bool hide)
    {
        var grid = new Grid { Height = 230, HorizontalAlignment = HorizontalAlignment.Center, Width = 660 };
        for (int i = 0; i < 3; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        // thứ tự đặt: hạng 2 – hạng 1 – hạng 3; HS cùng hạng xếp theo thứ tự trong bảng
        var places = new[] { (1, 0, 90.0, "#94A3B8", "🥈"), (0, 1, 130.0, "#D97706", "🏆"), (2, 2, 60.0, "#B45309", "🥉") };
        foreach (var (index, column, height, color, medal) in places)
        {
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8, 0, 8, 0) };
            var who = index < ranking.Count && ranking[index].Score10 >= 5 ? ranking[index] : null;
            stack.Children.Add(new TextBlock { Text = medal, FontSize = 30, HorizontalAlignment = HorizontalAlignment.Center });
            stack.Children.Add(new TextBlock
            {
                Text = who?.Name ?? "—", FontSize = 16, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center,
            });
            if (who is not null)
            {
                var sub = Secondary((who.ClassName is { Length: > 0 } c ? c + " · " : "") + (hide ? "" : $"{who.Score10:0.##} điểm") +
                                    (who.Time is { } t ? $" · {(int)t.TotalMinutes}′{t.Seconds:00}″" : ""), 12);
                sub.TextAlignment = TextAlignment.Center;
                sub.HorizontalAlignment = HorizontalAlignment.Center;
                stack.Children.Add(sub);
            }
            stack.Children.Add(new Border
            {
                Height = height, Margin = new Thickness(0, 6, 0, 0), CornerRadius = new CornerRadius(6, 6, 0, 0), Background = Hex(color),
                Child = new TextBlock
                {
                    Text = (who?.Rank ?? index + 1).ToString(), Foreground = Brushes.White, FontSize = 30, FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            });
            Grid.SetColumn(stack, column);
            grid.Children.Add(stack);
        }
        return grid;
    }

    private FrameworkElement Histogram(int[] hist)
    {
        int max = Math.Max(1, hist.Max());
        var grid = new UniformGrid { Columns = 10, Height = 170 };
        for (int i = 0; i < 10; i++)
        {
            var col = new DockPanel { Margin = new Thickness(3, 0, 3, 0) };
            var label = Secondary($"{i}–{i + 1}", 11);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            DockPanel.SetDock(label, Dock.Bottom);
            col.Children.Add(label);
            var bar = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
            bar.Children.Add(new TextBlock { Text = hist[i] > 0 ? hist[i].ToString() : "", HorizontalAlignment = HorizontalAlignment.Center, FontSize = 12 });
            bar.Children.Add(new Rectangle
            {
                Height = Math.Max(hist[i] > 0 ? 4 : 1, 120.0 * hist[i] / max), RadiusX = 3, RadiusY = 3,
                Fill = Hex(i < 5 ? "#F87171" : i < 8 ? "#60A5FA" : "#34D399"),
            });
            col.Children.Add(bar);
            grid.Children.Add(col);
        }
        return grid;
    }

    private FrameworkElement Grades(QuizStatsResult stats)
    {
        var panel = new StackPanel();
        string[] colors = ["#7C3AED", "#16A34A", "#2563EB", "#D97706", "#DC2626"];
        int total = Math.Max(1, stats.Submitted);
        for (int i = 0; i < ScoreGrades.All.Length; i++)
        {
            string g = ScoreGrades.All[i];
            int n = stats.Grades.GetValueOrDefault(g);
            var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
            row.Children.Add(new TextBlock { Text = $"{g} ({ScoreGrades.Range(g)})", VerticalAlignment = VerticalAlignment.Center });
            var track = new Grid { Height = 14, VerticalAlignment = VerticalAlignment.Center };
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(n, GridUnitType.Star) });
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(total - n, GridUnitType.Star) });
            var back = new Border { CornerRadius = new CornerRadius(7) };
            back.SetResourceReference(Border.BackgroundProperty, "ControlFillColorSecondaryBrush");
            Grid.SetColumnSpan(back, 2);
            track.Children.Add(back);
            if (n > 0) track.Children.Add(new Border { CornerRadius = new CornerRadius(7), Background = Hex(colors[i]) });
            Grid.SetColumn(track, 1);
            row.Children.Add(track);
            var count = new TextBlock { Text = stats.Submitted == 0 ? "0" : $"{n} ({(double)n / total:0%})", HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(count, 2);
            row.Children.Add(count);
            panel.Children.Add(row);
        }
        return panel;
    }

    private FrameworkElement RankTable(List<RankRow> rows, bool hide, bool showClass)
    {
        var grid = new DataGrid
        {
            ItemsSource = rows.Select(r => new
            {
                r.Rank, r.Name, Class = r.ClassName ?? "", Score = hide ? "•••" : r.Score10.ToString("0.##"), Grade = hide ? "" : r.Grade,
                Time = r.Time is { } t ? $"{(int)t.TotalMinutes}′{t.Seconds:00}″" : "", r.Title, Session = r.Session is { } s ? $"Ca {s}" : "",
            }).ToList(),
            AutoGenerateColumns = false, IsReadOnly = true, HeadersVisibility = DataGridHeadersVisibility.Column, CanUserAddRows = false,
            EnableRowVirtualization = false, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, FontSize = 14,
        };
        System.Windows.Automation.AutomationProperties.SetName(grid, "Bảng xếp hạng");
        void Col(string header, string path, double width) =>
            grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new Binding(path), Width = width > 0 ? width : new DataGridLength(1, DataGridLengthUnitType.Star) });
        Col("Hạng", "Rank", 60);
        Col("Họ và tên", "Name", 0);
        if (showClass) Col("Lớp", "Class", 90);
        Col("Điểm", "Score", 70);
        Col("Kết quả", "Grade", 110);
        Col("Thời gian", "Time", 90);
        Col("Danh hiệu", "Title", 150);
        Col("Ca", "Session", 60);
        // không cuộn riêng: cả bảng nằm trong khung cuộn của cửa sổ (để lưu ảnh / in trọn bảng)
        grid.PreviewMouseWheel += (s, e) =>
        {
            e.Handled = true;
            ((UIElement)((FrameworkElement)s!).Parent).RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
        };
        return grid;
    }

    // ═══════════════ Thao tác ═══════════════

    private void ToggleFullScreen()
    {
        _fullScreen = !_fullScreen;
        _bar.Visibility = _toolbar.Visibility = _fullScreen ? Visibility.Collapsed : Visibility.Visible;
        WindowStyle = _fullScreen ? WindowStyle.None : WindowStyle.SingleBorderWindow;
        WindowState = _fullScreen ? WindowState.Maximized : WindowState.Normal;
        Topmost = _fullScreen;
        _board.LayoutTransform = _fullScreen ? new ScaleTransform(1.15, 1.15) : Transform.Identity;
    }

    private async void Publish_Click(object sender, RoutedEventArgs e)
    {
        var sessions = ScopeRuns().SelectMany(_book.SessionsOf).Where(s => s.Results.Values.Any(r => r.Final)).ToList();
        int submitted = sessions.Sum(s => s.Results.Values.Count(r => r.Final));
        if (submitted == 0) { FluentMessageBox.Show(this, "Chưa có bài nộp.", Title, MessageBoxButton.OK, MessageBoxImage.Information); return; }
        if (!FluentMessageBox.Confirm(this, "Công bố điểm",
                $"Gửi điểm tới máy của {submitted} HS đã nộp ({sessions.Count} ca)? Máy đã tắt hoặc HS đã rời ca trước sẽ không nhận được.",
                "Gửi điểm", enterConfirms: false)) return;
        int ok = 0;
        foreach (var s in sessions) ok += await _host.PublishQuizAsync(s, ReviewModes.Score);
        FluentMessageBox.Show(this, $"Đã gửi điểm tới {ok}/{submitted} máy.", "Công bố điểm", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private string FileBase => AssignmentLimits.SafeFolderName("Xep hang - " + _title, "xep-hang") + $" {DateTime.Now:yyyyMMdd}";

    /// <summary>Chụp cả bảng (kể cả phần phải cuộn) thành ảnh.</summary>
    private BitmapSource Snapshot(double scale)
    {
        _board.UpdateLayout();
        double w = Math.Max(1, _board.ActualWidth + 48), h = Math.Max(1, _board.ActualHeight + 40);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var back = (TryFindResource("ApplicationBackgroundBrush") as Brush) ?? Brushes.White;
            if (back is SolidColorBrush { Color.A: < 255 }) back = Brushes.White;
            dc.DrawRectangle(back, null, new Rect(0, 0, w, h));
            dc.DrawRectangle(new VisualBrush(_board) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null,
                new Rect(24, 16, _board.ActualWidth, _board.ActualHeight));
        }
        var bmp = new RenderTargetBitmap((int)(w * scale), (int)(h * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }

    private void Png_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "Ảnh PNG (*.png)|*.png", FileName = FileBase + ".png" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(Snapshot(2)));
            using var stream = File.Create(dialog.FileName);
            encoder.Save(stream);
        }
        catch (IOException ex) { FluentMessageBox.Show(this, "Không lưu được ảnh: " + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void Excel_Click(object sender, RoutedEventArgs e)
    {
        if (_stats is null) return;
        var dialog = new SaveFileDialog { Filter = "Excel (*.xlsx)|*.xlsx", FileName = FileBase + ".xlsx" };
        if (dialog.ShowDialog(this) != true) return;
        try { QLPM.Reports.QuizExcel.ExportRanking(dialog.FileName, _title, _subtitle, _stats); }
        catch (IOException ex) { FluentMessageBox.Show(this, "Không ghi được file (đang mở trong Excel?): " + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    /// <summary>In: chụp bảng rồi chia theo chiều dọc thành nhiều trang khổ giấy đã chọn.</summary>
    private void Print_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new PrintDialog();
        if (dialog.ShowDialog() != true) return;
        var image = Snapshot(2);
        double margin = 36, pageW = dialog.PrintableAreaWidth, pageH = dialog.PrintableAreaHeight;
        double contentW = pageW - 2 * margin, contentH = pageH - 2 * margin;
        double scale = contentW / (image.PixelWidth / 2.0);
        int sliceH = (int)Math.Floor(contentH / scale * 2);
        var doc = new FixedDocument();
        doc.DocumentPaginator.PageSize = new Size(pageW, pageH);
        for (int y = 0; y < image.PixelHeight; y += sliceH)
        {
            int h = Math.Min(sliceH, image.PixelHeight - y);
            var slice = new CroppedBitmap(image, new Int32Rect(0, y, image.PixelWidth, h));
            var page = new FixedPage { Width = pageW, Height = pageH };
            var img = new Image { Source = slice, Width = contentW, Height = h / 2.0 * scale };
            FixedPage.SetLeft(img, margin);
            FixedPage.SetTop(img, margin);
            page.Children.Add(img);
            doc.Pages.Add(new PageContent { Child = page });
        }
        dialog.PrintDocument(doc.DocumentPaginator, "Xếp hạng - " + _title);
    }
}
