using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using QLPM.Console.Shell;
using QLPM.Core.Classroom;
using QLPM.Reports;

namespace QLPM.Console.Features.Exams;

/// <summary>
/// Thư viện đề thi: các tệp .qlpmexam trong thư mục Đề thi. Thống kê, lọc theo môn / khối / chuyên đề / mức độ / dạng câu, xem nhanh câu hỏi
/// của đề đang chọn; nhập Word/Excel (một file: cửa sổ kiểm tra; nhiều file: nhập lần lượt và báo cáo), gói đề; soạn mới, sửa, xem trước/in,
/// nhân bản, xuất Word/Excel/gói, xóa (vào thùng rác, lấy lại được), đưa đề sang trang Thi.
/// </summary>
public partial class ExamLibraryPage : HostedPage
{
    private readonly ExamLibrary _library;
    private readonly Func<IReadOnlyList<string>> _grades;
    private readonly Action<ExamPaper>? _useForExam;
    private readonly QLPM.Console.Features.Ai.AiService? _ai;
    private readonly Action? _openAiSettings;
    private List<ExamRow> _rows = [];
    private FileSystemWatcher? _watcher;
    private string? _grade;
    private bool _filling;

    public sealed class ExamRow : INotifyPropertyChanged
    {
        private bool _checked;
        public required ExamPaper Paper { get; init; }
        public bool IsChecked { get => _checked; set { _checked = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked))); } }
        public string Title => Paper.Title;
        public string Subject => Paper.Subject;
        public string Grade => Paper.Grade;
        public string Count
        {
            get
            {
                var parts = new[] { (ExamQuestionKinds.Choice, "TN"), (ExamQuestionKinds.TrueFalse, "Đ/S"), (ExamQuestionKinds.ShortAnswer, "TLN") }
                    .Select(k => (Paper.Count(k.Item1), k.Item2)).Where(x => x.Item1 > 0).Select(x => $"{x.Item2} {x.Item1}");
                return $"{Paper.Questions.Count} ({string.Join(", ", parts)})";
            }
        }
        public string Levels => string.Join(" · ", ExamQuestion.Levels.Select(l => Paper.Questions.Count(q => q.Level == l.Code)));
        public string Duration => $"{Paper.DurationMinutes} phút";
        public string Updated => Paper.UpdatedAt == default ? "" : Paper.UpdatedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm");
        public string File => Path.GetFileName(Paper.FilePath ?? "");
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public sealed record GradeChip(string? Grade, string Label, bool IsSelected);

    /// <summary>Một câu ở khung xem nhanh.</summary>
    public sealed record QuickItem(string Head, string Text, string? Part, Visibility PartVisibility, ImageSource? Thumb, Visibility ThumbVisibility,
        string Answer, Brush AnswerBrush, string Detail);

    public ExamLibraryPage(ExamLibrary library, Func<IReadOnlyList<string>> grades, Action<ExamPaper>? useForExam,
        QLPM.Console.Features.Ai.AiService? ai = null, Action? openAiSettings = null)
    {
        InitializeComponent();
        _ai = ai;
        _openAiSettings = openAiSettings;
        _library = library;
        _grades = grades;
        _useForExam = useForExam;
        Reload(null);
        Loaded += (_, _) => StartWatching();
        Closed += (_, _) => _watcher?.Dispose();
    }

    /// <summary>Có người chép/xóa tệp đề trong Explorer: đọc lại.</summary>
    private void StartWatching()
    {
        if (_watcher is not null) return;
        try
        {
            Directory.CreateDirectory(_library.Folder);
            _watcher = new FileSystemWatcher(_library.Folder, "*" + ExamPaper.FileExtension) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
            FileSystemEventHandler changed = (_, _) => Dispatcher.BeginInvoke(() => Reload(Selected.FirstOrDefault()?.Paper.Id));
            _watcher.Created += changed;
            _watcher.Deleted += changed;
            _watcher.Changed += changed;
            _watcher.Renamed += (_, _) => Dispatcher.BeginInvoke(() => Reload(Selected.FirstOrDefault()?.Paper.Id));
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    private void Reload(string? selectId)
    {
        var checkedIds = _rows.Where(r => r.IsChecked).Select(r => r.Paper.Id).ToHashSet();
        var skipped = new List<string>();
        _rows = _library.LoadAll(skipped).Select(p => new ExamRow { Paper = p, IsChecked = checkedIds.Contains(p.Id) }).ToList();
        FillFilters();
        ApplyFilter();
        if (selectId is not null && Grid.Items.Cast<ExamRow>().FirstOrDefault(r => r.Paper.Id == selectId) is { } row)
        {
            Grid.SelectedItem = row;
            Grid.ScrollIntoView(row);
        }
        TotalText.ToolTip = skipped.Count > 0 ? "Không đọc được: " + string.Join(", ", skipped) : null;
    }

    private void FillFilters()
    {
        _filling = true;
        void Fill(ComboBox box, string all, IEnumerable<(string Text, object? Tag)> items)
        {
            object? old = (box.SelectedItem as ComboBoxItem)?.Tag;
            box.Items.Clear();
            box.Items.Add(new ComboBoxItem { Content = all, Tag = null });
            foreach (var (text, tag) in items) box.Items.Add(new ComboBoxItem { Content = text, Tag = tag });
            box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, old)) ?? box.Items[0];
        }
        var cmp = StringComparer.CurrentCultureIgnoreCase;
        Fill(SubjectFilter, "Mọi môn học", _rows.Select(r => r.Subject).Where(s => s.Length > 0).Distinct(cmp).Order(cmp).Select(s => (s, (object?)s)));
        Fill(TopicFilter, "Mọi chuyên đề", _rows.SelectMany(r => r.Paper.Questions).Select(q => q.Topic).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(cmp).Order(cmp)
            .Select(t => (t!, (object?)t)));
        Fill(LevelFilter, "Mọi mức độ", ExamQuestion.Levels.Select(l => (l.Name, (object?)l.Code)));
        Fill(KindFilter, "Mọi dạng câu", new[] { ExamQuestionKinds.Choice, ExamQuestionKinds.TrueFalse, ExamQuestionKinds.ShortAnswer }.Select(k => (ExamQuestionKinds.Label(k), (object?)k)));
        _filling = false;
    }

    private IEnumerable<ExamRow> Visible => Grid.Items.Cast<ExamRow>();

    private static string? Pick(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string;

    private bool MatchesExceptGrade(ExamRow r)
    {
        string q = SearchBox.Text.Trim();
        string? subject = Pick(SubjectFilter), topic = Pick(TopicFilter), level = Pick(LevelFilter), kind = Pick(KindFilter);
        var questions = r.Paper.Questions;
        return (subject is null || string.Equals(r.Subject, subject, StringComparison.OrdinalIgnoreCase))
               && (topic is null || questions.Any(x => string.Equals(x.Topic, topic, StringComparison.CurrentCultureIgnoreCase)))
               && (level is null || questions.Any(x => x.Level == level))
               && (kind is null || questions.Any(x => x.Kind == kind))
               && (q.Length == 0 || r.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase) || r.File.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                   || questions.Any(x => x.Text.Contains(q, StringComparison.CurrentCultureIgnoreCase)));
    }

    private static string GradeKey(string grade) => ClassBook.GradeFromClassName(grade) ?? ClassBook.NormalizeGrade(grade);

    private void ApplyFilter()
    {
        var base_ = _rows.Where(MatchesExceptGrade).ToList();
        // chip khối: theo khối của đề ("10A1" → khối 10)
        var grades = base_.Select(r => GradeKey(r.Grade)).Where(g => g.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(ClassBook.GradeOrder.Instance).ToList();
        if (_grade is not null && !grades.Contains(_grade, StringComparer.OrdinalIgnoreCase)) _grade = null;
        var chips = new List<GradeChip> { new(null, $"Tất cả khối ({base_.Count})", _grade is null) };
        chips.AddRange(grades.Select(g => new GradeChip(g, $"Khối {g} ({base_.Count(r => string.Equals(GradeKey(r.Grade), g, StringComparison.OrdinalIgnoreCase))})",
            string.Equals(g, _grade, StringComparison.OrdinalIgnoreCase))));
        GradeChips.ItemsSource = chips;

        var shown = base_.Where(r => _grade is null || string.Equals(GradeKey(r.Grade), _grade, StringComparison.OrdinalIgnoreCase)).ToList();
        Grid.ItemsSource = shown;
        TotalText.Text = $"{shown.Count} đề";
        EmptyText.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var questions = shown.SelectMany(r => r.Paper.Questions).ToList();
        StatPapers.Text = shown.Count.ToString();
        StatQuestions.Text = questions.Count.ToString();
        StatSubjects.Text = shown.Select(r => r.Subject).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Count().ToString();
        StatLevels.Text = string.Join(" • ", ExamQuestion.Levels.Select(l => questions.Count(q => q.Level == l.Code)));
        UpdateButtons();
    }

    /// <summary>Đề đang chọn: các đề đã tích; không tích đề nào thì các dòng đang chọn.</summary>
    private List<ExamRow> Selected
    {
        get
        {
            var ticked = Visible.Where(r => r.IsChecked).ToList();
            return ticked.Count > 0 ? ticked : Grid.SelectedItems.OfType<ExamRow>().ToList();
        }
    }

    private void UpdateButtons()
    {
        var sel = Selected;
        PreviewButton.IsEnabled = EditButton.IsEnabled = DuplicateButton.IsEnabled = ExportButton.IsEnabled = CodesButton.IsEnabled = sel.Count == 1;
        UseButton.IsEnabled = sel.Count == 1 && _useForExam is not null;
        DeleteButton.IsEnabled = sel.Count > 0;
        var visible = Visible.ToList();
        CheckAll.IsChecked = visible.Count > 0 && visible.All(r => r.IsChecked) ? true : visible.Any(r => r.IsChecked) ? null : false;
        ShowQuick(sel.Count == 1 ? sel[0].Paper : Grid.SelectedItem is ExamRow r ? r.Paper : null);
    }

    // ───────────── Xem nhanh ─────────────

    private static readonly Brush AnswerOk = Frozen(0x16, 0xA3, 0x4A), AnswerMissing = Frozen(0xD9, 0x77, 0x06);
    private static Brush Frozen(byte r, byte g, byte b) { var br = new SolidColorBrush(Color.FromRgb(r, g, b)); br.Freeze(); return br; }
    private string? _quickId;

    private void ShowQuick(ExamPaper? p)
    {
        QuickPanel.Visibility = p is null ? Visibility.Collapsed : Visibility.Visible;
        QuickEmpty.Visibility = p is null ? Visibility.Visible : Visibility.Collapsed;
        if (p is null) { _quickId = null; return; }
        if (_quickId == p.Id + p.UpdatedAt.Ticks) return;
        _quickId = p.Id + p.UpdatedAt.Ticks;
        QuickTitle.Text = p.Title;
        QuickMeta.Text = string.Join(" · ", new[]
        {
            p.Subject, p.Grade.Length > 0 ? "Khối/lớp " + p.Grade : null, $"{p.DurationMinutes} phút", ExamPaper.Summary(p.Questions),
            p.Count(ExamQuestionKinds.TrueFalse) > 0 ? "Đ/S: " + TrueFalseScoring.Label(p.TrueFalseScoring) : null, Path.GetFileName(p.FilePath ?? ""),
        }.Where(s => !string.IsNullOrWhiteSpace(s)));
        int missing = p.Questions.Count(q => ExamText.CheckQuestion(q) is not null);
        QuickWarn.Text = missing > 0 ? $"{missing} câu chưa có đáp án hoặc cần sửa" : "";
        QuickWarn.Visibility = missing > 0 ? Visibility.Visible : Visibility.Collapsed;
        string? part = null;
        int n = 0;
        QuickList.ItemsSource = p.Questions.Select(q =>
        {
            n++;
            bool showPart = q.Part is { Length: > 0 } && q.Part != part;
            part = q.Part;
            var thumb = ExamImages.ToSource(q.Image, 240);
            string answer = ExamText.AnswerText(q);
            bool ok = ExamText.CheckQuestion(q) is null;
            string? level = ExamQuestion.Levels.FirstOrDefault(l => l.Code == q.Level).Name ?? q.Level;
            return new QuickItem($"Câu {n}.", q.Text.ReplaceLineEndings(" "), q.Part, showPart ? Visibility.Visible : Visibility.Collapsed,
                thumb, thumb is null ? Visibility.Collapsed : Visibility.Visible,
                ok ? "Đáp án: " + answer : "Chưa có đáp án / cần sửa", ok ? AnswerOk : AnswerMissing,
                string.Join(" · ", new[] { ExamQuestionKinds.Label(q.Kind), ExamText.FormatPoints(q.Points) + " đ", level, q.Topic }.Where(s => !string.IsNullOrWhiteSpace(s))));
        }).ToList();
    }

    private void QuickList_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e) => Edit_Click(sender, e);

    // ───────────── Lọc ─────────────

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (IsLoaded && !_filling) ApplyFilter();
    }

    private void Grade_Checked(object sender, RoutedEventArgs e)
    {
        string? g = (sender as FrameworkElement)?.Tag as string;
        if (g == _grade) return;
        _grade = g;
        Dispatcher.BeginInvoke(ApplyFilter);
    }

    private void ResetFilter_Click(object sender, RoutedEventArgs e)
    {
        _filling = true;
        SearchBox.Text = "";
        foreach (var box in new[] { SubjectFilter, TopicFilter, LevelFilter, KindFilter }) box.SelectedIndex = 0;
        _grade = null;
        _filling = false;
        ApplyFilter();
    }

    private void CheckAll_Click(object sender, RoutedEventArgs e)
    {
        bool value = CheckAll.IsChecked == true;
        foreach (var r in Visible) r.IsChecked = value;
        UpdateButtons();
    }

    private void RowCheck_Click(object sender, RoutedEventArgs e) => UpdateButtons();
    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    private ExamRow? One => Selected is [var only] ? only : null;

    // ───────────── Soạn / sửa ─────────────

    private IEnumerable<string> Subjects => _rows.Select(r => r.Subject).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>Mở trình soạn; lưu xong thì đọc lại thư viện và chọn đề vừa lưu.</summary>
    private void OpenEditor(ExamPaper paper, IReadOnlyList<string>? warnings = null)
    {
        var window = new ExamEditorWindow(_library, paper, Subjects, _grades(), warnings) { Owner = OwnerWindow };
        if (window.ShowDialog() == true && window.Saved is { } saved) Reload(saved.Id);
    }

    private void New_Click(object sender, RoutedEventArgs e) =>
        OpenEditor(new ExamPaper { Subject = Pick(SubjectFilter) ?? Subjects.FirstOrDefault() ?? "Tin học", Grade = _grade ?? "", DurationMinutes = 45 });

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (One is { } row) OpenEditor(row.Paper);
        else if (Grid.SelectedItem is ExamRow r) OpenEditor(r.Paper);
    }

    private void Grid_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as DependencyObject) is { } src && FindParent<DataGridRow>(src) is { Item: ExamRow row }) OpenEditor(row.Paper);
    }

    private static T? FindParent<T>(DependencyObject child) where T : DependencyObject
    {
        for (var d = child; d is not null; d = VisualTreeHelper.GetParent(d))
            if (d is T t) return t;
        return null;
    }

    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (One is { } row) new ExamPreviewWindow(row.Paper, p => ExportPaper(p, "word-key")) { Owner = OwnerWindow }.ShowDialog();
    }

    private void Duplicate_Click(object sender, RoutedEventArgs e)
    {
        if (One is not { } row) return;
        var copy = _library.Duplicate(row.Paper);
        if (Try(() => _library.Save(copy)) is { } error) { Warn(error); return; }
        Reload(copy.Id);
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        var sel = Selected;
        if (sel.Count == 0) return;
        string what = sel.Count == 1 ? $"đề \"{sel[0].Title}\"" : $"{sel.Count} đề";
        if (MessageBox.Show(OwnerWindow!, $"Xóa {what}?\n\nĐề được chuyển vào Thùng rác (nút Khác → Thùng rác), lấy lại được.",
                "Xóa đề", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        foreach (var r in sel)
            if (Try(() => { _library.Delete(r.Paper); return null; }) is { } error) { Warn(error); break; }
        Reload(null);
    }

    // ───────────── Tạo đề tự động, trộn mã đề ─────────────

    private void Auto_Click(object sender, RoutedEventArgs e) => OpenMenu(AutoButton);

    private void RandomExam_Click(object sender, RoutedEventArgs e)
    {
        if (_rows.Count == 0) { Warn("Thư viện chưa có đề nào để lấy câu hỏi."); return; }
        var window = new RandomExamWindow(_rows.Select(r => r.Paper).ToList(), Pick(SubjectFilter), _grade) { Owner = OwnerWindow };
        if (window.ShowDialog() == true && window.Result is { } paper) OpenEditor(paper, window.Warnings);
    }

    private void AiExam_Click(object sender, RoutedEventArgs e)
    {
        if (_ai is null) return;
        var window = new AiExamWindow(_ai, Subjects, _grades(), Pick(SubjectFilter) ?? Subjects.FirstOrDefault(), _grade, _openAiSettings) { Owner = OwnerWindow };
        if (window.ShowDialog() == true && window.Result is { } paper) OpenEditor(paper, window.Warnings);
    }

    private void Codes_Click(object sender, RoutedEventArgs e)
    {
        if (One is { } row) new ExamCodesWindow(row.Paper) { Owner = OwnerWindow }.ShowDialog();
    }

    private void Use_Click(object sender, RoutedEventArgs e)
    {
        if (One is { } row) _useForExam?.Invoke(row.Paper);
    }

    // ───────────── Nhập ─────────────

    private void ImportFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Đề Word hoặc Excel|*.docx;*.doc;*.xlsx;*.xls|Word (*.docx;*.doc)|*.docx;*.doc|Excel (*.xlsx;*.xls)|*.xlsx;*.xls",
            Title = "Chọn file đề (chọn được nhiều file)", Multiselect = true,
        };
        if (dialog.ShowDialog(OwnerWindow) == true) ImportMany(dialog.FileNames);
    }

    private void ImportPackage_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = $"Gói đề QLPM (*{ExamPaper.FileExtension})|*{ExamPaper.FileExtension}", Title = "Chọn gói đề", Multiselect = true };
        if (dialog.ShowDialog(OwnerWindow) == true) ImportMany(dialog.FileNames);
    }

    /// <summary>Nạp một tệp theo đuôi: Word/Excel mở cửa sổ Nhập đề để kiểm tra; gói đề lưu thẳng.</summary>
    public void ImportFile(string path) => ImportMany([path]);

    /// <summary>
    /// Một file Word/Excel: mở cửa sổ kiểm tra. Nhiều file: đọc lần lượt, đề đủ đáp án lưu ngay, đề cần sửa thì hỏi mở từng file để kiểm tra;
    /// cuối cùng báo file nào được bao nhiêu câu, file nào lỗi.
    /// </summary>
    private void ImportMany(IReadOnlyList<string> files)
    {
        files = files.Take(50).ToList();
        if (files is [var single] && ExamImportWindow.CanImport(single)) { OpenImport(single); return; }
        var report = new List<string>();
        var needCheck = new List<string>();
        string? lastId = null;
        var cursor = System.Windows.Input.Mouse.OverrideCursor;
        System.Windows.Input.Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
        try
        {
            foreach (var path in files)
            {
                string name = Path.GetFileName(path);
                ExamPaper? paper;
                string? error;
                if (ExamImportWindow.CanImport(path)) (paper, _, error) = ExamImportWindow.ReadFile(path);
                else if (path.EndsWith(ExamPaper.FileExtension, StringComparison.OrdinalIgnoreCase)) (paper, error) = ExamLibrary.ReadPackage(path);
                else { report.Add($"✗ {name}: không nhận loại tệp này."); continue; }
                if (paper is null) { report.Add($"✗ {name}: {error ?? "không đọc được."}"); continue; }
                int bad = paper.Questions.Count(q => ExamText.CheckQuestion(q) is not null);
                if (paper.Questions.Count == 0) { report.Add($"✗ {name}: không nhận ra câu hỏi nào."); continue; }
                if (bad > 0)
                {
                    report.Add($"⚠ {name}: {paper.Questions.Count} câu, {bad} câu chưa có đáp án hoặc cần sửa – chưa lưu.");
                    if (ExamImportWindow.CanImport(path)) needCheck.Add(path);
                    continue;
                }
                if (_rows.Any(r => string.Equals(r.Title, paper.Title, StringComparison.CurrentCultureIgnoreCase)) || string.IsNullOrWhiteSpace(paper.Title))
                    paper.Title = (string.IsNullOrWhiteSpace(paper.Title) ? Path.GetFileNameWithoutExtension(path) : paper.Title) is var t && t.Length > 140 ? t[..140] : t + " (nhập)";
                if (Try(() => _library.Save(paper)) is { } saveError) { report.Add($"✗ {name}: {saveError}"); continue; }
                report.Add($"✓ {name}: {paper.Questions.Count} câu → đã lưu thành \"{paper.Title}\".");
                lastId = paper.Id;
                _rows.Add(new ExamRow { Paper = paper });
            }
        }
        finally { System.Windows.Input.Mouse.OverrideCursor = cursor; }
        Reload(lastId);
        string text = $"Kết quả nhập {files.Count} tệp:\n\n" + string.Join("\n", report);
        if (needCheck.Count > 0)
        {
            if (MessageBox.Show(OwnerWindow!, text + $"\n\nMở lần lượt {needCheck.Count} file cần sửa để kiểm tra và chọn đáp án?", "Nhập đề",
                    MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                foreach (var f in needCheck) OpenImport(f);
        }
        else MessageBox.Show(OwnerWindow!, text, "Nhập đề", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <summary>Cửa sổ Nhập đề (nhận dạng, kiểm tra, chọn đáp án); lưu xong thì chọn đề mới.</summary>
    private void OpenImport(string? path)
    {
        var window = new ExamImportWindow(_library, Subjects, _grades(), path) { Owner = OwnerWindow };
        if (window.ShowDialog() == true && window.Saved is { } saved) Reload(saved.Id);
    }

    private void Grid_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Grid_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) ImportMany(files);
    }

    // ───────────── Thùng rác ─────────────

    private void More_Click(object sender, RoutedEventArgs e) => OpenMenu(MoreButton);
    private void Template_Click(object sender, RoutedEventArgs e) => OpenMenu(TemplateButton);

    private static void OpenMenu(FrameworkElement button)
    {
        if (button.ContextMenu is not { } menu) return;
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void Trash_Click(object sender, RoutedEventArgs e)
    {
        new ExamTrashWindow(_library) { Owner = OwnerWindow }.ShowDialog();
        Reload(Selected.FirstOrDefault()?.Paper.Id);
    }

    // ───────────── Xuất ─────────────

    private void WordTemplate_Click(object sender, RoutedEventArgs e) =>
        SaveAndOpen("Word (*.docx)|*.docx", "Mau-de-thi-Word.docx", path => ExamWord.Export(path, null, markAnswers: true, keyTable: true));

    private void ExcelTemplate_Click(object sender, RoutedEventArgs e) =>
        SaveAndOpen("Excel (*.xlsx)|*.xlsx", "Mau-soan-de-thi.xlsx", path => ExamExcel.Export(path, null));

    private void Export_Click(object sender, RoutedEventArgs e) => OpenMenu(ExportButton);

    private void ExportItem_Click(object sender, RoutedEventArgs e)
    {
        if (One is { } row && (sender as MenuItem)?.Tag is string kind) ExportPaper(row.Paper, kind);
    }

    private void ExportPaper(ExamPaper p, string kind)
    {
        string name = ExamLibrary.SafeFileName(p.Title);
        switch (kind)
        {
            case "word-plain": SaveAndOpen("Word (*.docx)|*.docx", name + ".docx", path => ExamWord.Export(path, p, markAnswers: false)); break;
            case "word-key": SaveAndOpen("Word (*.docx)|*.docx", name + " (dap an).docx", path => ExamWord.Export(path, p, markAnswers: true, keyTable: true)); break;
            case "excel": SaveAndOpen("Excel (*.xlsx)|*.xlsx", name + ".xlsx", path => ExamExcel.Export(path, p)); break;
            case "package":
                SaveAndOpen($"Gói đề QLPM (*{ExamPaper.FileExtension})|*{ExamPaper.FileExtension}", name + ExamPaper.FileExtension,
                    path => File.WriteAllText(path, p.ToJson()), open: false);
                break;
        }
    }

    private void SaveAndOpen(string filter, string fileName, Action<string> write, bool open = true)
    {
        var dialog = new SaveFileDialog { Filter = filter, FileName = fileName };
        if (dialog.ShowDialog(OwnerWindow) != true) return;
        try
        {
            write(dialog.FileName);
            if (open) Process.Start(new ProcessStartInfo(dialog.FileName) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            Warn("Không ghi/mở được tệp (tệp có đang mở trong Word/Excel không?): " + ex.Message);
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_library.Folder);
            Process.Start(new ProcessStartInfo(_library.Folder) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception) { Warn(ex.Message); }
    }

    private static string? Try(Func<string?> action)
    {
        try { return action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "Không ghi được tệp đề: " + ex.Message; }
    }

    private void Warn(string text) => MessageBox.Show(OwnerWindow!, text, "Thư viện đề thi", MessageBoxButton.OK, MessageBoxImage.Warning);
}
