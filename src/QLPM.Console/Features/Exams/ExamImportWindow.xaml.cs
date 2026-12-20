using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using QLPM.Console.Common;
using QLPM.Core.Classroom;
using QLPM.Reports;

namespace QLPM.Console.Features.Exams;

/// <summary>
/// Nhập đề từ Word (.docx/.doc) hoặc Excel (.xlsx/.xls): nhận dạng 3 dạng câu, hình ảnh, đáp án; giáo viên kiểm tra,
/// bấm chọn đáp án đúng, sửa/xóa từng câu, rồi lưu thành đề mới hoặc mở tiếp trong trình soạn đề.
/// </summary>
public partial class ExamImportWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly ExamLibrary _library;
    private readonly IReadOnlyList<string> _subjects;
    private readonly IReadOnlyList<string> _grades;
    private string? _path;
    private ExamPaper? _paper;
    private readonly List<QuestionVm> _items = [];

    public ExamImportWindow(ExamLibrary library, IEnumerable<string> subjects, IEnumerable<string> grades, string? path = null)
    {
        InitializeComponent();
        _library = library;
        _subjects = subjects.Concat(["Tin học", "Công nghệ"]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        _grades = grades.ToList();
        foreach (var s in _subjects) SubjectBox.Items.Add(s);
        foreach (var g in _grades) GradeBox.Items.Add(g);
        SubjectBox.Text = _subjects[0];
        QuestionList.ItemsSource = _items;
        Refresh();
        if (path is not null) Loaded += (_, _) => Load(path);
    }

    /// <summary>Đề đã lưu vào thư viện (null nếu Hủy).</summary>
    public ExamPaper? Saved { get; private set; }

    /// <summary>Mở từ trình soạn đề: không lưu vào thư viện, trả các câu đã nhận dạng qua <see cref="Imported"/>.</summary>
    public bool AddToEditor { get; init; }

    /// <summary>Đề đã nhận dạng (khi <see cref="AddToEditor"/>).</summary>
    public ExamPaper? Imported { get; private set; }

    // ───────────── Nạp file ─────────────

    private void Pick_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Đề Word hoặc Excel|*.docx;*.doc;*.xlsx;*.xls|Word (*.docx;*.doc)|*.docx;*.doc|Excel (*.xlsx;*.xls)|*.xlsx;*.xls", Title = "Chọn file đề" };
        if (dialog.ShowDialog(this) == true) Load(dialog.FileName);
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files) Load(files[0]);
    }

    private void Recognize_Click(object sender, RoutedEventArgs e)
    {
        if (_path is not null) Load(_path);
    }

    public static bool CanImport(string path) => Path.GetExtension(path).ToLowerInvariant() is ".docx" or ".doc" or ".xlsx" or ".xls";

    /// <summary>Đọc file, thay toàn bộ câu đã nạp. Ô tên/môn/khối/phút lấy theo file.</summary>
    private void Load(string path)
    {
        if (!CanImport(path))
        {
            Warn($"Không nhận file {Path.GetFileName(path)}: chỉ nhận Word (.docx, .doc) hoặc Excel (.xlsx, .xls).");
            return;
        }
        if (_items.Count > 0 && _items.Any(i => i.Touched) &&
            MessageBox.Show(this, "Nạp lại file sẽ bỏ các chỉnh sửa đã làm ở danh sách bên dưới. Tiếp tục?", Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        var cursor = System.Windows.Input.Mouse.OverrideCursor;
        System.Windows.Input.Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
        ExamPaper? paper;
        List<string> warnings;
        string? error;
        try { (paper, warnings, error) = ReadFile(path); }
        finally { System.Windows.Input.Mouse.OverrideCursor = cursor; }

        _path = path;
        FileText.Text = Path.GetFileName(path);
        FileText.ToolTip = path;
        RecognizeButton.IsEnabled = true;
        if (error is not null || paper is null)
        {
            Warn(error ?? "Không đọc được file đề.");
            return;
        }
        _paper = paper;
        TitleBox.Text = paper.Title;
        if (paper.Subject.Length > 0) SubjectBox.Text = paper.Subject;
        GradeBox.Text = paper.Grade;
        DurationBox.Text = paper.DurationMinutes.ToString();
        _items.Clear();
        foreach (var q in paper.Questions) _items.Add(new QuestionVm(q));
        Renumber();
        // lỗi từng câu (thiếu đáp án…) đã hiện ngay trên thẻ câu; ở đây chỉ giữ lưu ý chung
        var general = warnings.Where(w => !w.StartsWith("Câu ", StringComparison.Ordinal) || w.Contains("bảng đáp án", StringComparison.OrdinalIgnoreCase)).ToList();
        WarningText.Text = general.Count == 0 ? "" : "Lưu ý khi nhận dạng:\n• " + string.Join("\n• ", general.Take(8)) + (general.Count > 8 ? $"\n… và {general.Count - 8} lưu ý khác" : "");
        WarningText.Visibility = general.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Scroller.ScrollToTop();
        Refresh();
    }

    /// <summary>Đọc một file đề Word (.docx/.doc) hoặc Excel (.xlsx/.xls) thành đề (chưa lưu) + lưu ý, hoặc lỗi.</summary>
    public static (ExamPaper? Paper, List<string> Warnings, string? Error) ReadFile(string path)
    {
        try
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is ".xlsx" or ".xls")
            {
                var r = ExamExcel.Import(path);
                return (r.Paper, r.Warnings, r.Error);
            }
            string? convertError = null;
            string? docx = ext == ".doc" ? ConvertDoc(path, out convertError) : path;
            if (docx is null) return (null, [], convertError);
            var w = ExamWord.Import(docx);
            if (ext == ".doc") TryDelete(docx);
            if (w.Paper is not null && w.Paper.Title == Path.GetFileNameWithoutExtension(docx)) w.Paper.Title = Path.GetFileNameWithoutExtension(path);
            return (w.Paper, w.Warnings, w.Error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return (null, [], "Không đọc được file (file có đang mở và bị khóa không?): " + ex.Message);
        }
    }

    /// <summary>.doc (Word 97-2003): nhờ Microsoft Word trên máy chuyển sang .docx tạm.</summary>
    public static string? ConvertDoc(string path, out string? error)
    {
        error = null;
        var type = Type.GetTypeFromProgID("Word.Application");
        if (type is null)
        {
            error = "File .doc (Word 97-2003) cần Microsoft Word để chuyển, máy này chưa có Word.\n\nMở file bằng Word / WPS / LibreOffice, chọn Lưu thành (Save As) → Word Document (.docx), rồi nhập file .docx.";
            return null;
        }
        dynamic? word = null;
        string output = Path.Combine(Path.GetTempPath(), $"qlpm-de-{Guid.NewGuid():N}.docx");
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
            error = "Microsoft Word không chuyển được file .doc: " + ex.Message + "\n\nHãy mở bằng Word, Lưu thành .docx rồi nhập lại.";
            return null;
        }
        finally
        {
            try { word?.Quit(false); } catch (COMException) { }
            if (word is not null) Marshal.FinalReleaseComObject(word);
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        _path = null;
        _paper = null;
        _items.Clear();
        FileText.Text = "Chưa chọn file.";
        FileText.ToolTip = null;
        RecognizeButton.IsEnabled = false;
        TitleBox.Text = "";
        GradeBox.Text = "";
        DurationBox.Text = "45";
        WarningText.Visibility = Visibility.Collapsed;
        Refresh();
    }

    // ───────────── Kiểm tra / sửa từng câu ─────────────

    private void Option_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not OptionVm o) return;
        o.Owner.Toggle(o.Index);
        Refresh();
    }

    private void DeleteQuestion_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not QuestionVm q) return;
        _items.Remove(q);
        Renumber();
        Refresh();
    }

    private void EditQuestion_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not QuestionVm vm) return;
        var single = vm.Question.Clone();
        single.Part = null;
        var f = new FormDialog(this, $"Sửa câu {vm.Number}", "Áp dụng", 720);
        var box = f.AddMultiline("Nội dung câu", ExamText.Format([single]).Trim(), 300);
        box.FontFamily = new FontFamily("Consolas");
        f.AddText("Giữ dạng như khi soạn đề: \"Câu N.\", A. B. C. D. (* trước đáp án đúng), a) b) c) d) cho Đúng/Sai (* trước ý đúng), \"Trả lời: …\" cho trả lời ngắn, \"Lời giải: …\" tùy chọn.", hint: true);
        ExamQuestion? result = null;
        f.Validate = () =>
        {
            var r = ExamText.Parse(box.Text, requireAnswers: false);
            if (r.Errors.Count > 0) return string.Join("\n", r.Errors.Take(4));
            if (r.Questions.Count != 1) return r.Questions.Count == 0 ? "Chưa có câu hỏi (bắt đầu bằng \"Câu 1.\")." : "Chỉ sửa được một câu ở đây; muốn thêm câu thì mở trình soạn đề.";
            result = r.Questions[0];
            return null;
        };
        if (f.ShowDialog() != true || result is null) return;
        result.Image = vm.Question.Image;
        result.Topic = vm.Question.Topic;
        result.Level = vm.Question.Level;
        result.Part = vm.Question.Part;
        int i = _items.IndexOf(vm);
        _items[i] = new QuestionVm(result) { Touched = true };
        Renumber();
        Refresh();
    }

    private void Renumber()
    {
        string? part = null;
        for (int i = 0; i < _items.Count; i++)
        {
            _items[i].Number = i + 1;
            _items[i].ShowPart = _items[i].Question.Part is { Length: > 0 } p && p != part;
            part = _items[i].Question.Part;
        }
        QuestionList.ItemsSource = null;
        QuestionList.ItemsSource = _items;
    }

    private void Meta_Changed(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (IsLoaded) Refresh();
    }

    /// <summary>Thống kê, nút Lưu, dòng trạng thái theo các câu hiện có.</summary>
    private void Refresh()
    {
        foreach (var i in _items) i.Update();
        int n = _items.Count, ok = _items.Count(i => i.Error is null);
        StatQuestions.Text = n == 0 ? "–" : n.ToString();
        StatAnswered.Text = n == 0 ? "–" : ok.ToString();
        StatKinds.Text = n == 0 ? "" : string.Join(" · ", new[] { (ExamQuestionKinds.Choice, "TN"), (ExamQuestionKinds.TrueFalse, "Đ/S"), (ExamQuestionKinds.ShortAnswer, "TLN") }
            .Select(k => (_items.Count(i => i.Question.Kind == k.Item1), k.Item2)).Where(x => x.Item1 > 0).Select(x => $"{x.Item2} {x.Item1}"));
        StatMissing.Text = n == 0 ? "" : ok == n ? "đủ đáp án" : $"{n - ok} câu cần sửa";
        StatMissing.Foreground = ok == n ? (Brush)FindResource("TextFillColorSecondaryBrush") : Brushes.Firebrick;
        StatHint.Text = _path is null ? "Chờ nạp file đề" : $"Tổng {ExamText.FormatPoints(Math.Round(_items.Sum(i => i.Question.Points), 2))} điểm";
        EmptyPanel.Visibility = n == 0 ? Visibility.Visible : Visibility.Collapsed;
        PreviewButton.IsEnabled = EditorButton.IsEnabled = n > 0;
        SaveButton.Content = AddToEditor ? $"Thêm {n} câu vào đề đang soạn" : $"Lưu thành đề mới ({n} câu)";
        SaveButton.IsEnabled = n > 0 && (AddToEditor || ok == n && TitleBox.Text.Trim().Length > 0);
        EditorButton.Visibility = AddToEditor ? Visibility.Collapsed : Visibility.Visible;
        StatusText.Text = n == 0 ? "" : ok < n ? $"Còn {n - ok} câu chưa có đáp án hoặc chưa hợp lệ (đánh dấu đỏ)." :
            TitleBox.Text.Trim().Length == 0 ? "Nhập tên đề để lưu." : "Đã kiểm tra xong, có thể lưu.";
    }

    /// <summary>Đề theo các ô thông tin và các câu hiện có.</summary>
    private ExamPaper Current()
    {
        var p = _paper?.Clone() ?? new ExamPaper();
        p.FilePath = null;
        p.Id = ClassBook.NewId();
        p.Title = TitleBox.Text.Trim();
        p.Subject = SubjectBox.Text.Trim();
        p.Grade = GradeBox.Text.Trim();
        p.DurationMinutes = int.TryParse(DurationBox.Text.Trim(), out int m) ? m : -1;
        p.Questions = _items.Select(i => i.Question.Clone()).ToList();
        return p;
    }

    private void Preview_Click(object sender, RoutedEventArgs e) =>
        new ExamPreviewWindow(Current(), null) { Owner = this }.ShowDialog();

    private void OpenEditor_Click(object sender, RoutedEventArgs e)
    {
        var editor = new ExamEditorWindow(_library, Current(), _subjects, _grades) { Owner = this };
        if (editor.ShowDialog() == true && editor.Saved is { } saved)
        {
            Saved = saved;
            DialogResult = true;
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (AddToEditor)
        {
            Imported = Current();
            DialogResult = true;
            return;
        }
        var p = Current();
        string? error;
        try { error = _library.Save(p); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { error = "Không ghi được file đề: " + ex.Message; }
        if (error is not null) { Warn(error); return; }
        Saved = p;
        DialogResult = true;
    }

    // ───────────── File mẫu, hướng dẫn ─────────────

    private void Template_Click(object sender, RoutedEventArgs e)
    {
        if (TemplateButton.ContextMenu is { } menu)
        {
            menu.PlacementTarget = TemplateButton;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }
    }

    private void TemplateItem_Click(object sender, RoutedEventArgs e)
    {
        bool word = (sender as FrameworkElement)?.Tag as string == "word";
        var dialog = new SaveFileDialog
        {
            Filter = word ? "Word (*.docx)|*.docx" : "Excel (*.xlsx)|*.xlsx",
            FileName = word ? "Mau-de-thi-Word.docx" : "Mau-soan-de-thi.xlsx",
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            if (word) ExamWord.Export(dialog.FileName, null, markAnswers: true, keyTable: true);
            else ExamExcel.Export(dialog.FileName, null);
            Process.Start(new ProcessStartInfo(dialog.FileName) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            Warn("Không ghi/mở được file (file có đang mở trong Word/Excel không?): " + ex.Message);
        }
    }

    private void Help_Click(object sender, RoutedEventArgs e) => MessageBox.Show(this,
        "WORD (.docx; .doc cần Microsoft Word)\n" +
        "• Dòng đầu (chữ đậm) là tên đề; dòng \"Môn: Tin học - Lớp 8 | Thời gian: 45 phút\" điền môn, lớp, phút.\n" +
        "• \"PHẦN I/II/III …\" chia phần. Mỗi câu bắt đầu bằng \"Câu 1.\".\n" +
        "• Nhiều lựa chọn: A. B. C. D. (mỗi phương án một dòng, hoặc nhiều phương án trên một dòng cách bằng Tab). Đáp án đúng tô ĐỎ hoặc gạch chân.\n" +
        "• Đúng/Sai: các ý a) b) c) d); ý ĐÚNG tô đỏ hoặc gạch chân.\n" +
        "• Trả lời ngắn: dòng \"Trả lời: 2048\" (nhiều đáp án cách bằng ;).\n" +
        "• \"Lời giải: …\" tùy chọn. Hình ảnh trong câu được giữ.\n" +
        "• Hoặc đặt \"BẢNG ĐÁP ÁN\" cuối đề: hàng Câu | 1 | 2 …, hàng Đáp án | B | ĐSĐS | 2048 … (bảng được ưu tiên).\n\n" +
        "EXCEL (.xlsx/.xls), trang CauHoi\n" +
        "• Dòng 1: Tên đề; dòng 2: Môn học, Thời gian (phút).\n" +
        "• Cột: STT | Loại câu (TN/DS/TLN) | Nội dung câu hỏi | Phương án A–D / Ý a–d | Đáp án đúng | Chuyên đề | Mức độ | Điểm riêng | Giải thích | Tệp ảnh.\n" +
        "• Đáp án: TN ghi A/B/C/D; DS ghi ĐSĐS; TLN ghi đáp án (nhiều đáp án cách bằng ;).\n" +
        "• Tệp ảnh: đặt file ảnh cạnh file Excel và ghi tên file vào cột.\n\n" +
        "Bấm \"File mẫu\" để lấy file mẫu đúng định dạng.",
        "Cách soạn đề để nhận dạng đúng", MessageBoxButton.OK, MessageBoxImage.Information);

    private void Warn(string text) => MessageBox.Show(this, text, Title, MessageBoxButton.OK, MessageBoxImage.Warning);

    // ───────────── Mô hình hiển thị ─────────────

    public sealed class QuestionVm : INotifyPropertyChanged
    {
        private static readonly Brush OkBack = Frozen(0x1A, 0x16, 0xA3, 0x4A), OkFore = Frozen(0xFF, 0x15, 0x80, 0x3D);
        private static readonly Brush BadBack = Frozen(0x1A, 0xDC, 0x26, 0x26), BadFore = Frozen(0xFF, 0xB9, 0x1C, 0x1C);
        private static readonly Brush WarnBack = Frozen(0x1F, 0xD9, 0x77, 0x06), WarnFore = Frozen(0xFF, 0xB4, 0x53, 0x09);
        private string? _answer;

        public QuestionVm(ExamQuestion q)
        {
            Question = q;
            _answer = q.Answer;
            Options = q.Choices.Select((c, i) => new OptionVm(this, i, c)).ToList();
            ImageSource = Decode(q.Image);
        }

        public ExamQuestion Question { get; }
        public int Number { get; set; }
        public bool ShowPart { get; set; }
        public bool Touched { get; set; }
        public List<OptionVm> Options { get; }
        public string Head => $"Câu {Number}.";
        public string KindLabel => ExamQuestionKinds.Label(Question.Kind);
        public string PointsText => ExamText.FormatPoints(Question.Points) + " điểm" + (Question.Level is { } l ? " · " + l : "") + (Question.Topic is { } t ? " · " + t : "");
        public string Text => Question.Text;
        public string? Part => Question.Part;
        public Visibility PartVisibility => ShowPart ? Visibility.Visible : Visibility.Collapsed;
        public ImageSource? ImageSource { get; }
        public Visibility ImageVisibility => ImageSource is null ? Visibility.Collapsed : Visibility.Visible;
        public Visibility AnswerVisibility => Question.Kind == ExamQuestionKinds.ShortAnswer ? Visibility.Visible : Visibility.Collapsed;
        public string ExplanationText => "Lời giải: " + Question.Explanation;
        public Visibility ExplanationVisibility => string.IsNullOrWhiteSpace(Question.Explanation) ? Visibility.Collapsed : Visibility.Visible;

        public string? Answer
        {
            get => _answer;
            set
            {
                _answer = value;
                Question.Answer = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
                Touched = true;
                Update();
            }
        }

        public string? Error { get; private set; }

        /// <summary>Đúng/Sai không ý nào Đúng: hợp lệ nhưng thường là file chưa tô đáp án.</summary>
        private bool AllFalse => Question.Kind == ExamQuestionKinds.TrueFalse && Question.Correct.Count == 0;

        public string StatusText => Error switch
        {
            null when AllFalse => "Tất cả ý đang là Sai – kiểm tra lại",
            null => "Đã có đáp án",
            _ when Question.Kind == ExamQuestionKinds.Choice && Question.Correct.Count == 0 => "Chưa có đáp án – bấm vào phương án đúng",
            _ when Question.Kind == ExamQuestionKinds.ShortAnswer && string.IsNullOrWhiteSpace(Question.Answer) => "Chưa có đáp án – gõ vào ô Đáp án",
            _ => char.ToUpper(Error[0]) + Error[1..],
        };
        public Brush StatusBackground => Error is not null ? BadBack : AllFalse ? WarnBack : OkBack;
        public Brush StatusForeground => Error is not null ? BadFore : AllFalse ? WarnFore : OkFore;

        /// <summary>Bấm một phương án: nhiều lựa chọn = thêm/bỏ đáp án đó (bấm nhiều phương án để có nhiều đáp án); Đúng/Sai = đổi Đ ↔ S của ý đó.</summary>
        public void Toggle(int index)
        {
            var c = Question.Correct;
            if (c.Contains(index)) c.Remove(index);
            else { c.Add(index); c.Sort(); }
            Touched = true;
            foreach (var o in Options) o.Changed();
        }

        public void Update()
        {
            Error = ExamText.CheckQuestion(Question);
            Changed(nameof(Error), nameof(StatusText), nameof(StatusBackground), nameof(StatusForeground));
        }

        private void Changed(params string[] names)
        {
            foreach (var n in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private static Brush Frozen(byte a, byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }

        private static BitmapSource? Decode(byte[]? bytes)
        {
            if (bytes is null) return null;
            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = new MemoryStream(bytes);
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch (Exception ex) when (ex is NotSupportedException or FileFormatException or InvalidOperationException) { return null; }
        }
    }

    public sealed class OptionVm(QuestionVm owner, int index, string text) : INotifyPropertyChanged
    {
        private static readonly Brush TrueBrush = Brushes.ForestGreen, FalseBrush = Brushes.SlateGray;
        public QuestionVm Owner { get; } = owner;
        public int Index { get; } = index;
        public string Text { get; } = text;
        private bool TrueFalse => Owner.Question.Kind == ExamQuestionKinds.TrueFalse;
        public string Label => TrueFalse ? $"{(char)('a' + Index)}) " : $"{(char)('A' + Index)}. ";
        public bool IsCorrect => Owner.Question.Correct.Contains(Index);
        public string Badge => TrueFalse ? (IsCorrect ? "Đúng" : "Sai") : "Đáp án";
        public Brush BadgeBackground => IsCorrect ? TrueBrush : FalseBrush;
        public Visibility BadgeVisibility => TrueFalse || IsCorrect ? Visibility.Visible : Visibility.Collapsed;
        public void Changed()
        {
            foreach (var n in new[] { nameof(IsCorrect), nameof(Badge), nameof(BadgeBackground), nameof(BadgeVisibility) })
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
