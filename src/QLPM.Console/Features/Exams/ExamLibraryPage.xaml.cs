using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using QLPM.Console.Shell;
using QLPM.Core.Classroom;
using QLPM.Reports;

namespace QLPM.Console.Features.Exams;

/// <summary>
/// Thư viện đề thi: các tệp .qlpmexam trong thư mục Đề thi. Nhập Word/Excel/gói đề (mở trình soạn để kiểm tra trước khi lưu),
/// soạn mới, sửa, xem trước/in, nhân bản, xuất Word/Excel/gói, xóa (vào thư mục "Đã xóa"), đưa đề sang trang Thi.
/// </summary>
public partial class ExamLibraryPage : HostedPage
{
    private const string AllSubjects = "Tất cả môn";
    private readonly ExamLibrary _library;
    private readonly Func<IReadOnlyList<string>> _grades;
    private readonly Action<ExamPaper>? _useForExam;
    private List<ExamRow> _rows = [];
    private FileSystemWatcher? _watcher;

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
        public string Duration => $"{Paper.DurationMinutes} phút";
        public string Updated => Paper.UpdatedAt == default ? "" : Paper.UpdatedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm");
        public string File => Path.GetFileName(Paper.FilePath ?? "");
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public ExamLibraryPage(ExamLibrary library, Func<IReadOnlyList<string>> grades, Action<ExamPaper>? useForExam)
    {
        InitializeComponent();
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
        string? subject = SubjectFilter.SelectedItem as string;
        SubjectFilter.Items.Clear();
        SubjectFilter.Items.Add(AllSubjects);
        foreach (var s in _rows.Select(r => r.Subject).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase))
            SubjectFilter.Items.Add(s);
        SubjectFilter.SelectedItem = subject is not null && SubjectFilter.Items.Contains(subject) ? subject : AllSubjects;
        ApplyFilter();
        if (selectId is not null && Grid.Items.Cast<ExamRow>().FirstOrDefault(r => r.Paper.Id == selectId) is { } row)
        {
            Grid.SelectedItem = row;
            Grid.ScrollIntoView(row);
        }
        if (skipped.Count > 0) TotalText.ToolTip = "Không đọc được: " + string.Join(", ", skipped);
    }

    private IEnumerable<ExamRow> Visible => Grid.Items.Cast<ExamRow>();

    private void ApplyFilter()
    {
        string q = SearchBox.Text.Trim();
        string? subject = SubjectFilter.SelectedItem is string s && s != AllSubjects ? s : null;
        var shown = _rows.Where(r => (subject is null || string.Equals(r.Subject, subject, StringComparison.OrdinalIgnoreCase))
                                     && (q.Length == 0 || r.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase) || r.File.Contains(q, StringComparison.CurrentCultureIgnoreCase)))
            .ToList();
        Grid.ItemsSource = shown;
        TotalText.Text = $"Tổng: {shown.Count} đề";
        EmptyText.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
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
        PreviewButton.IsEnabled = EditButton.IsEnabled = DuplicateButton.IsEnabled = ExportButton.IsEnabled = sel.Count == 1;
        UseButton.IsEnabled = sel.Count == 1 && _useForExam is not null;
        DeleteButton.IsEnabled = sel.Count > 0;
        var visible = Visible.ToList();
        CheckAll.IsChecked = visible.Count > 0 && visible.All(r => r.IsChecked) ? true : visible.Any(r => r.IsChecked) ? null : false;
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) ApplyFilter();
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
        OpenEditor(new ExamPaper { Subject = Subjects.FirstOrDefault() ?? "Tin học", DurationMinutes = 45 });

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (One is { } row) OpenEditor(row.Paper);
    }

    private void Grid_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as DependencyObject) is { } src && FindParent<DataGridRow>(src) is { Item: ExamRow row }) OpenEditor(row.Paper);
    }

    private static T? FindParent<T>(DependencyObject child) where T : DependencyObject
    {
        for (var d = child; d is not null; d = System.Windows.Media.VisualTreeHelper.GetParent(d))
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
        if (MessageBox.Show(OwnerWindow!, $"Xóa {what}?\n\nTệp đề được chuyển vào thư mục \"{ExamLibrary.TrashFolder}\" trong thư mục Đề thi, lấy lại được bằng cách chép ra.",
                "Xóa đề", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        foreach (var r in sel)
            if (Try(() => { _library.Delete(r.Paper); return null; }) is { } error) { Warn(error); break; }
        Reload(null);
    }

    private void Use_Click(object sender, RoutedEventArgs e)
    {
        if (One is { } row) _useForExam?.Invoke(row.Paper);
    }

    // ───────────── Nhập ─────────────

    private void ImportWord_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Word (*.docx;*.doc)|*.docx;*.doc", Title = "Chọn đề Word" };
        if (dialog.ShowDialog(OwnerWindow) == true) ImportFile(dialog.FileName);
    }

    private void ImportExcel_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Excel (*.xlsx;*.xls)|*.xlsx;*.xls", Title = "Chọn file Excel soạn đề" };
        if (dialog.ShowDialog(OwnerWindow) == true) ImportFile(dialog.FileName);
    }

    private void ImportPackage_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = $"Gói đề QLPM (*{ExamPaper.FileExtension})|*{ExamPaper.FileExtension}", Title = "Chọn gói đề", Multiselect = true };
        if (dialog.ShowDialog(OwnerWindow) != true) return;
        foreach (var f in dialog.FileNames) ImportFile(f);
    }

    /// <summary>Nạp một tệp theo đuôi: Word/Excel mở trình soạn để kiểm tra; gói đề lưu thẳng.</summary>
    public void ImportFile(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        switch (ext)
        {
            case ".docx":
            case ".doc":
            {
                string? docx = ext == ".doc" ? ConvertDoc(path) : path;
                if (docx is null) return;
                var r = ExamWord.Import(docx);
                if (ext == ".doc") TryDelete(docx);
                if (r.Error is not null) { Warn(r.Error); return; }
                if (r.Paper!.Title == Path.GetFileNameWithoutExtension(docx)) r.Paper.Title = Path.GetFileNameWithoutExtension(path);
                OpenEditor(r.Paper, r.Warnings);
                break;
            }
            case ".xlsx":
            case ".xls":
            {
                var r = ExamExcel.Import(path);
                if (r.Error is not null) { Warn(r.Error); return; }
                OpenEditor(r.Paper!, r.Warnings);
                break;
            }
            case ExamPaper.FileExtension:
            {
                var (paper, error) = ExamLibrary.ReadPackage(path);
                if (error is not null) { Warn($"{Path.GetFileName(path)}: {error}"); return; }
                if (_rows.Any(r => string.Equals(r.Title, paper!.Title, StringComparison.CurrentCultureIgnoreCase)))
                    paper!.Title = paper.Title.Length > 140 ? paper.Title[..140] : paper.Title + " (nạp)";
                if (Try(() => _library.Save(paper!)) is { } saveError) { Warn(saveError); return; }
                Reload(paper!.Id);
                break;
            }
            default:
                Warn($"Không nhận tệp {Path.GetFileName(path)}: chỉ nhận Word (.docx, .doc), Excel (.xlsx, .xls) hoặc gói đề ({ExamPaper.FileExtension}).");
                break;
        }
    }

    /// <summary>.doc (Word 97-2003): nhờ Microsoft Word trên máy chuyển sang .docx. Không có Word thì hướng dẫn lưu lại.</summary>
    private string? ConvertDoc(string path)
    {
        var type = Type.GetTypeFromProgID("Word.Application");
        if (type is null)
        {
            Warn("Tệp .doc (Word 97-2003) cần Microsoft Word để chuyển, máy này chưa có Word.\n\nMở tệp bằng Word / WPS / LibreOffice, chọn Lưu thành (Save As) → Word Document (.docx), rồi nhập tệp .docx.");
            return null;
        }
        dynamic? word = null;
        string output = Path.Combine(Path.GetTempPath(), $"qlpm-de-{Guid.NewGuid():N}.docx");
        var cursor = System.Windows.Input.Mouse.OverrideCursor;
        System.Windows.Input.Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
        try
        {
            word = Activator.CreateInstance(type)!;
            word.Visible = false;
            word.DisplayAlerts = 0;
            dynamic doc = word.Documents.Open(path, false, true, false);
            doc.SaveAs2(output, 16); // wdFormatXMLDocument
            doc.Close(false);
            return output;
        }
        catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException or System.Reflection.TargetInvocationException)
        {
            Warn("Microsoft Word không chuyển được tệp .doc: " + ex.Message + "\n\nHãy mở bằng Word, Lưu thành .docx rồi nhập lại.");
            return null;
        }
        finally
        {
            try { word?.Quit(false); } catch (COMException) { }
            if (word is not null) Marshal.FinalReleaseComObject(word);
            System.Windows.Input.Mouse.OverrideCursor = cursor;
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void Grid_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Grid_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            foreach (var f in files.Take(20)) ImportFile(f);
    }

    // ───────────── Xuất ─────────────

    private void WordTemplate_Click(object sender, RoutedEventArgs e) =>
        SaveAndOpen("Word (*.docx)|*.docx", "Mau-de-thi-Word.docx", path => ExamWord.Export(path, null, markAnswers: true, keyTable: true));

    private void ExcelTemplate_Click(object sender, RoutedEventArgs e) =>
        SaveAndOpen("Excel (*.xlsx)|*.xlsx", "Mau-soan-de-thi.xlsx", path => ExamExcel.Export(path, null));

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (ExportButton.ContextMenu is { } menu)
        {
            menu.PlacementTarget = ExportButton;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }
    }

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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { Warn(ex.Message); }
    }

    private static string? Try(Func<string?> action)
    {
        try { return action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "Không ghi được tệp đề: " + ex.Message; }
    }

    private void Warn(string text) => MessageBox.Show(OwnerWindow!, text, "Thư viện đề thi", MessageBoxButton.OK, MessageBoxImage.Warning);
}
