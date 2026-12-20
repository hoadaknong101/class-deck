using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using QLPM.Core.Classroom;
using QLPM.Core.Protocol;
using QLPM.Console.Features.Classroom;
using QLPM.Console.Shell;

namespace QLPM.Console.Features.Exams;

/// <summary>Soạn đề (văn bản), mở bài thi/bình chọn trên các máy, theo dõi kết quả trực tiếp, kết thúc, xuất CSV.</summary>
public partial class QuizPage : HostedPage
{
    public interface IHost
    {
        /// <summary>Máy sẽ nhận: đang chọn, hoặc mọi máy trực tuyến.</summary>
        IReadOnlyList<string> QuizTargets();
        Task<int> StartQuizAsync(QuizStartArgs args, List<QuizKeyQuestion> key, IReadOnlyList<string> machines);
        Task StopQuizAsync(QuizRecord record);
        /// <summary>Hàng máy trên Phòng máy (ảnh màn hình, kết nối, giơ tay); null nếu máy không còn trong phòng.</summary>
        StudentRow? RowFor(string machine);
        /// <summary>Mở cửa sổ xem / điều khiển một máy.</summary>
        void ControlMachine(string machine);
        /// <summary>Các lớp có học sinh được xếp máy trong phòng đang mở: tên lớp → máy (đang trực tuyến).</summary>
        IReadOnlyList<(string ClassName, IReadOnlyList<string> Machines)> ClassTargets();
        /// <summary>Máy trong danh sách chưa có khả năng <paramref name="cap"/> (bản Học sinh cũ).</summary>
        IReadOnlyList<string> MachinesWithout(IEnumerable<string> machines, string cap);
        /// <summary>Ghi chú trên ô máy ở Phòng máy (vd. "cần cài lại").</summary>
        void NoteMachine(string machine, string text);
    }

    /// <summary>Cửa sổ theo dõi đang mở, theo mã bài (mỗi bài một cửa sổ).</summary>
    private static readonly Dictionary<string, QuizMonitorWindow> Monitors = new(StringComparer.Ordinal);

    private readonly QuizBook _book;
    private readonly IHost _host;
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _dirty = true;
    /// <summary>Đề lấy từ Thư viện đề thi (null: soạn bằng văn bản).</summary>
    private ExamPaper? _loaded;

    public sealed record Row(string Machine, string Student, string Answered, string Status, string Score);

    public QuizPage(QuizBook book, IHost host)
    {
        InitializeComponent();
        _book = book;
        _host = host;
        TitleInput.Text = $"Kiểm tra {DateTime.Now:dd/MM}";
        QuizText.Text = "Câu 1: Thủ đô của Việt Nam là?\nA. Huế\n*B. Hà Nội\nC. Đà Nẵng\n\nCâu 2: Chọn các số nguyên tố (2 điểm)\n*A. 2\n*B. 3\nC. 4\n";
        ReloadRecords(null);
        FillTargets();
        Loaded += (_, _) => FillTargets();
        _book.ResultChanged += OnResult;
        _refresh.Tick += (_, _) => { if (_dirty) Refresh(); };
        _refresh.Start();
        Closed += (_, _) => { _book.ResultChanged -= OnResult; _refresh.Stop(); };
    }

    private void OnResult(QuizRecord record, QuizResult result) => _dirty = true; // gom cập nhật mỗi giây

    /// <summary>"Tổ chức thi" từ Thư viện đề: thi nguyên đề (đủ dạng câu, ảnh, công thức, cách chấm Đúng/Sai của đề).</summary>
    public void LoadExam(ExamPaper paper)
    {
        _loaded = paper;
        ExamMode.IsChecked = true;
        PollMode.IsEnabled = false;
        TitleInput.Text = paper.Title.Length > 100 ? paper.Title[..100] : paper.Title;
        DurationInput.Text = paper.DurationMinutes.ToString();
        LoadedTitle.Text = paper.Title;
        LoadedInfo.Text = ExamPaper.Summary(paper.Questions)
            + (paper.Count(ExamQuestionKinds.TrueFalse) > 0 ? " · Đ/S: " + TrueFalseScoring.Label(paper.TrueFalseScoring) : "");
        LoadedPanel.Visibility = Visibility.Visible;
        QuizText.Text = ExamText.Format(paper.Questions);
        QuizText.IsReadOnly = true;
        QuizText.Opacity = 0.75;
        OpenButton.IsEnabled = false;
        FormatHint.Text = "Đề từ Thư viện đề thi (chỉ xem). Sửa đề ở Thư viện đề thi → Sửa đề, rồi bấm Tổ chức thi lại.";
        ShuffleC.ToolTip = "Đảo phương án của các câu cho phép đảo (đặt ở trình soạn đề)";
        ErrorText.Text = paper.Questions.Count(q => ExamText.CheckQuestion(q) is not null) is > 0 and var bad ? $"{bad} câu chưa có đáp án: sửa ở Thư viện đề thi trước khi thi." : "";
        FillTargets();
    }

    private void Unload_Click(object sender, RoutedEventArgs e)
    {
        _loaded = null;
        LoadedPanel.Visibility = Visibility.Collapsed;
        PollMode.IsEnabled = true;
        QuizText.IsReadOnly = false;
        QuizText.Opacity = 1;
        QuizText.Text = "";
        OpenButton.IsEnabled = true;
        FormatHint.Text = "Mỗi câu gồm một dòng câu hỏi rồi các dòng A. B. C. …  Thêm * trước đáp án đúng; ghi \"(2 điểm)\" sau câu hỏi để đặt điểm.";
        ErrorText.Text = "";
    }

    private sealed record Target(string? ClassName, string Text) { public override string ToString() => Text; }

    /// <summary>Máy làm bài: máy đang chọn (hoặc mọi máy trực tuyến), hoặc các máy đã xếp cho một lớp.</summary>
    private void FillTargets()
    {
        string? old = (TargetBox.SelectedItem as Target)?.ClassName;
        TargetBox.Items.Clear();
        TargetBox.Items.Add(new Target(null, "Máy đang chọn (không chọn máy nào: mọi máy trực tuyến)"));
        foreach (var (name, machines) in _host.ClassTargets())
            TargetBox.Items.Add(new Target(name, $"Lớp {name} – {machines.Count} máy trực tuyến đã xếp chỗ"));
        TargetBox.SelectedItem = TargetBox.Items.OfType<Target>().FirstOrDefault(t => t.ClassName == old) ?? TargetBox.Items[0];
    }

    private IReadOnlyList<string> Targets() =>
        (TargetBox.SelectedItem as Target)?.ClassName is { } cls
            ? _host.ClassTargets().FirstOrDefault(t => string.Equals(t.ClassName, cls, StringComparison.OrdinalIgnoreCase)).Machines ?? []
            : _host.QuizTargets();
    private bool Poll => PollMode.IsChecked == true;

    private void Mode_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        ExamOptions.IsEnabled = DurationPanel.IsEnabled = !Poll;
        if (Poll && QuizText.Text.Contains('*'))
        {
            TitleInput.Text = "Bình chọn";
            QuizText.Text = "Bạn hiểu bài hôm nay đến mức nào?\nA. Hiểu hết\nB. Hiểu phần lớn\nC. Còn nhiều chỗ chưa hiểu\n";
        }
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Văn bản (*.txt)|*.txt|Tất cả|*.*" };
        if (dialog.ShowDialog(OwnerWindow) != true) return;
        QuizText.Text = File.ReadAllText(dialog.FileName);
        TitleInput.Text = Path.GetFileNameWithoutExtension(dialog.FileName);
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = "";
        List<QuizKeyQuestion> key;
        var warnings = new List<string>();
        if (_loaded is { } paper)
        {
            if (paper.Questions.FirstOrDefault(q => ExamText.CheckQuestion(q) is not null) is { } bad)
            {
                ErrorText.Text = $"Câu {paper.Questions.IndexOf(bad) + 1} {ExamText.CheckQuestion(bad)}";
                return;
            }
            List<string> w;
            (key, w) = ExamLibrary.ToQuiz(paper, ExamImages.Shrink);
            warnings.AddRange(w);
            // câu không cho đảo phương án: xáo phương án tắt cho cả bài nếu có câu như vậy (máy HS xáo theo cả bài)
            if (ShuffleC.IsChecked == true && paper.Questions.Any(q => !q.Shuffle && ExamQuestionKinds.IsChoiceLike(q.Kind)))
                warnings.Add("Có câu không cho đảo phương án nên bài này giữ nguyên thứ tự phương án.");
        }
        else
        {
            var parsed = QLPM.Core.Classroom.QuizText.Parse(QuizText.Text, requireAnswers: !Poll);
            if (parsed.Errors.Count > 0) { ErrorText.Text = string.Join("\n", parsed.Errors.Take(5)); return; }
            if (Poll && parsed.Questions.Count != 1) { ErrorText.Text = "Bình chọn chỉ có một câu."; return; }
            key = parsed.Questions;
        }
        bool shuffleChoices = ShuffleC.IsChecked == true && !(_loaded?.Questions.Any(q => !q.Shuffle && ExamQuestionKinds.IsChoiceLike(q.Kind)) ?? false);
        int duration = int.TryParse(DurationInput.Text.Trim(), out int d) ? d : -1;
        var args = new QuizStartArgs(StreamIds.New(), TitleInput.Text.Trim(), key.Select(q => q.Question).ToList(),
            Poll ? QuizModes.Poll : QuizModes.Exam, Poll ? 0 : duration, ShuffleQ.IsChecked == true, shuffleChoices, ShowScore.IsChecked == true,
            !Poll && StrictCheck.IsChecked == true ? new ExamLockdown(BlockWeb: BlockWebCheck.IsChecked == true) : null);
        string? error = args.Validate();
        if (error is not null)
        {
            ErrorText.Text = error switch
            {
                "bad-title" => "Hãy đặt tên.", "bad-duration" => "Thời gian: 1–300 phút.",
                "too-many-images" or "bad-image" => "Đề có quá nhiều ảnh / ảnh quá lớn để gửi một lần: bớt ảnh hoặc dùng ảnh nhỏ hơn.",
                "bad-math" => "Có công thức quá dài hoặc dùng lệnh không được phép.",
                _ => error,
            };
            return;
        }
        var machines = Targets().ToList();
        if (machines.Count == 0)
        {
            ErrorText.Text = (TargetBox.SelectedItem as Target)?.ClassName is { } c ? $"Lớp {c} chưa có máy nào trực tuyến được xếp chỗ." : "Không có máy nào trực tuyến.";
            return;
        }
        // máy bản Học sinh cũ không hiểu câu Đúng/Sai, trả lời ngắn, ảnh, công thức: báo rõ để cài lại
        if (args.Questions.Any(q => q.NeedsRichQuiz))
        {
            var old = _host.MachinesWithout(machines, AgentCaps.RichQuiz);
            if (old.Count > 0)
            {
                foreach (var m in old) _host.NoteMachine(m, "Cần cài lại bản Học sinh mới để thi đề này");
                string list = string.Join(", ", old.Take(12)) + (old.Count > 12 ? $" và {old.Count - 12} máy khác" : "");
                if (old.Count == machines.Count)
                {
                    MessageBox.Show(OwnerWindow!, $"Tất cả {old.Count} máy đang dùng bản QLPM Học sinh cũ, không hiện được câu Đúng/Sai, trả lời ngắn, ảnh hoặc công thức của đề này.\n\n" +
                        "Hãy cài lại bộ cài QLPM Học sinh mới trên các máy (chạy QLPM-HocSinh-Setup), rồi tổ chức thi lại.", "Cần cài lại máy học sinh", MessageBoxButton.OK, MessageBoxImage.Warning);
                    ErrorText.Text = "Các máy cần cài lại bản Học sinh mới.";
                    return;
                }
                if (MessageBox.Show(OwnerWindow!, $"{old.Count} máy dùng bản QLPM Học sinh cũ, không làm được đề này: {list}.\n\n" +
                        "Cài lại bộ cài QLPM Học sinh mới trên các máy đó. Vẫn thi trên các máy còn lại?", "Cần cài lại máy học sinh",
                        MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                machines = machines.Except(old, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }
        string what = Poll ? "bình chọn" : $"bài thi {key.Count} câu, {duration} phút";
        if (args.Lockdown is { } lockdown)
            what += " ở chế độ NGHIÊM NGẶT (máy HS sẽ đóng trình duyệt, chat, Task Manager…" + (lockdown.BlockWeb ? "; chặn Internet cả phòng đến khi thu bài" : "") + ")";
        string target = (TargetBox.SelectedItem as Target)?.ClassName is { } cls ? $" của lớp {cls}" : "";
        string notes = warnings.Count > 0 ? "\n\nLưu ý:\n• " + string.Join("\n• ", warnings) : "";
        if (MessageBox.Show(OwnerWindow!, $"Bắt đầu {what} trên {machines.Count} máy{target}?{notes}", "Thi trắc nghiệm / Bình chọn", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        StartButton.IsEnabled = false;
        try
        {
            int ok = await _host.StartQuizAsync(args, key, machines);
            ErrorText.Text = ok < machines.Count ? $"{machines.Count - ok} máy không mở được (xem nhật ký)." : "";
            ReloadRecords(args.Id);
            if (ok > 0) OpenMonitor(args.Id);
        }
        finally { StartButton.IsEnabled = true; }
    }
    private sealed record Item(string Id, string Text) { public override string ToString() => Text; }

    private void ReloadRecords(string? select)
    {
        RecordBox.Items.Clear();
        foreach (var r in _book.All)
            RecordBox.Items.Add(new Item(r.Args.Id, $"{(r.Args.Mode == QuizModes.Poll ? "🗳" : "📝")} {r.Args.Title} — {r.StartedAt.ToLocalTime():HH:mm dd/MM}{(r.StoppedAt is null ? " (đang mở)" : "")}"));
        int index = select is null ? 0 : _book.All.ToList().FindIndex(r => r.Args.Id == select);
        if (RecordBox.Items.Count > 0) RecordBox.SelectedIndex = Math.Max(0, index);
    }

    private QuizRecord? Current => RecordBox.SelectedItem is Item item ? _book.Get(item.Id) : null;

    private void Record_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => Refresh();

    private void Refresh()
    {
        _dirty = false;
        var record = Current;
        StopButton.IsEnabled = record is { StoppedAt: null };
        MonitorButton.IsEnabled = record is not null;
        if (record is null) { Grid.ItemsSource = null; SummaryText.Text = ""; return; }
        bool poll = record.Args.Mode == QuizModes.Poll;
        int total = record.Key.Count;
        var machines = record.Machines.Concat(record.Results.Keys).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(m => m, StringComparer.OrdinalIgnoreCase);
        var rows = machines.Select(m =>
        {
            if (!record.Results.TryGetValue(m, out var r)) return new Row(m, "", "", "chưa làm", "");
            string status = r.Final ? $"✔ đã nộp {r.UpdatedAt.ToLocalTime():HH:mm}" : "đang làm";
            string score = poll ? string.Join(" ", r.Answers.Values.SelectMany(a => a).Select(i => (char)('A' + i)))
                : r.Score is { } s ? $"{s:0.##}/{r.Max:0.##} ({r.Correct}/{total} câu đúng)" : "";
            return new Row(m, r.StudentName, $"{r.AnsweredCount}/{total}", status, score);
        }).ToList();
        Grid.ItemsSource = rows;
        int submitted = record.Results.Values.Count(r => r.Final);
        var finals = record.Results.Values.Where(r => r.Final && r.Score is not null).ToList();
        SummaryText.Text = $"{submitted}/{rows.Count} máy đã nộp" +
                           (finals.Count > 0 ? $" · điểm TB {finals.Average(r => r.Score!.Value):0.##}/{finals[0].Max:0.##}" : "") +
                           (record.StoppedAt is null ? (record.Args.Mode == QuizModes.Exam ? $" · hết giờ lúc {record.StartedAt.AddMinutes(record.Args.DurationMinutes).ToLocalTime():HH:mm}" : "") : " · đã kết thúc");

    }

    private static string Shorten(string s, int max) => (s.Length <= max ? s : s[..(max - 1)] + "…").Replace('\n', ' ');

    private async void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } record || record.StoppedAt is not null) return;
        if (MessageBox.Show(OwnerWindow!, "Kết thúc và thu bài? Máy học sinh sẽ nộp ngay phần đã làm.", "Thi trắc nghiệm / Bình chọn", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        StopButton.IsEnabled = false;
        await _host.StopQuizAsync(record);
        ReloadRecords(record.Args.Id);
    }

    private void Monitor_Click(object sender, RoutedEventArgs e)
    {
        if (Current is { } record) OpenMonitor(record.Args.Id);
    }

    private void OpenMonitor(string quizId)
    {
        if (Monitors.TryGetValue(quizId, out var existing))
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }
        var window = new QuizMonitorWindow(_book, _host, quizId) { Owner = OwnerWindow };
        Monitors[quizId] = window;
        window.Closed += (_, _) => Monitors.Remove(quizId);
        window.Show();
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } record) return;
        var dialog = new SaveFileDialog
        {
            Filter = "CSV (Excel)|*.csv",
            FileName = AssignmentLimits.SafeFolderName(record.Args.Title, "ket-qua") + $" {record.StartedAt.ToLocalTime():yyyyMMdd-HHmm}.csv",
        };
        if (dialog.ShowDialog(OwnerWindow) != true) return;
        File.WriteAllText(dialog.FileName, QuizBook.ToCsv(record), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }
}
