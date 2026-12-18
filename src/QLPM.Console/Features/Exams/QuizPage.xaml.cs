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
    }

    /// <summary>Cửa sổ theo dõi đang mở, theo mã bài (mỗi bài một cửa sổ).</summary>
    private static readonly Dictionary<string, QuizMonitorWindow> Monitors = new(StringComparer.Ordinal);

    private readonly QuizBook _book;
    private readonly IHost _host;
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _dirty = true;

    public sealed record Row(string Machine, string Student, string Answered, string Status, string Score);

    public QuizPage(QuizBook book, IHost host)
    {
        InitializeComponent();
        _book = book;
        _host = host;
        TitleInput.Text = $"Kiểm tra {DateTime.Now:dd/MM}";
        QuizText.Text = "Câu 1: Thủ đô của Việt Nam là?\nA. Huế\n*B. Hà Nội\nC. Đà Nẵng\n\nCâu 2: Chọn các số nguyên tố (2 điểm)\n*A. 2\n*B. 3\nC. 4\n";
        ReloadRecords(null);
        _book.ResultChanged += OnResult;
        _refresh.Tick += (_, _) => { if (_dirty) Refresh(); };
        _refresh.Start();
        Closed += (_, _) => { _book.ResultChanged -= OnResult; _refresh.Stop(); };
    }

    private void OnResult(QuizRecord record, QuizResult result) => _dirty = true; // gom cập nhật mỗi giây

    /// <summary>"Dùng tổ chức thi" từ Thư viện đề: điền tên, thời lượng, câu hỏi (đã chuyển sang dạng thi được).</summary>
    public void LoadExam(ExamPaper paper)
    {
        var (key, warnings) = ExamLibrary.ToQuiz(paper);
        ExamMode.IsChecked = true;
        TitleInput.Text = paper.Title.Length > 100 ? paper.Title[..100] : paper.Title;
        DurationInput.Text = paper.DurationMinutes.ToString();
        QuizText.Text = QLPM.Core.Classroom.QuizText.Format(key);
        ErrorText.Text = key.Count == 0 ? "Đề không có câu nào thi được trên máy học sinh ở bản này." : string.Join("\n", warnings);
    }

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
        var parsed = QLPM.Core.Classroom.QuizText.Parse(QuizText.Text, requireAnswers: !Poll);
        if (parsed.Errors.Count > 0) { ErrorText.Text = string.Join("\n", parsed.Errors.Take(5)); return; }
        if (Poll && parsed.Questions.Count != 1) { ErrorText.Text = "Bình chọn chỉ có một câu."; return; }
        int duration = int.TryParse(DurationInput.Text.Trim(), out int d) ? d : -1;
        var args = new QuizStartArgs(StreamIds.New(), TitleInput.Text.Trim(), parsed.Questions.Select(q => q.Question).ToList(),
            Poll ? QuizModes.Poll : QuizModes.Exam, Poll ? 0 : duration, ShuffleQ.IsChecked == true, ShuffleC.IsChecked == true, ShowScore.IsChecked == true,
            !Poll && StrictCheck.IsChecked == true ? new ExamLockdown(BlockWeb: BlockWebCheck.IsChecked == true) : null);
        string? error = args.Validate();
        if (error is not null)
        {
            ErrorText.Text = error switch { "bad-title" => "Hãy đặt tên.", "bad-duration" => "Thời gian: 1–300 phút.", _ => error };
            return;
        }
        var machines = _host.QuizTargets();
        if (machines.Count == 0) { ErrorText.Text = "Không có máy nào trực tuyến."; return; }
        string what = Poll ? "bình chọn" : $"bài thi {parsed.Questions.Count} câu, {duration} phút";
        if (args.Lockdown is { } lockdown)
            what += " ở chế độ NGHIÊM NGẶT (máy HS sẽ đóng trình duyệt, chat, Task Manager…" + (lockdown.BlockWeb ? "; chặn Internet cả phòng đến khi thu bài" : "") + ")";
        if (MessageBox.Show(OwnerWindow!, $"Bắt đầu {what} trên {machines.Count} máy?", "Thi trắc nghiệm / Bình chọn", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        StartButton.IsEnabled = false;
        try
        {
            int ok = await _host.StartQuizAsync(args, parsed.Questions, machines);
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
            return new Row(m, r.StudentName, $"{r.Answers.Count}/{total}", status, score);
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
