using QLPM.Ui;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using QLPM.Console.Common;
using QLPM.Core.Classroom;

namespace QLPM.Console.Features.Exams;

/// <summary>
/// Soạn / sửa một đề. Biểu mẫu: danh sách câu bên trái (thêm theo dạng, lên/xuống, nhân bản, xóa, chọn nhiều), câu đang chọn bên phải
/// (dạng câu, mức độ, chuyên đề, phần, điểm, đảo phương án, nội dung + ảnh, phương án / ý Đúng-Sai / đáp án ngắn, lời giải).
/// Sửa được áp dụng ngay vào đề đang soạn; bấm Lưu mới ghi vào thư viện. Chế độ Văn bản giữ cách gõ cả đề như trước.
/// </summary>
public partial class ExamEditorWindow : Wpf.Ui.Controls.FluentWindow
{
    private static readonly string[] DefaultParts =
        ["PHẦN I. Câu trắc nghiệm nhiều phương án lựa chọn", "PHẦN II. Câu trắc nghiệm đúng sai", "PHẦN III. Câu trắc nghiệm trả lời ngắn"];

    private readonly ExamLibrary _library;
    private readonly ExamPaper _paper;
    private readonly IReadOnlyList<string> _subjects, _grades;
    private readonly ObservableCollection<QuestionItem> _items = [];
    private readonly DispatcherTimer _parseTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private QuestionItem? _current;
    private TextBox? _lastBox;
    private bool _loading, _switching;

    public ExamEditorWindow(ExamLibrary library, ExamPaper paper, IEnumerable<string> subjects, IEnumerable<string> grades, IReadOnlyList<string>? importWarnings = null)
    {
        InitializeComponent();
        _library = library;
        _paper = paper;
        _subjects = subjects.Concat(["Tin học", "Công nghệ"]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        _grades = grades.ToList();
        Title = paper.FilePath is null ? "Soạn đề mới" : $"Sửa đề – {paper.Title}";
        TitleBox.Text = paper.Title;
        foreach (var s in _subjects) SubjectBox.Items.Add(s);
        SubjectBox.Text = paper.Subject;
        foreach (var g in _grades) GradeBox.Items.Add(g);
        GradeBox.Text = paper.Grade;
        DurationBox.Text = paper.DurationMinutes.ToString(CultureInfo.InvariantCulture);
        foreach (var mode in new[] { TrueFalseScoring.Ladder, TrueFalseScoring.Even })
            ScoringBox.Items.Add(new ComboBoxItem { Content = TrueFalseScoring.Label(mode), Tag = mode });
        ScoringBox.SelectedIndex = paper.TrueFalseScoring == TrueFalseScoring.Even ? 1 : 0;

        foreach (var k in ExamQuestionKinds.All)
            KindBox.Items.Add(new ComboBoxItem { Content = ExamQuestionKinds.Label(k), Tag = k });
        LevelBox.Items.Add(new ComboBoxItem { Content = "(không ghi)", Tag = null });
        foreach (var (code, name) in ExamQuestion.Levels) LevelBox.Items.Add(new ComboBoxItem { Content = name, Tag = code });

        foreach (var q in paper.Questions) _items.Add(new QuestionItem(q.Clone()));
        QuestionList.ItemsSource = _items;
        Renumber();
        RefreshLists();
        _parseTimer.Tick += (_, _) => { _parseTimer.Stop(); ShowTextErrors(); };
        if (_items.Count > 0) QuestionList.SelectedIndex = 0;
        else ShowCurrent();
        UpdateSummary();
        if (importWarnings is { Count: > 0 })
            StatusText.Text = $"Khi nhập có {importWarnings.Count} lưu ý: " + string.Join(" · ", importWarnings.Take(3)) + (importWarnings.Count > 3 ? " …" : "");
        else StatusText.Text = "Sửa trong biểu mẫu được áp dụng ngay vào đề đang soạn; bấm Lưu vào thư viện để ghi lại.";
        Loaded += (_, _) => (string.IsNullOrWhiteSpace(TitleBox.Text) ? (UIElement)TitleBox : QuestionList).Focus();
        // ô chữ vừa soạn trong biểu mẫu câu: nơi chèn công thức
        AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, e) =>
        {
            if (e.NewFocus is TextBox box && IsInForm(box)) _lastBox = box;
        }));
    }

    /// <summary>Đề đã lưu (null nếu Đóng mà không lưu).</summary>
    public ExamPaper? Saved { get; private set; }

    private IEnumerable<ExamQuestion> Questions => _items.Select(i => i.Q);

    // ───────────── Danh sách câu ─────────────

    /// <summary>Một dòng ở danh sách câu (bọc câu đang soạn).</summary>
    public sealed class QuestionItem(ExamQuestion q) : INotifyPropertyChanged
    {
        private static readonly Brush Ok = Frozen(0x15, 0x80, 0x3D), Missing = Frozen(0xB4, 0x53, 0x09), Bad = Frozen(0xDC, 0x26, 0x26);
        private static Brush Frozen(byte r, byte g, byte b) { var br = new SolidColorBrush(Color.FromRgb(r, g, b)); br.Freeze(); return br; }

        public ExamQuestion Q { get; } = q;
        public int Number { get; set; }
        public bool ShowPart { get; set; }
        public string Head => $"Câu {Number:00}.";
        public string Snippet => Q.Text.Length == 0 ? "(chưa có nội dung)" : Q.Text.ReplaceLineEndings(" ");
        public string? Part => Q.Part;
        public Visibility PartVisibility => ShowPart && !string.IsNullOrWhiteSpace(Q.Part) ? Visibility.Visible : Visibility.Collapsed;
        public string Detail => string.Join(" · ", new[]
        {
            ExamQuestionKinds.Label(Q.Kind), ExamText.FormatPoints(Q.Points) + " đ",
            ExamQuestion.Levels.FirstOrDefault(l => l.Code == Q.Level).Name ?? Q.Level, Q.Topic, Q.Image is null ? null : "có ảnh",
        }.Where(s => !string.IsNullOrWhiteSpace(s)));
        public string? Error => ExamText.CheckQuestion(Q, requireAnswer: true) ?? MathError;
        /// <summary>Công thức không vẽ được (sai cú pháp LaTeX).</summary>
        private string? MathError => (QLPM.Maths.MathText.TextError(Q.Text) ?? Q.Choices.Concat(Q.Options).Select(QLPM.Maths.MathText.TextError).FirstOrDefault(e => e is not null)
                                      ?? QLPM.Maths.MathText.TextError(Q.Explanation)) is { } e ? "có " + e + "." : null;
        public bool MissingAnswer => ExamText.CheckQuestion(Q, requireAnswer: false) is null && MathError is null && ExamText.CheckQuestion(Q, requireAnswer: true) is not null;
        public string Badge => Error is null ? Shorten(Q.Kind switch
        {
            ExamQuestionKinds.TrueFalse => string.Concat(Enumerable.Range(0, Q.Choices.Count).Select(i => Q.Correct.Contains(i) ? "Đ" : "S")),
            ExamQuestionKinds.ShortAnswer => Q.Answer ?? "",
            ExamQuestionKinds.Choice or ExamQuestionKinds.Multi => string.Concat(Q.Correct.Select(i => (char)('A' + i))),
            _ => ExamQuestionKinds.Short(Q.Kind) + " ✓",
        }) : MissingAnswer ? "Thiếu đáp án" : "Cần sửa";
        public Brush BadgeBrush => Error is null ? Ok : MissingAnswer ? Missing : Bad;

        private static string Shorten(string s)
        {
            return s.Length > 14 ? s[..13] + "…" : s;
        }

        public void Raise() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private void Renumber()
    {
        string? part = null;
        for (int i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            it.Number = i + 1;
            it.ShowPart = i == 0 || !string.Equals(it.Q.Part, part, StringComparison.Ordinal);
            part = it.Q.Part;
            it.Raise();
        }
        ListCount.Text = $"{_items.Count} câu";
        int sel = QuestionList.SelectedItems.Count;
        UpButton.IsEnabled = DownButton.IsEnabled = CopyButton.IsEnabled = RemoveButton.IsEnabled = sel > 0;
    }

    /// <summary>Gợi ý phần / chuyên đề theo những gì đề đang có.</summary>
    private void RefreshLists()
    {
        void Fill(ComboBox box, IEnumerable<string?> values)
        {
            string text = box.Text;
            bool was = _loading;
            _loading = true;
            box.Items.Clear();
            foreach (var v in values.Where(v => !string.IsNullOrWhiteSpace(v)).Distinct(StringComparer.CurrentCultureIgnoreCase)) box.Items.Add(v!);
            box.Text = text;
            _loading = was;
        }
        Fill(PartBox, Questions.Select(q => q.Part).Concat(DefaultParts));
        Fill(TopicBox, Questions.Select(q => q.Topic));
    }

    private void QuestionList_Changed(object sender, SelectionChangedEventArgs e)
    {
        CommitCombos();
        _current = QuestionList.SelectedItems.Count == 1 ? QuestionList.SelectedItem as QuestionItem
                 : QuestionList.SelectedItems.Count > 1 ? QuestionList.SelectedItems[^1] as QuestionItem : null;
        ShowCurrent();
        Renumber();
    }

    private List<int> SelectedIndices() =>
        QuestionList.SelectedItems.OfType<QuestionItem>().Select(i => _items.IndexOf(i)).Where(i => i >= 0).Order().ToList();

    private void Select(IEnumerable<QuestionItem> items)
    {
        QuestionList.SelectedItems.Clear();
        foreach (var it in items) QuestionList.SelectedItems.Add(it);
        if (QuestionList.SelectedItems.Count > 0) QuestionList.ScrollIntoView(QuestionList.SelectedItems[^1]);
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        string kind = (sender as FrameworkElement)?.Tag as string ?? ExamQuestionKinds.Choice;
        var q = NewQuestion(kind);
        int at = SelectedIndices() is { Count: > 0 } sel ? sel[^1] + 1 : _items.Count;
        q.Part = at > 0 ? _items[at - 1].Q.Part : null;
        var item = new QuestionItem(q);
        _items.Insert(at, item);
        Select([item]);
        RefreshLists();
        UpdateSummary();
        Dispatcher.BeginInvoke(() => QuestionText.Focus(), DispatcherPriority.Input);
    }

    private void AddOther_Click(object sender, RoutedEventArgs e)
    {
        if (AddOtherButton.ContextMenu is not { } menu) return;
        menu.PlacementTarget = AddOtherButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        menu.IsOpen = true;
    }

    private static ExamQuestion NewQuestion(string kind)
    {
        var q = new ExamQuestion { Kind = kind, Points = ExamQuestion.DefaultPoints(kind) };
        SetupKind(q);
        return q;
    }

    /// <summary>Dòng trống mặc định khi tạo câu / đổi dạng câu.</summary>
    private static void SetupKind(ExamQuestion q)
    {
        switch (q.Kind)
        {
            case ExamQuestionKinds.ShortAnswer or ExamQuestionKinds.Fill:
                q.Choices = [];
                q.Options = [];
                break;
            case ExamQuestionKinds.Match:
                while (q.Choices.Count < 3) q.Choices.Add("");
                q.Options = q.Choices.Select(_ => "").ToList();
                q.Correct = Enumerable.Range(0, q.Choices.Count).ToList();
                break;
            case ExamQuestionKinds.Group:
                while (q.Choices.Count < 4) q.Choices.Add("");
                q.Options = ["", ""];
                q.Correct = [];
                break;
            default:
                while (q.Choices.Count < (q.Kind == ExamQuestionKinds.Order ? 3 : 4)) q.Choices.Add("");
                q.Options = [];
                break;
        }
    }

    private void Up_Click(object sender, RoutedEventArgs e) => Move(-1);
    private void Down_Click(object sender, RoutedEventArgs e) => Move(1);

    private void Move(int dir)
    {
        var sel = SelectedIndices();
        if (sel.Count == 0) return;
        var picked = sel.Select(i => _items[i]).ToList();
        if (dir < 0 ? sel[0] == 0 : sel[^1] == _items.Count - 1) return;
        foreach (int i in dir < 0 ? sel : Enumerable.Reverse(sel)) _items.Move(i, i + dir);
        Select(picked);
        Renumber();
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        var sel = SelectedIndices();
        if (sel.Count == 0) return;
        var copies = sel.Select(i => new QuestionItem(_items[i].Q.Clone())).ToList();
        int at = sel[^1] + 1;
        foreach (var c in copies) _items.Insert(at++, c);
        Select(copies);
        UpdateSummary();
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        var sel = SelectedIndices();
        if (sel.Count == 0) return;
        if (sel.Count > 1 && !FluentMessageBox.Confirm(this, "Soạn đề", $"Xóa {sel.Count} câu đang chọn?", "Xóa", FluentMessageBox.Kind.Danger))
            return;
        int next = sel[0];
        foreach (int i in Enumerable.Reverse(sel)) _items.RemoveAt(i);
        if (_items.Count > 0) Select([_items[Math.Min(next, _items.Count - 1)]]);
        else { _current = null; ShowCurrent(); }
        Renumber();
        RefreshLists();
        UpdateSummary();
    }

    // ───────────── Câu đang sửa ─────────────

    private void ShowCurrent()
    {
        bool has = _current is not null;
        QuestionForm.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        NoQuestionText.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
        if (_current is null) return;
        var q = _current.Q;
        _loading = true;
        try
        {
            QuestionHead.Text = QuestionList.SelectedItems.Count > 1 ? $"{QuestionList.SelectedItems.Count} câu đang chọn – sửa câu {_current.Number}" : $"Câu {_current.Number}";
            KindBox.SelectedItem = KindBox.Items.OfType<ComboBoxItem>().First(i => (string)i.Tag == q.Kind);
            LevelBox.SelectedItem = LevelBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (i.Tag as string) == q.Level) ?? LevelBox.Items[0];
            PointsBox.Text = ExamText.FormatPoints(q.Points);
            ShuffleBox.IsChecked = q.Shuffle;
            ShuffleBox.IsEnabled = ExamQuestionKinds.IsChoiceLike(q.Kind);
            PartBox.Text = q.Part ?? "";
            TopicBox.Text = q.Topic ?? "";
            QuestionText.Text = q.Text;
            ExplanationBox.Text = q.Explanation ?? "";
            ShowImage();
            BuildOptions();
        }
        finally { _loading = false; }
        ShowError();
        ShowMath();
    }

    private void ShowImage()
    {
        var q = _current?.Q;
        var src = ExamImages.ToSource(q?.Image);
        ImageView.Source = src;
        ImageFrame.Visibility = src is null ? Visibility.Collapsed : Visibility.Visible;
        RemoveImageButton.IsEnabled = q?.Image is not null;
        ImageInfo.Text = src is null ? "" : $"{src.PixelWidth} × {src.PixelHeight} px · {ExamImages.SizeText(q!.Image!.Length)}";
    }

    private void ShowError()
    {
        string? error = _current?.Error;
        QuestionError.Text = error is null ? "" : "Câu này " + error;
    }

    /// <summary>Phương án (nhiều lựa chọn), ý Đúng/Sai, hoặc ô đáp án (trả lời ngắn) của câu đang sửa.</summary>
    private void BuildOptions()
    {
        OptionsPanel.Children.Clear();
        if (_current is null) return;
        var q = _current.Q;
        switch (q.Kind)
        {
            case ExamQuestionKinds.ShortAnswer:
            {
                OptionsHint.Text = "Đáp án đúng (nhiều đáp án chấp nhận được thì cách nhau bằng dấu ;)";
                OptionTools.Visibility = Visibility.Collapsed;
                var box = new Wpf.Ui.Controls.TextBox { Text = q.Answer ?? "", MaxLength = 200, PlaceholderText = "Ví dụ: 2048 hoặc HTTPS;https" };
                System.Windows.Automation.AutomationProperties.SetName(box, "Đáp án trả lời ngắn");
                box.TextChanged += (_, _) => { if (!_loading) { q.Answer = box.Text.Trim().Length == 0 ? null : box.Text.Trim(); Changed(); } };
                OptionsPanel.Children.Add(box);
                break;
            }
            case ExamQuestionKinds.Fill:
                BuildFill(q);
                break;
            case ExamQuestionKinds.Order:
                BuildOrder(q);
                break;
            case ExamQuestionKinds.Match:
            case ExamQuestionKinds.Group:
                BuildMapping(q);
                break;
            case ExamQuestionKinds.Multi:
                OptionsHint.Text = "Đánh dấu TẤT CẢ các đáp án đúng (học sinh phải chọn đủ và đúng mới được điểm)";
                OptionTools.Visibility = Visibility.Visible;
                AddOptionButton.Content = "Thêm phương án";
                AddOptionButton.IsEnabled = q.Choices.Count < ExamPaper.MaxChoices;
                MultiBox.Visibility = Visibility.Collapsed;
                for (int i = 0; i < q.Choices.Count; i++) OptionsPanel.Children.Add(ChoiceRow(q, i, true));
                break;
            case ExamQuestionKinds.TrueFalse:
            {
                OptionsHint.Text = "Ghi từng ý a), b), c)… và chọn Đúng hoặc Sai cho mỗi ý";
                OptionTools.Visibility = Visibility.Visible;
                AddOptionButton.Content = "Thêm ý";
                AddOptionButton.IsEnabled = q.Choices.Count < ExamPaper.MaxChoices;
                MultiBox.Visibility = Visibility.Collapsed;
                for (int i = 0; i < q.Choices.Count; i++) OptionsPanel.Children.Add(StatementRow(q, i));
                break;
            }
            default:
            {
                bool multi = q.Correct.Count > 1 || MultiBox.IsChecked == true && _multiFor == q;
                OptionsHint.Text = multi ? "Đánh dấu các đáp án đúng và nhập nội dung từng phương án" : "Chọn một đáp án đúng (bấm nút tròn) và nhập nội dung từng phương án";
                OptionTools.Visibility = Visibility.Visible;
                AddOptionButton.Content = "Thêm phương án";
                AddOptionButton.IsEnabled = q.Choices.Count < ExamPaper.MaxChoices;
                MultiBox.Visibility = Visibility.Visible;
                MultiBox.IsChecked = multi;
                for (int i = 0; i < q.Choices.Count; i++) OptionsPanel.Children.Add(ChoiceRow(q, i, multi));
                break;
            }
        }
    }

    private ExamQuestion? _multiFor;

    // ───────────── Dạng câu mới: điền khuyết, sắp xếp, nối cột, phân loại ─────────────

    private Wpf.Ui.Controls.Button SmallAction(string text, Wpf.Ui.Controls.SymbolRegular icon, Action click, bool enabled = true)
    {
        var b = new Wpf.Ui.Controls.Button
        {
            Content = text, Icon = new Wpf.Ui.Controls.SymbolIcon(icon), Margin = new Thickness(0, 4, 8, 4), Padding = new Thickness(10, 5, 10, 5), IsEnabled = enabled,
        };
        b.Click += (_, _) => click();
        return b;
    }

    private Wpf.Ui.Controls.TextBox ListText(List<string> list, int i, string name, string placeholder)
    {
        var box = new Wpf.Ui.Controls.TextBox { Text = list[i], MaxLength = 500, TextWrapping = TextWrapping.Wrap, PlaceholderText = placeholder };
        System.Windows.Automation.AutomationProperties.SetName(box, name);
        box.TextChanged += (_, _) => { if (!_loading && i < list.Count) { list[i] = box.Text; Changed(); } };
        return box;
    }

    private UIElement RemoveRowButton(bool enabled, string what, Action remove)
    {
        var button = new Wpf.Ui.Controls.Button
        {
            Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Dismiss24), Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(8, 6, 8, 6),
            ToolTip = "Bỏ " + what, IsEnabled = enabled, Appearance = Wpf.Ui.Controls.ControlAppearance.Transparent,
        };
        button.Click += (_, _) => { remove(); BuildOptions(); Changed(); };
        return button;
    }

    private static TextBlock SectionTitle(string text) => new() { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 6) };

    /// <summary>Điền khuyết: chỗ trống viết trong nội dung câu là [[đáp án]]; nút "Chèn chỗ trống" bọc chữ đang chọn.</summary>
    private void BuildFill(ExamQuestion q)
    {
        OptionsHint.Text = "Viết chỗ trống ngay trong nội dung câu dạng [[đáp án]] – vd. \"Thủ đô của Việt Nam là [[Hà Nội]]\". Nhiều đáp án chấp nhận: [[2,5;2.5]]";
        OptionTools.Visibility = Visibility.Collapsed;
        OptionsPanel.Children.Add(SmallAction("Chèn chỗ trống vào nội dung", Wpf.Ui.Controls.SymbolRegular.TextboxAlignBottom24, () =>
        {
            int at = QuestionText.SelectionStart, len = QuestionText.SelectionLength;
            string sel = QuestionText.SelectedText.Trim();
            string blank = "[[" + (sel.Length > 0 ? sel : "đáp án") + "]]";
            QuestionText.Text = QuestionText.Text[..at] + blank + QuestionText.Text[(at + len)..];
            QuestionText.Focus();
            QuestionText.Select(at + 2, blank.Length - 4);
        }));
        var blanks = ExamText.Blanks(q.Text);
        if (blanks.Count == 0)
        {
            OptionsPanel.Children.Add(new TextBlock { Text = "Chưa có chỗ trống nào. Bôi đen chữ cần ẩn trong nội dung rồi bấm nút trên.", Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
            return;
        }
        for (int i = 0; i < blanks.Count; i++)
        {
            var blank = new TextBlock
            {
                Text = $"Chỗ trống {i + 1}:  {blanks[i].Replace(";", "  hoặc  ")}", Margin = new Thickness(0, 3, 0, 3),
                FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
            };
            blank.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorSuccessBrush");
            OptionsPanel.Children.Add(blank);
        }
    }

    /// <summary>Sắp xếp: nhập các mục theo đúng thứ tự (có nút lên / xuống); máy HS nhận thứ tự xáo trộn.</summary>
    private void BuildOrder(ExamQuestion q)
    {
        OptionsHint.Text = "Nhập các mục theo ĐÚNG thứ tự từ trên xuống. Khi thi, máy học sinh nhận các mục đã xáo trộn và phải sắp lại.";
        OptionTools.Visibility = Visibility.Collapsed;
        for (int i = 0; i < q.Choices.Count; i++)
        {
            int at = i;
            var grid = OptionGrid(out var first);
            first.Width = new GridLength(40);
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(new TextBlock { Text = $"{i + 1}.", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            var text = ListText(q.Choices, i, $"Mục thứ {i + 1}", $"Mục thứ {i + 1}");
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            var moves = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 0, 0) };
            foreach (var (glyph, dir) in new[] { (Wpf.Ui.Controls.SymbolRegular.ArrowUp24, -1), (Wpf.Ui.Controls.SymbolRegular.ArrowDown24, 1) })
            {
                var b = new Wpf.Ui.Controls.Button
                {
                    Icon = new Wpf.Ui.Controls.SymbolIcon(glyph), Padding = new Thickness(8, 6, 8, 6), Appearance = Wpf.Ui.Controls.ControlAppearance.Transparent,
                    IsEnabled = at + dir >= 0 && at + dir < q.Choices.Count, ToolTip = dir < 0 ? "Lên" : "Xuống",
                };
                b.Click += (_, _) => { (q.Choices[at], q.Choices[at + dir]) = (q.Choices[at + dir], q.Choices[at]); BuildOptions(); Changed(); };
                moves.Children.Add(b);
            }
            Grid.SetColumn(moves, 2);
            grid.Children.Add(moves);
            var remove = RemoveRowButton(q.Choices.Count > 2, $"mục {i + 1}", () => q.Choices.RemoveAt(at));
            Grid.SetColumn(remove, 3);
            grid.Children.Add(remove);
            OptionsPanel.Children.Add(grid);
        }
        OptionsPanel.Children.Add(SmallAction("Thêm mục", Wpf.Ui.Controls.SymbolRegular.Add24, () => { q.Choices.Add(""); BuildOptions(); Changed(); },
            q.Choices.Count < ExamPaper.MaxChoices));
    }

    /// <summary>
    /// Nối cột: cột trái (mỗi dòng chọn dòng nối ở cột phải) và cột phải (có thể thừa dòng gây nhiễu).
    /// Phân loại: các nhóm, rồi các mục (mỗi mục chọn nhóm).
    /// </summary>
    private void BuildMapping(ExamQuestion q)
    {
        bool match = q.Kind == ExamQuestionKinds.Match;
        int maxItems = match ? ExamPaper.MaxChoices : ExamText.MaxGroupItems, maxOptions = match ? ExamPaper.MaxChoices : ExamText.MaxGroups;
        OptionsHint.Text = match
            ? "Nhập cột phải trước, rồi với mỗi dòng cột trái chọn dòng nối đúng. Cột phải có thể thừa dòng để gây nhiễu; máy HS nhận cột phải đã xáo."
            : "Nhập tên các nhóm, rồi nhập từng mục và chọn nhóm đúng của mục đó.";
        OptionTools.Visibility = Visibility.Collapsed;
        while (q.Correct.Count < q.Choices.Count) q.Correct.Add(-1);
        if (q.Correct.Count > q.Choices.Count) q.Correct = q.Correct.Take(q.Choices.Count).ToList();

        OptionsPanel.Children.Add(SectionTitle(match ? "Cột phải" : "Các nhóm"));
        for (int j = 0; j < q.Options.Count; j++)
        {
            int at = j;
            var grid = OptionGrid(out var first);
            first.Width = new GridLength(40);
            grid.Children.Add(new TextBlock { Text = match ? $"{(char)('a' + j)}." : $"{j + 1}.", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            var text = ListText(q.Options, j, match ? $"Cột phải dòng {(char)('a' + j)}" : $"Tên nhóm {j + 1}", match ? "Nội dung cột phải" : "Tên nhóm");
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            var remove = RemoveRowButton(q.Options.Count > 2, match ? $"dòng {(char)('a' + j)}" : $"nhóm {j + 1}", () =>
            {
                q.Options.RemoveAt(at);
                q.Correct = q.Correct.Select(c => c == at ? -1 : c > at ? c - 1 : c).ToList();
            });
            Grid.SetColumn(remove, 2);
            grid.Children.Add(remove);
            OptionsPanel.Children.Add(grid);
        }
        OptionsPanel.Children.Add(SmallAction(match ? "Thêm dòng cột phải" : "Thêm nhóm", Wpf.Ui.Controls.SymbolRegular.Add24,
            () => { q.Options.Add(""); BuildOptions(); Changed(); }, q.Options.Count < maxOptions));

        OptionsPanel.Children.Add(SectionTitle(match ? "Cột trái và dòng nối đúng" : "Các mục và nhóm đúng"));
        for (int i = 0; i < q.Choices.Count; i++)
        {
            int at = i;
            var grid = OptionGrid(out var first);
            first.Width = new GridLength(40);
            grid.ColumnDefinitions.Insert(2, new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(new TextBlock { Text = $"{i + 1}.", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            var text = ListText(q.Choices, i, match ? $"Cột trái dòng {i + 1}" : $"Mục {i + 1}", match ? "Nội dung cột trái" : "Mục cần phân loại");
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            var combo = new ComboBox { MinWidth = match ? 110 : 170, MaxWidth = 260, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            combo.Items.Add(new ComboBoxItem { Content = match ? "→ nối với…" : "→ nhóm…", Tag = -1 });
            for (int j = 0; j < q.Options.Count; j++)
                combo.Items.Add(new ComboBoxItem
                {
                    Content = match ? $"→ {(char)('a' + j)}. {Cut(q.Options[j])}" : $"→ {(q.Options[j].Trim().Length > 0 ? Cut(q.Options[j]) : $"Nhóm {j + 1}")}", Tag = j,
                });
            combo.SelectedIndex = q.Correct[i] >= 0 && q.Correct[i] < q.Options.Count ? q.Correct[i] + 1 : 0;
            combo.SelectionChanged += (_, _) =>
            {
                if (_loading || at >= q.Correct.Count) return;
                q.Correct[at] = (combo.SelectedItem as ComboBoxItem)?.Tag is int j ? j : -1;
                Changed();
            };
            System.Windows.Automation.AutomationProperties.SetName(combo, match ? $"Dòng nối của dòng {i + 1}" : $"Nhóm của mục {i + 1}");
            Grid.SetColumn(combo, 2);
            grid.Children.Add(combo);
            var remove = RemoveRowButton(q.Choices.Count > 2, match ? $"dòng {i + 1}" : $"mục {i + 1}", () => { q.Choices.RemoveAt(at); q.Correct.RemoveAt(at); });
            Grid.SetColumn(remove, 3);
            grid.Children.Add(remove);
            OptionsPanel.Children.Add(grid);
        }
        OptionsPanel.Children.Add(SmallAction(match ? "Thêm dòng cột trái" : "Thêm mục", Wpf.Ui.Controls.SymbolRegular.Add24,
            () => { q.Choices.Add(""); q.Correct.Add(-1); BuildOptions(); Changed(); }, q.Choices.Count < maxItems));
    }

    private static string Cut(string s) => s.Length > 24 ? s[..23] + "…" : s;

    private Grid OptionGrid(out ColumnDefinition first)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        first = new ColumnDefinition { Width = new GridLength(130) };
        grid.ColumnDefinitions.Add(first);
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        return grid;
    }

    private Wpf.Ui.Controls.TextBox OptionText(ExamQuestion q, int i, string name)
    {
        var box = new Wpf.Ui.Controls.TextBox { Text = q.Choices[i], MaxLength = 500, TextWrapping = TextWrapping.Wrap, AcceptsReturn = false };
        System.Windows.Automation.AutomationProperties.SetName(box, name);
        box.TextChanged += (_, _) => { if (!_loading && i < q.Choices.Count) { q.Choices[i] = box.Text; Changed(); } };
        Grid.SetColumn(box, 1);
        return box;
    }

    private UIElement RemoveOptionButton(ExamQuestion q, int i, string what)
    {
        var button = new Wpf.Ui.Controls.Button
        {
            Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Dismiss24), Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(8, 6, 8, 6),
            ToolTip = "Bỏ " + what, IsEnabled = q.Choices.Count > 2, Appearance = Wpf.Ui.Controls.ControlAppearance.Transparent,
        };
        button.Click += (_, _) =>
        {
            q.Choices.RemoveAt(i);
            q.Correct = q.Correct.Where(c => c != i).Select(c => c > i ? c - 1 : c).ToList();
            BuildOptions();
            Changed();
        };
        Grid.SetColumn(button, 2);
        return button;
    }

    private UIElement ChoiceRow(ExamQuestion q, int i, bool multi)
    {
        var grid = OptionGrid(out _);
        string letter = ((char)('A' + i)).ToString();
        System.Windows.Controls.Primitives.ToggleButton selector = multi ? new CheckBox() : new RadioButton { GroupName = "answer" + q.GetHashCode() };
        selector.Content = "Phương án " + letter;
        selector.IsChecked = q.Correct.Contains(i);
        selector.VerticalAlignment = VerticalAlignment.Center;
        selector.FontWeight = FontWeights.SemiBold;
        selector.MinWidth = 0;
        if (selector.IsChecked == true) selector.SetResourceReference(ForegroundProperty, "SystemFillColorSuccessBrush");
        selector.Click += (_, _) =>
        {
            if (multi)
                q.Correct = selector.IsChecked == true ? q.Correct.Append(i).Distinct().Order().ToList() : q.Correct.Where(c => c != i).ToList();
            else q.Correct = [i];
            BuildOptions();
            Changed();
        };
        grid.Children.Add(selector);
        grid.Children.Add(OptionText(q, i, "Nội dung phương án " + letter));
        grid.Children.Add(RemoveOptionButton(q, i, "phương án " + letter));
        return grid;
    }

    private UIElement StatementRow(ExamQuestion q, int i)
    {
        var grid = OptionGrid(out var first);
        first.Width = new GridLength(40);
        grid.ColumnDefinitions.Insert(2, new ColumnDefinition { Width = GridLength.Auto });
        string letter = ((char)('a' + i)).ToString();
        grid.Children.Add(new TextBlock { Text = letter + ")", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        grid.Children.Add(OptionText(q, i, $"Nội dung ý {letter}"));
        var pick = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        foreach (bool truth in new[] { true, false })
        {
            var r = new RadioButton
            {
                Content = truth ? "Đúng" : "Sai", GroupName = $"tf{q.GetHashCode()}_{i}", MinWidth = 0, Margin = new Thickness(0, 0, 10, 0),
                IsChecked = q.Correct.Contains(i) == truth, FontWeight = FontWeights.SemiBold,
            };
            if (r.IsChecked == true) r.SetResourceReference(ForegroundProperty, truth ? "SystemFillColorSuccessBrush" : "SystemFillColorCriticalBrush");
            r.Click += (_, _) =>
            {
                q.Correct = truth ? q.Correct.Append(i).Distinct().Order().ToList() : q.Correct.Where(c => c != i).ToList();
                BuildOptions();
                Changed();
            };
            pick.Children.Add(r);
        }
        Grid.SetColumn(pick, 2);
        grid.Children.Add(pick);
        var remove = RemoveOptionButton(q, i, "ý " + letter);
        Grid.SetColumn(remove, 3);
        grid.Children.Add(remove);
        return grid;
    }

    private void AddOption_Click(object sender, RoutedEventArgs e)
    {
        if (_current is not { } item || item.Q.Choices.Count >= ExamPaper.MaxChoices) return;
        item.Q.Choices.Add("");
        BuildOptions();
        Changed();
        if (OptionsPanel.Children.OfType<Grid>().LastOrDefault()?.Children.OfType<Wpf.Ui.Controls.TextBox>().FirstOrDefault() is { } box)
            Dispatcher.BeginInvoke(() => box.Focus(), DispatcherPriority.Input);
    }

    private void Multi_Click(object sender, RoutedEventArgs e)
    {
        if (_current is not { } item) return;
        _multiFor = MultiBox.IsChecked == true ? item.Q : null;
        if (MultiBox.IsChecked != true && item.Q.Correct.Count > 1) item.Q.Correct = [item.Q.Correct[0]];
        BuildOptions();
        Changed();
    }

    /// <summary>Câu đang sửa đã đổi: cập nhật dòng ở danh sách, dòng tổng, lỗi, xem trước công thức.</summary>
    private void Changed()
    {
        _current?.Raise();
        UpdateSummary();
        ShowError();
        ShowMath();
    }

    private bool IsInForm(DependencyObject d)
    {
        for (var x = d; x is not null; x = VisualTreeHelper.GetParent(x))
            if (ReferenceEquals(x, QuestionForm)) return true;
        return false;
    }

    /// <summary>Vẽ công thức của câu đang sửa (nội dung, phương án, lời giải) ngay dưới ô nội dung.</summary>
    private void ShowMath()
    {
        MathPreview.Children.Clear();
        var q = _current?.Q;
        if (q is null) { MathPreviewBox.Visibility = Visibility.Collapsed; return; }
        var lines = new List<string>();
        if (ExamMath.HasMath(q.Text)) lines.Add(q.Text);
        for (int i = 0; i < q.Choices.Count; i++)
            if (ExamMath.HasMath(q.Choices[i])) lines.Add((q.Kind == ExamQuestionKinds.TrueFalse ? $"{(char)('a' + i)}) " : $"{(char)('A' + i)}. ") + q.Choices[i]);
        if (ExamMath.HasMath(q.Explanation)) lines.Add("Lời giải: " + q.Explanation);
        if (ExamMath.HasMath(q.Answer)) lines.Add("Đáp án: " + q.Answer);
        foreach (var line in lines)
        {
            var block = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 16, Margin = new Thickness(0, 2, 0, 2) };
            QLPM.Maths.MathText.Fill(block, line);
            MathPreview.Children.Add(block);
        }
        MathPreviewBox.Visibility = lines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Formula_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        var target = _lastBox is not null && IsInForm(_lastBox) && _lastBox.IsEnabled ? _lastBox : QuestionText;
        string selected = target.SelectedText;
        var window = new FormulaWindow(selected.Contains('$') ? selected : null) { Owner = this };
        if (window.ShowDialog() != true || window.Result is not { } formula) return;
        int at = target.SelectionStart, length = target.SelectionLength;
        string text = target.Text;
        string before = text[..at], after = text[(at + length)..];
        string pad = before.Length > 0 && !char.IsWhiteSpace(before[^1]) ? " " : "";
        string tail = after.Length > 0 && !char.IsWhiteSpace(after[0]) ? " " : "";
        if (text.Length + pad.Length + formula.Length + tail.Length - length > target.MaxLength && target.MaxLength > 0) { Warn("Ô này không đủ chỗ cho công thức."); return; }
        target.Text = before + pad + formula + tail + after;
        target.CaretIndex = before.Length + pad.Length + formula.Length;
        target.Focus();
    }

    private void Field_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || _current is null) return;
        var q = _current.Q;
        bool blanksChanged = q.Kind == ExamQuestionKinds.Fill && !ExamText.Blanks(q.Text).SequenceEqual(ExamText.Blanks(QuestionText.Text));
        q.Text = QuestionText.Text;
        if (blanksChanged) BuildOptions();
        q.Explanation = ExplanationBox.Text.Trim().Length == 0 ? null : ExplanationBox.Text.Trim();
        q.Level = (LevelBox.SelectedItem as ComboBoxItem)?.Tag as string;
        if (TryPoints(PointsBox.Text, out double p)) q.Points = p;
        q.Shuffle = ShuffleBox.IsChecked == true;
        CommitCombos();
        Changed();
    }

    private void Field_Changed(object sender, TextChangedEventArgs e) => Field_Changed(sender, (RoutedEventArgs)e);
    private void Field_Changed(object sender, SelectionChangedEventArgs e) => Field_Changed(sender, (RoutedEventArgs)e);

    /// <summary>Phần / chuyên đề (ô gõ được) → câu đang sửa.</summary>
    private void CommitCombos()
    {
        if (_loading || _current is null) return;
        var q = _current.Q;
        string part = (PartBox.SelectedItem as string ?? PartBox.Text).Trim(), topic = (TopicBox.SelectedItem as string ?? TopicBox.Text).Trim();
        string? newPart = part.Length == 0 ? null : part.Length > 200 ? part[..200] : part;
        string? newTopic = topic.Length == 0 ? null : topic.Length > 100 ? topic[..100] : topic;
        if (newPart == q.Part && newTopic == q.Topic) return;
        bool partChanged = newPart != q.Part;
        q.Part = newPart;
        q.Topic = newTopic;
        if (partChanged) Renumber();
        _current.Raise();
    }

    private static bool TryPoints(string text, out double points) =>
        double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out points) && points is >= 0 and <= 100;

    private void Kind_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _current is null || (KindBox.SelectedItem as ComboBoxItem)?.Tag is not string kind || kind == _current.Q.Kind) return;
        var q = _current.Q;
        if (Math.Abs(q.Points - ExamQuestion.DefaultPoints(q.Kind)) < 0.0001) q.Points = ExamQuestion.DefaultPoints(kind);
        string old = q.Kind;
        q.Kind = kind;
        // nhiều lựa chọn ↔ nhiều đáp án đúng: giữ phương án và đáp án
        bool keep = ExamQuestionKinds.IsChoiceLike(old) && ExamQuestionKinds.IsChoiceLike(kind);
        if (!keep) q.Correct = [];
        else if (kind == ExamQuestionKinds.Choice && q.Correct.Count > 1) q.Correct = [q.Correct[0]];
        if (old is ExamQuestionKinds.Match or ExamQuestionKinds.Group || kind is ExamQuestionKinds.Match or ExamQuestionKinds.Group) q.Options = [];
        SetupKind(q);
        if (kind != ExamQuestionKinds.ShortAnswer) q.Answer = null;
        ShowCurrent();
        Changed();
    }

    // ───────────── Ảnh ─────────────

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && FormPanel.Visibility == Visibility.Visible && _current is not null && Clipboard.ContainsImage())
        {
            PasteImage_Click(sender, e);
            e.Handled = true;
        }
    }

    private void PasteImage_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        if (!Clipboard.ContainsImage())
        {
            StatusText.Text = "Bộ nhớ tạm không có ảnh. Chụp màn hình (Win+Shift+S) rồi bấm Dán ảnh hoặc Ctrl+V.";
            return;
        }
        var bytes = Clipboard.GetImage() is { } img ? ExamImages.Encode(img) : null;
        SetImage(bytes, "Không dùng được ảnh trong bộ nhớ tạm (hỏng hoặc quá lớn kể cả khi đã thu nhỏ).");
    }

    private void PickImage_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        var dialog = new OpenFileDialog { Filter = "Ảnh (*.png;*.jpg;*.jpeg;*.gif;*.bmp)|*.png;*.jpg;*.jpeg;*.gif;*.bmp", Title = "Chọn ảnh cho câu hỏi" };
        if (dialog.ShowDialog(this) != true) return;
        byte[]? bytes = null;
        try
        {
            if (new FileInfo(dialog.FileName).Length > 40 * 1024 * 1024) { Warn("Tệp ảnh lớn quá 40 MB."); return; }
            bytes = ExamImages.Normalize(File.ReadAllBytes(dialog.FileName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Warn("Không đọc được tệp ảnh: " + ex.Message); return; }
        SetImage(bytes, "Tệp không phải ảnh PNG/JPEG/GIF/BMP đọc được, hoặc vẫn lớn hơn 2 MB sau khi thu nhỏ.");
    }

    private void SetImage(byte[]? bytes, string error)
    {
        if (_current is null) return;
        if (bytes is null) { Warn(error); return; }
        _current.Q.Image = bytes;
        ShowImage();
        Changed();
        StatusText.Text = $"Đã gắn ảnh vào câu {_current.Number} ({ExamImages.SizeText(bytes.Length)}).";
    }

    private void RemoveImage_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        _current.Q.Image = null;
        ShowImage();
        Changed();
    }

    // ───────────── Dòng tổng, chuỗi đáp án, nhập, xem trước ─────────────

    private void UpdateSummary()
    {
        var list = Questions.ToList();
        SummaryText.Text = ExamPaper.Summary(list);
        int missing = _items.Count(i => i.MissingAnswer), bad = _items.Count(i => i.Error is not null && !i.MissingAnswer);
        WarnText.Text = string.Join(" · ", new[] { missing > 0 ? $"{missing} câu chưa có đáp án" : null, bad > 0 ? $"{bad} câu cần sửa" : null }.Where(s => s is not null));
    }

    private void AnswerString_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureFormMode()) return;
        if (_items.Count == 0) { Warn("Đề chưa có câu hỏi."); return; }
        var f = new FormDialog(this, "Dán chuỗi đáp án", "Áp dụng", 560);
        f.AddText("Đánh số: 1B 2C 3ĐSĐS 4.2048 (hoặc \"Câu 1: B; Câu 2: C\"). Không đánh số: các đáp án lần lượt theo câu, cách nhau bằng dấu cách, phẩy hoặc xuống dòng. "
                  + "Một chuỗi liền như BCADB đặt lần lượt cho các câu nhiều lựa chọn.", hint: true);
        var box = f.AddMultiline("Chuỗi đáp án", "", 150);
        (int Applied, List<string> Errors) result = default;
        f.Validate = () =>
        {
            var copies = Questions.Select(q => q.Clone()).ToList();
            result = ExamText.ApplyAnswerString(copies, box.Text);
            return result.Applied == 0 ? string.Join("\n", result.Errors.Take(4)) : null;
        };
        if (f.ShowDialog() != true) return;
        ExamText.ApplyAnswerString(Questions.ToList(), box.Text);
        foreach (var it in _items) it.Raise();
        ShowCurrent();
        UpdateSummary();
        StatusText.Text = $"Đã đặt đáp án cho {result.Applied} câu.";
        if (result.Errors is { Count: > 0 })
            FluentMessageBox.Show(this, $"Đã đặt đáp án cho {result.Applied} câu. Một số phần chưa áp dụng được:\n\n" + string.Join("\n", result.Errors.Take(10)),
                "Dán chuỗi đáp án", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureFormMode()) return;
        var window = new ExamImportWindow(_library, _subjects, _grades) { Owner = this, AddToEditor = true };
        if (window.ShowDialog() != true || window.Imported is not { } imported) return;
        if (string.IsNullOrWhiteSpace(TitleBox.Text)) TitleBox.Text = imported.Title;
        if (string.IsNullOrWhiteSpace(SubjectBox.Text)) SubjectBox.Text = imported.Subject;
        if (string.IsNullOrWhiteSpace(GradeBox.Text)) GradeBox.Text = imported.Grade;
        var added = imported.Questions.Select(q => new QuestionItem(q.Clone())).ToList();
        foreach (var it in added) _items.Add(it);
        Select(added.Take(1));
        Renumber();
        RefreshLists();
        UpdateSummary();
        StatusText.Text = $"Đã thêm {added.Count} câu từ file vào cuối đề.";
    }

    private void PreviewPaper_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureFormMode()) return;
        new ExamPreviewWindow(BuildPaper(), null) { Owner = this }.ShowDialog();
    }

    private void PreviewQuestion_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        var p = BuildPaper();
        p.Title = $"{(p.Title.Length > 0 ? p.Title : "Đề đang soạn")} – câu {_current.Number}";
        p.Questions = [_current.Q.Clone()];
        new ExamPreviewWindow(p, null) { Owner = this }.ShowDialog();
    }

    private void ExportPackage_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureFormMode()) return;
        var p = BuildPaper();
        var dialog = new SaveFileDialog { Filter = $"Gói đề QLPM (*{ExamPaper.FileExtension})|*{ExamPaper.FileExtension}", FileName = ExamLibrary.SafeFileName(p.Title) + ExamPaper.FileExtension };
        if (dialog.ShowDialog(this) != true) return;
        try { File.WriteAllText(dialog.FileName, p.ToJson()); StatusText.Text = "Đã xuất gói đề: " + dialog.FileName; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Warn("Không ghi được tệp: " + ex.Message); }
    }

    private ExamPaper BuildPaper()
    {
        CommitCombos();
        var p = _paper.Clone();
        p.Title = TitleBox.Text.Trim();
        p.Subject = SubjectBox.Text.Trim();
        p.Grade = GradeBox.Text.Trim();
        p.DurationMinutes = int.TryParse(DurationBox.Text.Trim(), out int minutes) ? minutes : -1;
        p.TrueFalseScoring = (ScoringBox.SelectedItem as ComboBoxItem)?.Tag as string ?? TrueFalseScoring.Ladder;
        p.Questions = Questions.Select(q => q.Clone()).ToList();
        return p;
    }

    // ───────────── Chế độ văn bản ─────────────

    private void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _switching) return;
        if (TextMode.IsChecked == true)
        {
            CommitCombos();
            Editor.Text = _items.Count > 0 ? ExamText.Format(Questions.ToList()) : "PHẦN I. Câu trắc nghiệm nhiều phương án lựa chọn\n\nCâu 1. \nA. \nB. \nC. \nD. \n";
            FormPanel.Visibility = Visibility.Collapsed;
            TextPanel.Visibility = Visibility.Visible;
            ShowTextErrors();
            Editor.Focus();
        }
        else if (!ApplyText())
        {
            _switching = true;
            TextMode.IsChecked = true;
            _switching = false;
        }
    }

    /// <summary>Đọc văn bản về biểu mẫu (giữ ảnh, chuyên đề, mức độ, đảo phương án của câu cùng nội dung). False nếu còn lỗi.</summary>
    private bool ApplyText()
    {
        var parsed = ExamText.Parse(Editor.Text, requireAnswers: false);
        if (parsed.Errors.Count > 0)
        {
            FluentMessageBox.Show(this, "Còn lỗi trong văn bản, sửa xong mới chuyển về biểu mẫu được:\n\n" + string.Join("\n", parsed.Errors.Take(8)), "Soạn đề",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        var pool = Questions.ToList();
        foreach (var q in parsed.Questions)
        {
            var match = pool.FirstOrDefault(o => o.Text == q.Text);
            if (match is null) continue;
            pool.Remove(match);
            q.Image = match.Image;
            q.Topic = match.Topic;
            q.Level = match.Level;
            q.Shuffle = match.Shuffle;
        }
        _items.Clear();
        foreach (var q in parsed.Questions) _items.Add(new QuestionItem(q));
        TextPanel.Visibility = Visibility.Collapsed;
        FormPanel.Visibility = Visibility.Visible;
        Renumber();
        RefreshLists();
        UpdateSummary();
        if (_items.Count > 0) Select([_items[0]]);
        else { _current = null; ShowCurrent(); }
        return true;
    }

    private bool EnsureFormMode()
    {
        if (TextMode.IsChecked != true) return true;
        if (!ApplyText()) return false;
        _switching = true;
        FormMode.IsChecked = true;
        _switching = false;
        return true;
    }

    private void Editor_TextChanged(object sender, TextChangedEventArgs e)
    {
        _parseTimer.Stop();
        _parseTimer.Start();
    }

    private void ShowTextErrors()
    {
        var parsed = ExamText.Parse(Editor.Text, requireAnswers: false);
        SummaryText.Text = ExamPaper.Summary(parsed.Questions);
        TextErrors.Text = string.Join("\n", parsed.Errors.Take(5)) + (parsed.Errors.Count > 5 ? $"\n… và {parsed.Errors.Count - 5} lỗi khác" : "");
        TextErrors.Visibility = parsed.Errors.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ───────────── Lưu ─────────────

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureFormMode()) return;
        if (_items.FirstOrDefault(i => i.Error is not null) is { } bad)
        {
            Select([bad]);
            Warn($"Câu {bad.Number} {bad.Error}\n\nSửa xong mới lưu được (các câu cần sửa có nhãn màu cam/đỏ ở danh sách).");
            return;
        }
        var p = BuildPaper();
        string? error;
        try { error = _library.Save(p); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { error = "Không ghi được tệp đề: " + ex.Message; }
        if (error is not null) { Warn(error); return; }
        Saved = p;
        DialogResult = true;
    }

    private void Warn(string text) => FluentMessageBox.Show(this, text, "Soạn đề", MessageBoxButton.OK, MessageBoxImage.Warning);
}
