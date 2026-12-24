using System.Collections.ObjectModel;
using QLPM.Ui;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using QLPM.Core.Classroom;
using Wpf.Ui.Controls;
using QLPM.Console.Common;

namespace QLPM.Console.Features.Exams;

/// <summary>
/// Cửa sổ theo dõi một bài thi / bình chọn đang mở: đồng hồ đếm ngược, số máy đã nộp, ảnh màn hình và tiến độ từng HS,
/// thống kê từng câu. Thu bài, xuất kết quả, điều khiển một máy ngay từ đây. Cập nhật mỗi giây.
/// </summary>
public partial class QuizMonitorWindow : FluentWindow
{
    private readonly QuizBook _book;
    private readonly QuizPage.IHost _host;
    private readonly string _quizId;
    private readonly ObservableCollection<MonitorCard> _cards = [];
    private readonly Dictionary<string, MonitorCard> _byMachine = new(StringComparer.OrdinalIgnoreCase);
    private readonly ICollectionView _view;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private string _filter = "all";

    public QuizMonitorWindow(QuizBook book, QuizPage.IHost host, string quizId)
    {
        InitializeComponent();
        _book = book;
        _host = host;
        _quizId = quizId;
        _view = CollectionViewSource.GetDefaultView(_cards);
        _view.Filter = o => o is MonitorCard c && Matches(c);
        Cards.ItemsSource = _view;
        _timer.Tick += (_, _) => Tick();
        Loaded += (_, _) => { Refresh(); _timer.Start(); };
        Closed += (_, _) => _timer.Stop();
    }

    public string QuizId => _quizId;

    private QuizRecord? Record => _book.Get(_quizId);

    // Câu trả lời, kết nối, giơ tay, đồng hồ: cập nhật đủ mỗi giây (vài chục máy, rẻ), không cần nghe từng sự kiện.
    private void Tick() => Refresh();

    private bool Matches(MonitorCard c) => _filter switch
    {
        "working" => c.State == MonitorState.Working,
        "submitted" => c.State == MonitorState.Submitted,
        "attention" => c.State is MonitorState.Waiting or MonitorState.Offline or MonitorState.Missed || c.HandRaised || c.HasViolations,
        _ => true,
    };

    private void Refresh()
    {
        if (Record is not { } record) { Close(); return; }
        bool poll = record.Args.Mode == QuizModes.Poll;
        bool stopped = record.StoppedAt is not null;
        int total = record.Key.Count;
        var now = DateTimeOffset.UtcNow;

        // ── Thẻ từng máy ──
        // máy HS đã bỏ để sang máy khác thì không theo dõi nữa
        var machines = record.Machines.Concat(record.Results.Keys).Where(m => !record.Transferred.ContainsKey(m)).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase).ToList();
        bool regroup = false;
        foreach (var m in machines)
        {
            if (!_byMachine.TryGetValue(m, out var card))
            {
                card = new MonitorCard(m, _host.RowFor(m));
                _byMachine[m] = card;
                _cards.Add(card);
                regroup = true;
            }
            var row = card.Row = _host.RowFor(m);
            bool online = row?.Online == true;
            record.Results.TryGetValue(m, out var r);
            var old = (card.State, card.HandRaised, card.Violations);
            card.HandRaised = row?.HandRaised == true;
            card.Violations = record.Violations(m);
            if (card.HasViolations)
                card.ViolationText = string.Join("\n", record.Events
                    .Where(e => string.Equals(e.Machine, m, StringComparison.OrdinalIgnoreCase) && ExamEventKinds.IsViolation(e.Kind))
                    .TakeLast(8).Select(e => $"{e.At.ToLocalTime():HH:mm:ss}  {e.Text}"));
            card.Student = record.Joined.GetValueOrDefault(m) ?? (r is { StudentName.Length: > 0 } ? r.StudentName : null) ?? row?.StudentName ?? (row?.UserName is { Length: > 0 } u ? u : "—");
            int answered = r?.AnsweredCount ?? 0;
            card.Progress = total == 0 ? 0 : (double)answered / total;
            card.AnsweredText = poll ? (answered > 0 ? "đã chọn" : "") : $"{answered}/{total} câu";
            if (r is { Final: true })
            {
                card.State = MonitorState.Submitted;
                card.StatusText = (poll ? "Đã chọn " : "Đã nộp ") + r.UpdatedAt.ToLocalTime().ToString("HH:mm");
                card.ScoreText = poll ? string.Join(" ", r.Answers.Values.SelectMany(a => a).Select(i => (char)('A' + i)))
                    : r.Score is { } s ? $"{s:0.##}/{r.Max:0.##}" : "";
                card.Progress = 1;
            }
            else if (stopped)
            {
                card.State = MonitorState.Missed;
                card.StatusText = "Không nộp";
                card.ScoreText = "";
            }
            else if (!online)
            {
                card.State = MonitorState.Offline;
                card.StatusText = "Mất kết nối";
                card.ScoreText = "";
            }
            else if (r is not null)
            {
                card.State = MonitorState.Working;
                card.StatusText = poll ? "Đang chọn" : "Đang làm";
                card.ScoreText = "";
            }
            else
            {
                card.State = MonitorState.Waiting;
                card.StatusText = "Chưa vào bài";
                card.ScoreText = "";
            }
            if (old != (card.State, card.HandRaised, card.Violations)) regroup = true;
        }
        if (regroup) _view.Refresh();

        // ── Số liệu tổng ──
        int count = _cards.Count;
        int submitted = _cards.Count(c => c.State == MonitorState.Submitted);
        int working = _cards.Count(c => c.State == MonitorState.Working);
        int waiting = _cards.Count(c => c.State == MonitorState.Waiting);
        int offline = _cards.Count(c => c.State is MonitorState.Offline or MonitorState.Missed);
        var hands = _cards.Where(c => c.HandRaised).ToList();
        int attention = _cards.Count(c => c.State is MonitorState.Waiting or MonitorState.Offline or MonitorState.Missed || c.HandRaised || c.HasViolations);

        SubmittedValue.Text = $"{submitted}/{count}";
        SubmittedLabel.Text = poll ? "Đã bình chọn" : "Đã nộp bài";
        WorkingValue.Text = working.ToString();
        WorkingLabel.Text = poll ? "Đã chọn, chưa gửi" : "Đang làm bài";
        AttentionValue.Text = attention.ToString();
        AttentionLabel.Text = stopped ? "Không nộp / cần chú ý" : $"Chưa vào bài {waiting} · mất kết nối {offline}";

        if (poll)
        {
            FourthIcon.Symbol = SymbolRegular.Star24;
            var tally = QuizBook.Tally(record)[0];
            int best = tally.Length == 0 ? -1 : Array.IndexOf(tally, tally.Max());
            int votes = tally.Sum();
            FourthValue.Text = votes == 0 ? "—" : $"{(char)('A' + best)} · {(double)tally[best] / Math.Max(1, submitted + working):0%}";
            FourthLabel.Text = votes == 0 ? "Chưa có lượt chọn" : "Lựa chọn dẫn đầu";
        }
        else
        {
            FourthIcon.Symbol = SymbolRegular.Trophy24;
            var finals = record.Results.Values.Where(x => x.Final && x.Score is not null).ToList();
            double max = record.Key.Sum(k => k.Question.Points);
            FourthValue.Text = finals.Count == 0 ? "—" : $"{finals.Average(x => x.Score!.Value):0.#}/{max:0.##}";
            FourthLabel.Text = finals.Count == 0 ? "Điểm trung bình (chưa ai nộp)"
                : $"Điểm trung bình · cao nhất {finals.Max(x => x.Score!.Value):0.##}";
        }

        SubmittedCol.Width = new GridLength(submitted, GridUnitType.Star);
        WorkingCol.Width = new GridLength(working, GridUnitType.Star);
        RestCol.Width = new GridLength(Math.Max(count == 0 ? 1 : 0, count - submitted - working), GridUnitType.Star);
        PercentText.Text = count == 0 ? "" : $"{(double)submitted / count:0%} " + (poll ? "đã bình chọn" : "đã nộp");

        FilterAll.Text = $"Tất cả ({count})";
        FilterWorking.Text = (poll ? "Đang chọn" : "Đang làm") + $" ({working})";
        FilterSubmitted.Text = (poll ? "Đã chọn" : "Đã nộp") + $" ({submitted})";
        FilterAttention.Text = $"Cần chú ý ({attention})";
        EmptyText.Visibility = _view.IsEmpty ? Visibility.Visible : Visibility.Collapsed;

        // ── Cảnh báo ──
        var alerts = new List<string>();
        var lost = _cards.Where(c => c.State == MonitorState.Offline).Select(c => c.Machine).ToList();
        if (lost.Count > 0) alerts.Add($"{lost.Count} máy mất kết nối khi đang làm bài: {Names(lost)}");
        var cheats = _cards.Where(c => c.HasViolations).ToList();
        if (cheats.Count > 0) alerts.Add($"{cheats.Count} máy có vi phạm: {Names(cheats.Select(c => $"{c.Machine} ({c.Violations})").ToList())}");
        if (hands.Count > 0) alerts.Add($"{hands.Count} học sinh giơ tay: {Names(hands.Select(h => h.Student is "—" ? h.Machine : $"{h.Student} ({h.Machine})").ToList())}");
        AlertText.Text = string.Join("   ·   ", alerts);
        AlertBar.Visibility = alerts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // ── Dải tiêu đề, đồng hồ ──
        Title = (poll ? "Theo dõi bình chọn · " : "Theo dõi bài thi · ") + record.Args.Title;
        TitleText.Text = record.Args.Title;
        ModeIcon.Symbol = poll ? SymbolRegular.PersonFeedback24 : SymbolRegular.ShieldCheckmark24;
        SubtitleText.Text = (poll ? "Bình chọn nhanh" : $"Bài thi · {total} câu · {record.Args.DurationMinutes} phút" + (record.ExtraMinutes > 0 ? $" (+{record.ExtraMinutes})" : "")) +
                            $" · {count} máy · mở lúc {record.StartedAt.ToLocalTime():HH:mm}" +
                            (poll ? "" : (record.Args.Lockdown is not null ? " · nghiêm ngặt" : "") + (record.Args.ShuffleQuestions ? " · xáo câu" : "") + (record.Args.ShowScore ? " · HS xem điểm" : " · HS không xem điểm"));
        UpdateClock(record, poll, now);

        LiveText.Text = stopped ? (poll ? "ĐÃ ĐÓNG" : "ĐÃ THU BÀI") : poll ? "ĐANG BÌNH CHỌN" : "ĐANG THI";
        LiveDot.Fill = stopped ? Brushes.LightGray : new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
        LivePill.Background = new SolidColorBrush(stopped ? Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x40, 0xEF, 0x44, 0x44));
        if (stopped && LiveDot.HasAnimatedProperties) LiveDot.BeginAnimation(OpacityProperty, null); // hết nhấp nháy
        StopButton.Allow(!stopped, "Đã kết thúc.");
        StopText.Text = stopped ? (poll ? "Đã đóng" : "Đã thu bài") : poll ? "Đóng bình chọn" : "Thu bài ngay";

        // ── Thống kê từng câu ──
        StatsHeading.Text = poll ? "Kết quả bình chọn" : "Thống kê từng câu";
        StatsHint.Text = poll ? "Số học sinh chọn mỗi phương án, cập nhật ngay khi HS bấm chọn."
            : "Đáp án đúng màu xanh lá, đáp án sai màu cam. Câu có tỉ lệ đúng thấp nên giảng lại.";
        // chỉ dựng lại khi số liệu đổi: hàm này chạy mỗi giây, vẽ lại công thức liên tục sẽ chậm và làm mất chỗ đang cuộn
        var stats = BuildStats(record, poll);
        if (Questions.ItemsSource is not List<QuestionStat> shown || !SameStats(shown, stats)) Questions.ItemsSource = stats;
    }

    private static string Names(IReadOnlyList<string> names) => string.Join(", ", names.Take(6)) + (names.Count > 6 ? $" và {names.Count - 6} máy khác" : "");

    private void UpdateClock(QuizRecord record, bool poll, DateTimeOffset now)
    {
        if (poll)
        {
            var end = record.StoppedAt ?? now;
            ClockLabel.Text = record.StoppedAt is null ? "ĐÃ MỞ" : "THỜI GIAN MỞ";
            ClockIcon.Symbol = SymbolRegular.Clock24;
            ClockText.Text = Format(end - record.StartedAt);
            TimeUsedCol.Width = new GridLength(1, GridUnitType.Star);
            TimeLeftCol.Width = new GridLength(0, GridUnitType.Star);
            ClockText.Foreground = Brushes.White;
            return;
        }
        var duration = TimeSpan.FromMinutes(record.Args.DurationMinutes + record.ExtraMinutes);
        var deadline = record.DeadlineAt(now); // lùi theo thời gian tạm dừng, như đồng hồ trên máy HS
        var used = record.WorkTime(record.StoppedAt ?? now);
        var left = record.StoppedAt is null ? deadline - now : TimeSpan.Zero;
        if (left < TimeSpan.Zero) left = TimeSpan.Zero;
        ClockLabel.Text = record.StoppedAt is { } st ? $"ĐÃ THU LÚC {st.ToLocalTime():HH:mm}" : $"CÒN LẠI · HẾT GIỜ {deadline.ToLocalTime():HH:mm}";
        ClockIcon.Symbol = record.StoppedAt is null ? SymbolRegular.Timer24 : SymbolRegular.LockClosed24;
        ClockText.Text = Format(left);
        // Còn dưới 1 phút: đỏ; dưới 5 phút: vàng
        ClockText.Foreground = record.StoppedAt is not null ? new SolidColorBrush(Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF))
            : left.TotalMinutes < 1 ? new SolidColorBrush(Color.FromRgb(0xFC, 0xA5, 0xA5))
            : left.TotalMinutes < 5 ? new SolidColorBrush(Color.FromRgb(0xFC, 0xD3, 0x4D)) : Brushes.White;
        double frac = Math.Clamp(used.TotalSeconds / Math.Max(1, duration.TotalSeconds), 0, 1);
        TimeUsedCol.Width = new GridLength(frac, GridUnitType.Star);
        TimeLeftCol.Width = new GridLength(1 - frac, GridUnitType.Star);
        TimeBar.Background = new SolidColorBrush(left.TotalMinutes < 1 && record.StoppedAt is null ? Color.FromRgb(0xF8, 0x71, 0x71) : Color.FromRgb(0x60, 0xA5, 0xFA));
    }

    private static string Format(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";

    private static bool SameStats(List<QuestionStat> a, List<QuestionStat> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First with { Choices = p.Second.Choices } == p.Second && p.First.Choices.SequenceEqual(p.Second.Choices));

    private static List<QuestionStat> BuildStats(QuizRecord record, bool poll)
    {
        var tally = QuizBook.Tally(record);
        var stats = new List<QuestionStat>();
        for (int q = 0; q < record.Key.Count; q++)
        {
            var key = record.Key[q];
            var qid = key.Question.Id;
            var answers = record.Results.Values.Where(r => r.Answers.ContainsKey(qid) || r.Texts?.ContainsKey(qid) == true).ToList();
            int answered = answers.Count;
            int correct = poll ? 0 : answers.Count(r => QuizScoring.ScoreOne(key, r.Answers, r.Texts).Full);
            int top = tally[q].Length == 0 ? 0 : tally[q].Max();
            List<ChoiceStat> choices;
            if (key.Question.IsFill || key.Question.IsOrder || key.Question.IsMapping)
            {
                // dạng mới: số HS làm đúng hoàn toàn / một phần / sai
                var scores = answers.Select(r => QuizScoring.ScoreOne(key, r.Answers, r.Texts)).ToList();
                int full = scores.Count(s => s.Full), some = scores.Count(s => !s.Full && s.Score > 0);
                choices =
                [
                    new ChoiceStat("✓", "Đúng hoàn toàn", full, answered, true, true, false),
                    new ChoiceStat("½", "Đúng một phần", some, answered, false, true, false),
                    new ChoiceStat("✗", "Sai", answered - full - some, answered, false, true, false),
                ];
            }
            else if (key.Question.IsShort)
            {
                // trả lời ngắn: các câu trả lời hay gặp nhất
                choices = answers.Select(r => r.Texts![qid]).GroupBy(QuizScoring.NormalizeShort).OrderByDescending(g => g.Count()).Take(6)
                    .Select((g, i) => new ChoiceStat((i + 1).ToString(), g.First(), g.Count(), answered, QuizScoring.ShortMatches(key.Answer, g.Key), true, i == 0)).ToList();
            }
            else if (key.Question.IsTrueFalse)
            {
                // Đúng/Sai: mỗi ý, số HS chọn đúng ý đó
                choices = key.Question.Choices.Select((text, c) =>
                {
                    int right = answers.Count(r => r.Answers.TryGetValue(qid, out var a) && a.Contains(QuizKinds.TrueFalseAnswer(c, key.Correct.Contains(c))));
                    return new ChoiceStat(((char)('a' + c)).ToString(), $"{text.Replace('\n', ' ')} ({(key.Correct.Contains(c) ? "Đúng" : "Sai")})", right, answered, true, true, false);
                }).ToList();
            }
            else
                choices = key.Question.Choices.Select((text, c) => new ChoiceStat(((char)('A' + c)).ToString(), text.Replace('\n', ' '),
                    tally[q][c], answered, key.Correct.Contains(c), !poll, top > 0 && tally[q][c] == top)).ToList();
            stats.Add(new QuestionStat(poll ? "Câu hỏi" : $"Câu {q + 1}", key.Question.Text.Replace('\n', ' '), !poll,
                answered == 0 ? 0 : (double)correct / answered, answered, choices));
        }
        return stats;
    }

    // ───────────── Lệnh ─────────────

    private void Filter_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string tag }) return;
        _filter = tag;
        if (!IsLoaded) return;
        _view.Refresh();
        EmptyText.Visibility = _view.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (Record is not { StoppedAt: null } record) return;
        bool poll = record.Args.Mode == QuizModes.Poll;
        int pending = _cards.Count(c => c.State != MonitorState.Submitted);
        string text = poll ? "Đóng bình chọn?" : $"Thu bài ngay? {pending} máy chưa nộp sẽ nộp luôn phần đã làm.";
        if (!FluentMessageBox.Confirm(this, Title, text, poll ? "Đóng bình chọn" : "Thu bài", enterConfirms: false)) return;
        StopButton.IsEnabled = false;
        await _host.StopQuizAsync(record);
        Refresh();
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (Record is not { } record) return;
        var dialog = new SaveFileDialog
        {
            Filter = "CSV (Excel)|*.csv",
            FileName = AssignmentLimits.SafeFolderName(record.Args.Title, "ket-qua") + $" {record.StartedAt.ToLocalTime():yyyyMMdd-HHmm}.csv",
        };
        if (dialog.ShowDialog(this) != true) return;
        try { File.WriteAllText(dialog.FileName, QuizBook.ToCsv(record), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            QLPM.Ui.FluentMessageBox.Show(this, "Không ghi được file (đang mở trong Excel?): " + ex.Message, "Xuất kết quả", System.Windows.MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        PinIcon.Symbol = Topmost ? SymbolRegular.PinOff24 : SymbolRegular.Pin24;
        PinText.Text = Topmost ? "Bỏ ghim" : "Ghim";
    }

    private void Control_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: MonitorCard card }) _host.ControlMachine(card.Machine);
    }

    private void Cards_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { DataContext: MonitorCard card }) _host.ControlMachine(card.Machine);
    }
}
