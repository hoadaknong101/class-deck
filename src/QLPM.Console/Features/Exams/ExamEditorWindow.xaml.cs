using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using QLPM.Core.Classroom;

namespace QLPM.Console.Features.Exams;

/// <summary>
/// Soạn / sửa một đề: thông tin đề + nội dung dạng văn bản (3 dạng câu), xem ngay danh sách câu đã đọc và lỗi.
/// Ảnh, chuyên đề, mức độ của câu (nhập từ Word/Excel) được giữ theo nội dung câu hỏi.
/// </summary>
public partial class ExamEditorWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly ExamLibrary _library;
    private readonly ExamPaper _paper;
    private readonly DispatcherTimer _parseTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private ExamText.ParseResult? _parsed;

    public sealed record PreviewItem(string Head, string Text, string Detail);

    public ExamEditorWindow(ExamLibrary library, ExamPaper paper, IEnumerable<string> subjects, IEnumerable<string> grades, IReadOnlyList<string>? importWarnings = null)
    {
        InitializeComponent();
        _library = library;
        _paper = paper;
        Title = paper.FilePath is null ? "Soạn đề mới" : $"Sửa đề – {paper.Title}";
        TitleBox.Text = paper.Title;
        foreach (var s in subjects.Concat(["Tin học", "Công nghệ"]).Distinct(StringComparer.OrdinalIgnoreCase)) SubjectBox.Items.Add(s);
        SubjectBox.Text = paper.Subject;
        foreach (var g in grades) GradeBox.Items.Add(g);
        GradeBox.Text = paper.Grade;
        DurationBox.Text = paper.DurationMinutes.ToString(CultureInfo.InvariantCulture);
        Editor.Text = paper.Questions.Count > 0 ? ExamText.Format(paper.Questions) : "PHẦN I. Câu trắc nghiệm nhiều phương án lựa chọn\n\nCâu 1. \nA. \nB. \nC. \nD. \n";
        _parseTimer.Tick += (_, _) => { _parseTimer.Stop(); Reparse(); };
        Reparse();
        if (importWarnings is { Count: > 0 })
            StatusText.Text = $"Khi nhập có {importWarnings.Count} lưu ý: " + string.Join(" · ", importWarnings.Take(3)) + (importWarnings.Count > 3 ? " …" : "");
        Loaded += (_, _) => (string.IsNullOrWhiteSpace(TitleBox.Text) ? (UIElement)TitleBox : Editor).Focus();
    }

    /// <summary>Đề đã lưu (null nếu Hủy).</summary>
    public ExamPaper? Saved { get; private set; }

    private void Editor_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        _parseTimer.Stop();
        _parseTimer.Start();
    }

    private void Reparse()
    {
        _parsed = ExamText.Parse(Editor.Text);
        CarryOverExtras(_parsed.Questions);
        var q = _parsed.Questions;
        int n = 0;
        PreviewList.ItemsSource = q.Select(x =>
        {
            n++;
            string detail = ExamQuestionKinds.Label(x.Kind) + " · " + ExamText.FormatPoints(x.Points) + " đ · Đáp án: " + ExamText.AnswerText(x)
                            + (x.Image is not null ? " · có ảnh" : "") + (x.Level is { } l ? " · " + l : "");
            return new PreviewItem($"Câu {n}. ", x.Text.Length > 140 ? x.Text[..140] + "…" : x.Text, detail);
        }).ToList();
        double max = Math.Round(q.Sum(x => x.Points), 2);
        SummaryText.Text = $"{q.Count} câu: {q.Count(x => x.Kind == ExamQuestionKinds.Choice)} nhiều lựa chọn, {q.Count(x => x.Kind == ExamQuestionKinds.TrueFalse)} Đúng/Sai, " +
                           $"{q.Count(x => x.Kind == ExamQuestionKinds.ShortAnswer)} trả lời ngắn · tổng {ExamText.FormatPoints(max)} điểm";
        ErrorText.Text = string.Join("\n", _parsed.Errors.Take(6)) + (_parsed.Errors.Count > 6 ? $"\n… và {_parsed.Errors.Count - 6} lỗi khác" : "");
        ErrorText.Visibility = _parsed.Errors.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Giữ ảnh / chuyên đề / mức độ của câu cũ có cùng nội dung câu hỏi (sửa văn bản không làm mất ảnh).</summary>
    private void CarryOverExtras(List<ExamQuestion> questions)
    {
        var pool = _paper.Questions.Where(o => o.Image is not null || o.Topic is not null || o.Level is not null).ToList();
        foreach (var q in questions)
        {
            var match = pool.FirstOrDefault(o => o.Text == q.Text);
            if (match is null) continue;
            pool.Remove(match);
            q.Image = match.Image;
            q.Topic = match.Topic;
            q.Level = match.Level;
        }
    }

    private void Insert_Click(object sender, RoutedEventArgs e)
    {
        int next = (_parsed?.Questions.Count ?? 0) + 1;
        string snippet = ((sender as FrameworkElement)?.Tag as string) switch
        {
            "part" => "PHẦN II. Câu trắc nghiệm đúng sai\n",
            "truefalse" => $"Câu {next}. \n*a) \nb) \n*c) \nd) \n",
            "short" => $"Câu {next}. \nTrả lời: \n",
            _ => $"Câu {next}. \nA. \n*B. \nC. \nD. \n",
        };
        int at = Editor.CaretIndex;
        string text = Editor.Text;
        // chèn sau dòng đang đứng, cách câu trước một dòng trống
        int nl = text.IndexOf('\n', Math.Min(at, text.Length));
        int lineStart = text.Length == 0 ? 0 : nl < 0 ? text.Length : nl + 1;
        string before = text[..lineStart];
        if (before.Length > 0) snippet = (before.EndsWith("\n\n") ? "" : before.EndsWith('\n') ? "\n" : "\n\n") + snippet;
        Editor.Text = text.Insert(lineStart, snippet);
        Editor.CaretIndex = lineStart + snippet.IndexOf(". ", StringComparison.Ordinal) + 2;
        Editor.Focus();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        _parseTimer.Stop();
        Reparse();
        if (_parsed!.Errors.Count > 0)
        {
            MessageBox.Show(this, "Còn lỗi trong nội dung đề:\n\n" + string.Join("\n", _parsed.Errors.Take(8)), "Soạn đề", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!int.TryParse(DurationBox.Text.Trim(), out int minutes)) minutes = -1;
        var p = _paper.Clone();
        p.Title = TitleBox.Text.Trim();
        p.Subject = SubjectBox.Text.Trim();
        p.Grade = GradeBox.Text.Trim();
        p.DurationMinutes = minutes;
        p.Questions = _parsed.Questions;
        string? error;
        try { error = _library.Save(p); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { error = "Không ghi được tệp đề: " + ex.Message; }
        if (error is not null)
        {
            MessageBox.Show(this, error, "Soạn đề", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        Saved = p;
        DialogResult = true;
    }
}
