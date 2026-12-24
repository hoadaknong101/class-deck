using QLPM.Ui;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using QLPM.Console.Common;
using QLPM.Console.Features.Ai;
using QLPM.Core.Ai;
using QLPM.Core.Classroom;
using QLPM.Reports;

namespace QLPM.Console.Features.Exams;

/// <summary>Khung chung của các hộp thoại công cụ đề (thanh tiêu đề Fluent, nội dung, hàng nút dưới).</summary>
public abstract class ExamToolWindow : Wpf.Ui.Controls.FluentWindow
{
    protected readonly StackPanel Buttons = new() { Orientation = Orientation.Horizontal };
    protected readonly TextBlock Status = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };

    protected ExamToolWindow(string title, double width, double height)
    {
        Title = title;
        Width = width;
        Height = height;
        MinWidth = Math.Min(width, 620);
        MinHeight = Math.Min(height, 420);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontSize = 15;
        ExtendsContentIntoTitleBar = true;
        WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.Mica;
        WindowCornerPreference = Wpf.Ui.Controls.WindowCornerPreference.Round;
    }

    /// <summary>Gắn nội dung; <paramref name="body"/> nằm giữa thanh tiêu đề và hàng nút.</summary>
    protected void Compose(UIElement body)
    {
        var bar = new Wpf.Ui.Controls.TitleBar { Title = Title };
        DockPanel.SetDock(bar, Dock.Top);
        var footer = new DockPanel { Margin = new Thickness(20, 10, 20, 14) };
        DockPanel.SetDock(footer, Dock.Bottom);
        DockPanel.SetDock(Buttons, Dock.Right);
        footer.Children.Add(Buttons);
        footer.Children.Add(Status);
        var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(20, 4, 20, 0) };
        var root = new DockPanel();
        root.Children.Add(bar);
        root.Children.Add(footer);
        root.Children.Add(scroll);
        Content = root;
    }

    protected Wpf.Ui.Controls.Button AddPrimary(string text, Wpf.Ui.Controls.SymbolRegular icon, Action click)
    {
        var b = new Wpf.Ui.Controls.Button
        {
            Content = text, Style = (Style)System.Windows.Application.Current.FindResource("PrimaryButton"), Margin = new Thickness(0, 0, 8, 0),
            Icon = new Wpf.Ui.Controls.SymbolIcon(icon),
        };
        b.Click += (_, _) => click();
        Buttons.Children.Add(b);
        return b;
    }

    protected void AddClose(string text = "Đóng")
    {
        var close = new Button { Content = text, IsCancel = true };
        close.SetResourceReference(StyleProperty, "DialogButton");
        Buttons.Children.Add(close);
    }

    protected static TextBlock Label(string text, double top = 14) => new() { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, top, 0, 6) };

    protected static TextBlock Hint(string text)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        t.SetResourceReference(StyleProperty, "HintText");
        return t;
    }

    /// <summary>Thẻ có viền (cùng kiểu SettingsCard của Console).</summary>
    protected static Border Card(UIElement child, double top = 10)
    {
        var b = new Border { Child = child, Margin = new Thickness(0, top, 0, 0) };
        b.SetResourceReference(StyleProperty, "SettingsCard");
        return b;
    }

    protected static int? ReadInt(TextBox box, int min, int max) =>
        int.TryParse(box.Text.Trim(), out int v) && v >= min && v <= max ? v : null;

    protected void Warn(string text) => FluentMessageBox.Show(this, text, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
}

/// <summary>
/// Trộn đề thành nhiều mã đề: đảo câu trong từng PHẦN, đảo phương án (trừ câu tắt đảo), xuất mỗi mã một file Word
/// (kèm bản có đáp án nếu chọn) và một bảng đáp án tất cả các mã.
/// </summary>
public sealed class ExamCodesWindow : ExamToolWindow
{
    private readonly ExamPaper _paper;
    private readonly TextBox _count = new() { Text = "4", Width = 90, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBox _first = new() { Text = "101", Width = 90, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly CheckBox _questions = new() { Content = "Đảo thứ tự câu (trong từng PHẦN)", IsChecked = true };
    private readonly CheckBox _choices = new() { Content = "Đảo thứ tự phương án A B C D (câu đã tắt \"Đảo phương án\" giữ nguyên)", IsChecked = true };
    private readonly CheckBox _withKey = new() { Content = "Xuất thêm bản có đáp án (tô đỏ) cho từng mã", IsChecked = false };
    private readonly TextBox _folder = new() { IsReadOnly = true };
    private readonly DataGrid _preview = new()
    {
        AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, HeadersVisibility = DataGridHeadersVisibility.Column,
        MaxHeight = 260, Margin = new Thickness(0, 6, 0, 0),
    };

    public ExamCodesWindow(ExamPaper paper) : base("Trộn đề thành nhiều mã đề", 860, 760)
    {
        _paper = paper;
        _folder.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "QLPM", "Ma de", ExamLibrary.SafeFileName(paper.Title));

        var body = new StackPanel();
        body.Children.Add(Hint($"Đề \"{paper.Title}\" · {paper.Questions.Count} câu. Mỗi mã đề là một bản trộn khác nhau, đáp án tự đổi theo. " +
                               "Cùng mã đề thì lần nào trộn cũng ra giống nhau, in lại được."));

        var numbers = new Grid();
        numbers.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        numbers.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        numbers.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var c1 = new StackPanel();
        c1.Children.Add(Label($"Số mã đề (1–{ExamVariants.MaxCodes})", 0));
        c1.Children.Add(_count);
        System.Windows.Automation.AutomationProperties.SetName(_count, "Số mã đề");
        var c2 = new StackPanel();
        c2.Children.Add(Label("Mã đề đầu tiên", 0));
        c2.Children.Add(_first);
        System.Windows.Automation.AutomationProperties.SetName(_first, "Mã đề đầu tiên");
        Grid.SetColumn(c2, 2);
        numbers.Children.Add(c1);
        numbers.Children.Add(c2);
        var options = new StackPanel();
        options.Children.Add(numbers);
        _questions.Margin = new Thickness(0, 14, 0, 4);
        options.Children.Add(_questions);
        options.Children.Add(_choices);
        _withKey.Margin = new Thickness(0, 4, 0, 0);
        options.Children.Add(_withKey);
        body.Children.Add(Card(options));

        var folderRow = new DockPanel();
        var pick = new Wpf.Ui.Controls.Button { Content = "Chọn thư mục…", Margin = new Thickness(8, 0, 0, 0), Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Folder24) };
        pick.Click += (_, _) =>
        {
            var dialog = new OpenFolderDialog { Title = "Thư mục lưu các mã đề" };
            if (dialog.ShowDialog(this) == true) _folder.Text = dialog.FolderName;
        };
        DockPanel.SetDock(pick, Dock.Right);
        folderRow.Children.Add(pick);
        folderRow.Children.Add(_folder);
        System.Windows.Automation.AutomationProperties.SetName(_folder, "Thư mục lưu");
        var folderPanel = new StackPanel();
        folderPanel.Children.Add(Label("Lưu vào thư mục", 0));
        folderPanel.Children.Add(folderRow);
        body.Children.Add(Card(folderPanel));

        _preview.Columns.Add(new DataGridTextColumn { Header = "Mã đề", Binding = new System.Windows.Data.Binding("Code"), Width = DataGridLength.Auto, MinWidth = 80 });
        _preview.Columns.Add(new DataGridTextColumn
        {
            Header = "Đáp án (theo thứ tự câu)", Binding = new System.Windows.Data.Binding("Keys"), Width = new DataGridLength(1, DataGridLengthUnitType.Star),
            ElementStyle = (Style)System.Windows.Application.Current.FindResource("TrimCell"),
        });
        var previewPanel = new StackPanel();
        previewPanel.Children.Add(Label("Xem trước đáp án các mã", 0));
        previewPanel.Children.Add(_preview);
        System.Windows.Automation.AutomationProperties.SetName(_preview, "Xem trước đáp án các mã");
        body.Children.Add(Card(previewPanel));

        _count.TextChanged += (_, _) => UpdatePreview();
        _first.TextChanged += (_, _) => UpdatePreview();
        _questions.Click += (_, _) => UpdatePreview();
        _choices.Click += (_, _) => UpdatePreview();

        AddPrimary("Tạo các mã đề", Wpf.Ui.Controls.SymbolRegular.DocumentCopy24, Create);
        AddClose();
        Compose(body);
        UpdatePreview();
    }

    private List<ExamVariants.Variant>? Variants()
    {
        if (ReadInt(_count, 1, ExamVariants.MaxCodes) is not { } count || ReadInt(_first, 1, 99_000) is not { } first) return null;
        return ExamVariants.Make(_paper, count, first, _questions.IsChecked == true, _choices.IsChecked == true);
    }

    private void UpdatePreview()
    {
        var variants = Variants();
        _preview.ItemsSource = variants?.Select(v => new { v.Code, Keys = string.Join(" ", v.Paper.Questions.Select((q, i) => $"{i + 1}.{ExamWord.KeyText(q, i + 1)}")) }).ToList();
        Status.Text = variants is null ? $"Số mã đề phải từ 1 đến {ExamVariants.MaxCodes}, mã đề là số." : "";
    }

    private void Create()
    {
        if (Variants() is not { } variants) { UpdatePreview(); return; }
        string folder = _folder.Text;
        string name = ExamLibrary.SafeFileName(_paper.Title);
        try
        {
            Directory.CreateDirectory(folder);
            foreach (var v in variants)
            {
                ExamWord.Export(Path.Combine(folder, $"{name} - Ma {v.Code}.docx"), v.Paper, markAnswers: false, code: v.Code);
                if (_withKey.IsChecked == true)
                    ExamWord.Export(Path.Combine(folder, $"{name} - Ma {v.Code} (dap an).docx"), v.Paper, markAnswers: true, keyTable: true, code: v.Code);
            }
            ExamWord.ExportKeyTable(Path.Combine(folder, $"{name} - Bang dap an cac ma de.docx"), _paper.Title, variants.Select(v => (v.Code, v.Paper)).ToList());
            Status.Text = $"Đã tạo {variants.Count} mã đề và bảng đáp án trong thư mục đã chọn.";
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            Warn("Không ghi được file (file có đang mở trong Word không?): " + ex.Message);
        }
    }
}

/// <summary>
/// Tạo đề ngẫu nhiên từ các câu trong thư viện: chọn môn, khối, chuyên đề, rồi điền số câu cho từng dạng × mức độ
/// (bên cạnh mỗi ô là số câu đang có). Đề tạo xong mở trong trình soạn để GV xem lại rồi mới lưu.
/// </summary>
public sealed class RandomExamWindow : ExamToolWindow
{
    private static readonly string[] Kinds = [.. ExamQuestionKinds.All];
    private static readonly string?[] LevelCodes = [.. ExamQuestion.Levels.Select(l => (string?)l.Code), null];

    private readonly IReadOnlyList<ExamPaper> _papers;
    private readonly TextBox _title = new() { MaxLength = 150 };
    private readonly ComboBox _subject = new() { IsEditable = true, MinWidth = 200 };
    private readonly ComboBox _grade = new() { IsEditable = true, MinWidth = 120 };
    private readonly TextBox _duration = new() { Text = "45", Width = 90, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly ListBox _topics = new()
    {
        SelectionMode = SelectionMode.Multiple, MaxHeight = 140, BorderThickness = new Thickness(0),
        ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(WrapPanel))),
    };
    private readonly TextBox[,] _cells = new TextBox[Kinds.Length, 5];
    private readonly TextBlock[,] _have = new TextBlock[Kinds.Length, 5];
    private readonly TextBlock _total = new() { FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 0) };
    private List<ExamQuestion> _pool = [];

    /// <summary>Đề vừa tạo (chưa lưu).</summary>
    public ExamPaper? Result { get; private set; }
    public List<string> Warnings { get; } = [];

    public RandomExamWindow(IReadOnlyList<ExamPaper> papers, string? subject, string? grade) : base("Tạo đề ngẫu nhiên từ thư viện", 900, 800)
    {
        _papers = papers;
        var cmp = StringComparer.CurrentCultureIgnoreCase;
        foreach (var s in papers.Select(p => p.Subject).Where(s => s.Length > 0).Distinct(cmp).Order(cmp)) _subject.Items.Add(s);
        foreach (var g in papers.Select(p => p.Grade).Where(s => s.Length > 0).Distinct(cmp).Order(cmp)) _grade.Items.Add(g);
        _subject.Text = subject ?? (_subject.Items.Count > 0 ? (string)_subject.Items[0] : "");
        _grade.Text = grade ?? "";

        var body = new StackPanel();
        body.Children.Add(Hint("Câu hỏi được bốc ngẫu nhiên từ các đề trong thư viện khớp môn/khối/chuyên đề đã chọn (câu trùng nhau chỉ tính một lần). " +
                               "Để trống khối hoặc không chọn chuyên đề nào = lấy tất cả."));

        var info = new Grid();
        for (int i = 0; i < 4; i++) info.ColumnDefinitions.Add(new ColumnDefinition { Width = i == 0 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        void Add(int col, string label, FrameworkElement box)
        {
            var p = new StackPanel { Margin = new Thickness(col == 0 ? 0 : 16, 0, 0, 0) };
            p.Children.Add(Label(label, 0));
            p.Children.Add(box);
            System.Windows.Automation.AutomationProperties.SetName(box, label);
            Grid.SetColumn(p, col);
            info.Children.Add(p);
        }
        Add(0, "Tên đề", _title);
        Add(1, "Môn", _subject);
        Add(2, "Khối", _grade);
        Add(3, "Thời gian (phút)", _duration);
        var top = new StackPanel();
        top.Children.Add(info);
        top.Children.Add(Label("Chuyên đề (bấm để chọn, chọn được nhiều; không chọn = tất cả)"));
        top.Children.Add(_topics);
        System.Windows.Automation.AutomationProperties.SetName(_topics, "Chuyên đề");
        body.Children.Add(Card(top));

        var matrix = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        matrix.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        for (int c = 0; c < 5; c++) matrix.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r <= Kinds.Length; r++) matrix.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        string[] heads = [.. ExamQuestion.Levels.Select(l => l.Name), "Mức bất kỳ"];
        for (int c = 0; c < 5; c++)
        {
            var h = new TextBlock { Text = heads[c], FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) };
            Grid.SetColumn(h, c + 1);
            matrix.Children.Add(h);
        }
        for (int r = 0; r < Kinds.Length; r++)
        {
            var name = new TextBlock { Text = ExamQuestionKinds.Label(Kinds[r]), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(name, r + 1);
            matrix.Children.Add(name);
            for (int c = 0; c < 5; c++)
            {
                var box = new TextBox { Text = "0", Width = 64, HorizontalContentAlignment = HorizontalAlignment.Center };
                System.Windows.Automation.AutomationProperties.SetName(box, $"Số câu {ExamQuestionKinds.Label(Kinds[r])}, {heads[c]}");
                box.TextChanged += (_, _) => UpdateTotal();
                box.GotKeyboardFocus += (_, _) => box.SelectAll();
                var have = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Opacity = 0.7 };
                var cell = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 8, 4) };
                cell.Children.Add(box);
                cell.Children.Add(have);
                Grid.SetRow(cell, r + 1);
                Grid.SetColumn(cell, c + 1);
                matrix.Children.Add(cell);
                _cells[r, c] = box;
                _have[r, c] = have;
            }
        }
        var mid = new StackPanel();
        mid.Children.Add(Label("Số câu cần lấy", 0));
        mid.Children.Add(Hint("Số nhỏ bên cạnh mỗi ô là số câu đang có trong thư viện. Ô \"Mức bất kỳ\" lấy từ các câu còn lại, kể cả câu chưa ghi mức độ."));
        mid.Children.Add(matrix);
        mid.Children.Add(_total);
        body.Children.Add(Card(mid));

        _subject.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => RefreshPool()));
        _grade.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => RefreshPool()));
        _subject.SelectionChanged += (_, _) => Dispatcher.BeginInvoke(RefreshPool);
        _grade.SelectionChanged += (_, _) => Dispatcher.BeginInvoke(RefreshPool);
        _topics.SelectionChanged += (_, _) => RefreshCounts();

        AddPrimary("Tạo đề", Wpf.Ui.Controls.SymbolRegular.Sparkle24, Create);
        AddClose("Hủy");
        Compose(body);
        RefreshPool();
    }

    private ExamVariants.Filter CurrentFilter(bool withTopics) =>
        new(_subject.Text.Trim(), _grade.Text.Trim(), withTopics ? _topics.SelectedItems.Cast<string>().ToList() : null);

    private void RefreshPool()
    {
        var all = ExamVariants.Pool(_papers, CurrentFilter(false));
        var cmp = StringComparer.CurrentCultureIgnoreCase;
        var selected = _topics.SelectedItems.Cast<string>().ToHashSet(cmp);
        _topics.Items.Clear();
        foreach (var t in all.Select(q => q.Topic).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(cmp).Order(cmp))
        {
            _topics.Items.Add(t!);
            if (selected.Contains(t!)) _topics.SelectedItems.Add(t!);
        }
        if (_title.Text.Length == 0 || _title.Tag is true)
        {
            _title.Text = $"Đề ngẫu nhiên {_subject.Text.Trim()} {(_grade.Text.Trim() is { Length: > 0 } g ? "– Khối " + g : "")}".Trim();
            _title.Tag = true;
        }
        RefreshCounts();
    }

    private void RefreshCounts()
    {
        _pool = ExamVariants.Pool(_papers, CurrentFilter(true));
        for (int r = 0; r < Kinds.Length; r++)
            for (int c = 0; c < 5; c++)
                _have[r, c].Text = "/ " + ExamVariants.Available(_pool, Kinds[r], LevelCodes[c]);
        UpdateTotal();
    }

    private List<ExamVariants.Slot> Slots()
    {
        var slots = new List<ExamVariants.Slot>();
        for (int r = 0; r < Kinds.Length; r++)
            for (int c = 0; c < 5; c++)
                if (ReadInt(_cells[r, c], 0, ExamPaper.MaxQuestions) is { } n && n > 0) slots.Add(new(Kinds[r], LevelCodes[c], n));
        return slots;
    }

    private void UpdateTotal()
    {
        var slots = Slots();
        int count = slots.Sum(s => s.Count);
        double points = slots.Sum(s => s.Count * ExamQuestion.DefaultPoints(s.Kind));
        for (int r = 0; r < Kinds.Length; r++)
            for (int c = 0; c < 5; c++)
            {
                bool over = (ReadInt(_cells[r, c], 0, ExamPaper.MaxQuestions) ?? 0) > ExamVariants.Available(_pool, Kinds[r], LevelCodes[c]);
                _have[r, c].SetResourceReference(TextBlock.ForegroundProperty, over ? "SystemFillColorCriticalBrush" : "TextFillColorPrimaryBrush");
                _have[r, c].Opacity = over ? 1 : 0.7;
                _have[r, c].ToolTip = over ? "Thư viện không đủ câu cho ô này" : null;
            }
        _total.Text = count == 0 ? $"Thư viện có {_pool.Count} câu khớp bộ lọc. Điền số câu cần lấy." :
            $"Tổng: {count} câu · {ExamText.FormatPoints(points)} điểm (điểm mặc định từng dạng; sửa được trong trình soạn)";
    }

    private void Create()
    {
        var slots = Slots();
        int count = slots.Sum(s => s.Count);
        if (count == 0) { Warn("Chưa điền số câu cần lấy."); return; }
        if (count > ExamPaper.MaxQuestions) { Warn($"Một đề tối đa {ExamPaper.MaxQuestions} câu."); return; }
        var template = new ExamPaper
        {
            Title = string.IsNullOrWhiteSpace(_title.Text) ? "Đề ngẫu nhiên" : _title.Text.Trim(),
            Subject = _subject.Text.Trim(), Grade = _grade.Text.Trim(), DurationMinutes = ReadInt(_duration, 1, 300) ?? 45,
        };
        var result = ExamVariants.Random(_pool, slots, template, Environment.TickCount);
        if (result.Paper.Questions.Count == 0) { Warn("Thư viện không có câu nào khớp yêu cầu."); return; }
        if (result.Shortages.Count > 0 &&
            !FluentMessageBox.Confirm(this, Title,
                "Thư viện không đủ câu:\n\n" + string.Join("\n", result.Shortages) + $"\n\nVẫn tạo đề với {result.Paper.Questions.Count} câu?",
                $"Tạo đề {result.Paper.Questions.Count} câu")) return;
        Warnings.AddRange(result.Shortages.Select(s => "Thiếu câu – " + s));
        Result = result.Paper;
        DialogResult = true;
    }
}

/// <summary>
/// Tạo đề từ ảnh chụp đề giấy bằng AI đã cấu hình trong Cài đặt. Trước khi gửi, nói rõ ảnh sẽ được gửi tới đâu
/// (Bedrock = máy chủ AWS bên ngoài; Ollama = xử lý trên máy này). Kết quả mở trong trình soạn để GV kiểm tra từng câu.
/// </summary>
public sealed class AiExamWindow : ExamToolWindow
{
    public const int MaxImages = 5, MaxImageBytes = 2 * 1024 * 1024;

    private readonly AiService _ai;
    private readonly Action? _openSettings;
    private readonly List<byte[]> _images = [];
    private readonly WrapPanel _thumbs = new();
    private readonly TextBlock _privacy = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Border _privacyCard;
    private readonly ComboBox _subject = new() { IsEditable = true, MinWidth = 200 };
    private readonly ComboBox _grade = new() { IsEditable = true, MinWidth = 120 };
    private readonly Wpf.Ui.Controls.Button _send;
    private readonly Wpf.Ui.Controls.ProgressRing _ring = new() { IsIndeterminate = true, Width = 22, Height = 22, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 10, 0) };
    private CancellationTokenSource? _cts;

    public ExamPaper? Result { get; private set; }
    public List<string> Warnings { get; } = [];

    public AiExamWindow(AiService ai, IEnumerable<string> subjects, IEnumerable<string> grades, string? subject, string? grade, Action? openSettings)
        : base("Tạo đề từ ảnh bằng AI", 900, 760)
    {
        _ai = ai;
        _openSettings = openSettings;
        foreach (var s in subjects) _subject.Items.Add(s);
        foreach (var g in grades) _grade.Items.Add(g);
        _subject.Text = subject ?? "";
        _grade.Text = grade ?? "";

        var body = new StackPanel();
        var privacy = new DockPanel();
        var icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.ShieldError24) { FontSize = 22, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(icon, Dock.Left);
        privacy.Children.Add(icon);
        if (openSettings is not null)
        {
            var settings = new Wpf.Ui.Controls.Button { Content = "Cài đặt AI…", Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
            settings.Click += (_, _) => { _openSettings?.Invoke(); Close(); };
            DockPanel.SetDock(settings, Dock.Right);
            privacy.Children.Add(settings);
        }
        privacy.Children.Add(_privacy);
        _privacyCard = Card(privacy, 0);
        body.Children.Add(_privacyCard);

        var pics = new StackPanel();
        var picButtons = new StackPanel { Orientation = Orientation.Horizontal };
        var add = new Wpf.Ui.Controls.Button { Content = "Chọn ảnh…", Margin = new Thickness(0, 0, 8, 0), Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Image24) };
        add.Click += (_, _) => PickImages();
        var paste = new Wpf.Ui.Controls.Button { Content = "Dán ảnh (Ctrl+V)", Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.ClipboardPaste24) };
        paste.Click += (_, _) => PasteImage();
        picButtons.Children.Add(add);
        picButtons.Children.Add(paste);
        pics.Children.Add(Label($"Ảnh đề (tối đa {MaxImages} ảnh, mỗi ảnh tự thu nhỏ còn ≤ 2 MB)", 0));
        pics.Children.Add(picButtons);
        _thumbs.Margin = new Thickness(0, 10, 0, 0);
        pics.Children.Add(_thumbs);
        body.Children.Add(Card(pics));

        var info = new StackPanel { Orientation = Orientation.Horizontal };
        var s1 = new StackPanel();
        s1.Children.Add(Label("Môn", 0));
        s1.Children.Add(_subject);
        var s2 = new StackPanel { Margin = new Thickness(16, 0, 0, 0) };
        s2.Children.Add(Label("Khối", 0));
        s2.Children.Add(_grade);
        info.Children.Add(s1);
        info.Children.Add(s2);
        var infoPanel = new StackPanel();
        infoPanel.Children.Add(info);
        infoPanel.Children.Add(new Border { Height = 10 });
        infoPanel.Children.Add(Hint("AI có thể đọc sai chữ, công thức hoặc đáp án. Đề tạo ra mở trong trình soạn để anh/chị kiểm tra từng câu trước khi lưu. " +
                                    "Chỉ gửi ảnh đề thi, không gửi ảnh có thông tin cá nhân của học sinh."));
        body.Children.Add(Card(infoPanel));

        Buttons.Children.Add(_ring);
        _send = AddPrimary("Gửi ảnh cho AI nhận dạng", Wpf.Ui.Controls.SymbolRegular.Send24, () => _ = SendAsync());
        AddClose("Hủy");
        Compose(body);

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && e.OriginalSource is not TextBox) { PasteImage(); e.Handled = true; }
        };
        Closed += (_, _) => _cts?.Cancel();
        UpdateState();
    }

    /// <summary>Câu báo trước khi gửi: ảnh đi đâu.</summary>
    public static string Disclosure(string provider, string describe) => provider switch
    {
        AiProviders.Bedrock => $"Ảnh đề sẽ được GỬI RA NGOÀI tới máy chủ AI của Amazon Bedrock (AWS) theo cấu hình trong Cài đặt ({describe}) để nhận dạng chữ. " +
                               "Bấm \"Gửi ảnh cho AI nhận dạng\" nghĩa là anh/chị đồng ý gửi các ảnh dưới đây.",
        AiProviders.Ollama => $"Ảnh đề được xử lý bởi Ollama chạy trên chính máy này ({describe}): ảnh không rời máy. Mô hình cần đọc được ảnh (vd. qwen2.5vl, llava).",
        _ => "Chưa bật AI. Vào Cài đặt → AI, chọn Ollama hoặc Amazon Bedrock và mô hình đọc được ảnh, rồi quay lại đây.",
    };

    private void UpdateState()
    {
        var provider = _ai.Enabled ? _ai.Current.Provider : AiProviders.None;
        _privacy.Text = Disclosure(provider, _ai.Describe());
        _privacy.FontWeight = provider == AiProviders.Bedrock ? FontWeights.SemiBold : FontWeights.Normal;
        _send.Allow(_ai.Enabled && _images.Count > 0 && _cts is null, !_ai.Enabled ? "Bật Trợ lý AI trong Cài đặt trước." : _cts is not null ? "Đang nhận dạng." : "Thêm ảnh đề trước.");
        _thumbs.Children.Clear();
        for (int i = 0; i < _images.Count; i++)
        {
            int index = i;
            var image = new Image { Source = ExamImages.ToSource(_images[i], 240), Height = 140, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
            var remove = new Wpf.Ui.Controls.Button
            {
                Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Dismiss24), Padding = new Thickness(4), HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top, ToolTip = "Bỏ ảnh này", Margin = new Thickness(4),
            };
            remove.Click += (_, _) => { _images.RemoveAt(index); UpdateState(); };
            var cell = new Grid { Margin = new Thickness(0, 0, 10, 10) };
            cell.Children.Add(new Border { Child = image, BorderThickness = new Thickness(1), Padding = new Thickness(4), CornerRadius = new CornerRadius(6), BorderBrush = Brushes.Gray });
            cell.Children.Add(remove);
            var caption = new TextBlock { Text = $"Ảnh {i + 1} · {ExamImages.SizeText(_images[i].Length)}", FontSize = 12, Opacity = 0.7, HorizontalAlignment = HorizontalAlignment.Center };
            var stack = new StackPanel();
            stack.Children.Add(cell);
            stack.Children.Add(caption);
            _thumbs.Children.Add(stack);
        }
        if (_images.Count == 0) _thumbs.Children.Add(Hint("Chưa có ảnh. Chụp đề rõ nét, đủ sáng, mỗi ảnh một trang."));
    }

    private void AddImage(byte[] bytes)
    {
        if (_images.Count >= MaxImages) { Warn($"Tối đa {MaxImages} ảnh mỗi lần."); return; }
        byte[]? image = ExamImages.Normalize(bytes);
        if (image is { Length: > MaxImageBytes }) image = ExamImages.Shrink(image, MaxImageBytes);
        if (image is null || image.Length > MaxImageBytes) { Warn("Không đọc được ảnh hoặc ảnh quá lớn."); return; }
        _images.Add(image);
        UpdateState();
    }

    private void PickImages()
    {
        var dialog = new OpenFileDialog { Filter = "Ảnh|*.png;*.jpg;*.jpeg;*.bmp;*.gif", Multiselect = true, Title = "Chọn ảnh đề" };
        if (dialog.ShowDialog(this) != true) return;
        foreach (var f in dialog.FileNames.Take(MaxImages))
        {
            try
            {
                if (new FileInfo(f).Length > 40 * 1024 * 1024) { Warn($"{Path.GetFileName(f)}: file quá lớn."); continue; }
                AddImage(File.ReadAllBytes(f));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Warn(ex.Message); }
        }
    }

    private void PasteImage()
    {
        try
        {
            if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } source && ExamImages.Encode(source) is { } png) AddImage(png);
            else Warn("Bộ nhớ tạm không có ảnh.");
        }
        catch (System.Runtime.InteropServices.COMException) { Warn("Không đọc được bộ nhớ tạm, thử lại."); }
    }

    private async Task SendAsync()
    {
        if (!_ai.Enabled || _images.Count == 0) return;
        if (_ai.Current.Provider == AiProviders.Bedrock &&
            !FluentMessageBox.Confirm(this, Title, $"Gửi {_images.Count} ảnh đề tới Amazon Bedrock (AWS) để nhận dạng?", "Gửi ảnh", enterConfirms: false))
            return;
        _cts = new CancellationTokenSource();
        _ring.Visibility = Visibility.Visible;
        Status.Text = "AI đang đọc đề… (có thể mất một đến vài phút)";
        UpdateState();
        try
        {
            var (client, model) = _ai.CreateReady();
            var attachments = _images.Select((b, i) => new AiAttachment($"de-{i + 1}{(b[0] == 0x89 ? ".png" : ".jpg")}", b)).ToList();
            var reply = await client.CompleteAsync(new AiRequest(model, ExamAi.Prompt, [ChatMessage.User("Chép lại đề trong ảnh theo đúng định dạng đã nêu.", attachments)], MaxTokens: 8000, Temperature: 0),
                _cts.Token);
            Finish(reply);
        }
        catch (AiException ex) { Status.Text = ""; Warn(ex.Message); }
        catch (OperationCanceledException) { Status.Text = "Đã hủy."; }
        catch (System.Net.Http.HttpRequestException ex) { Status.Text = ""; Warn("Không kết nối được tới AI: " + ex.Message); }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            _ring.Visibility = Visibility.Collapsed;
            if (IsLoaded) UpdateState();
        }
    }

    private void Finish(AiReply reply)
    {
        var (questions, errors) = ExamAi.ParseReply(reply.Text);
        if (questions.Count == 0)
        {
            Status.Text = "";
            Warn("AI không trả về câu hỏi nào đọc được. Thử ảnh rõ hơn hoặc mô hình khác đọc được ảnh.\n\nAI trả lời:\n" +
                 (reply.Text.Length > 600 ? reply.Text[..600] + "…" : reply.Text));
            return;
        }
        foreach (var q in questions) if (Math.Abs(q.Points) < 0.0001) q.Points = ExamQuestion.DefaultPoints(q.Kind);
        Warnings.Add("Đề do AI đọc từ ảnh: kiểm tra lại nội dung, công thức và đáp án từng câu trước khi lưu.");
        if (reply.Truncated) Warnings.Add("Câu trả lời của AI bị cắt do quá dài: có thể thiếu các câu cuối.");
        int missing = questions.Count(q => ExamText.CheckQuestion(q, requireAnswer: true) is not null);
        if (missing > 0) Warnings.Add($"{missing} câu chưa có đáp án: chọn đáp án trong trình soạn (hoặc dán chuỗi đáp án).");
        Warnings.AddRange(errors.Take(10));
        Result = new ExamPaper
        {
            Title = $"Đề từ ảnh {DateTime.Now:dd/MM/yyyy HH:mm}", Subject = _subject.Text.Trim(), Grade = _grade.Text.Trim(), DurationMinutes = 45, Questions = questions,
        };
        DialogResult = true;
    }
}
