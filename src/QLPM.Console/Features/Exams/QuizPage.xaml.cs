using System.Collections.ObjectModel;
using QLPM.Ui;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using QLPM.Core.Classroom;
using QLPM.Core.Protocol;
using QLPM.Console.Features.Classroom;
using QLPM.Console.Shell;
using Wpf.Ui.Controls;
using QLPM.Console.Common;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxResult = System.Windows.MessageBoxResult;
using TextBlock = System.Windows.Controls.TextBlock;

namespace QLPM.Console.Features.Exams;

/// <summary>
/// Thi trắc nghiệm theo ca. Phòng máy không đủ chỗ cho cả lớp nên một lớp thi nhiều ca, kết quả gộp thành một kỳ thi:
/// chọn đề (Thư viện đề thi) và lớp → [Mở ca thi]: máy HS hiện danh sách tên, HS bấm đúng tên mình (bảng giám sát hiện "Sẵn sàng")
/// → [Bắt đầu tính giờ]: máy đã chọn tên vào đề → thu bài → [Mở ca tiếp theo]: danh sách tên chỉ còn HS chưa thi.
/// Tab Lịch sử: các kỳ thi, bảng điểm gộp mọi ca, xuất Excel.
/// </summary>
public partial class QuizPage : HostedPage
{
    public interface IHost
    {
        /// <summary>Máy sẽ nhận bình chọn nhanh: đang chọn, hoặc mọi máy trực tuyến.</summary>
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

        // ── Thi theo ca ──
        IReadOnlyList<SchoolClass> Classes();
        IReadOnlyList<ExamPaper> Papers();
        IReadOnlyList<string> OnlineMachines();
        /// <summary>Máy trực tuyến đang chọn ở Phòng máy.</summary>
        IReadOnlyList<string> SelectedMachines();
        void OpenExamLibrary();
        void OpenClasses();
        /// <summary>Gửi quiz.lobby tới các máy của ca; trả số máy mở được phòng chờ.</summary>
        Task<int> OpenLobbyAsync(QuizRecord record, QuizLobbyArgs args);
        /// <summary>Bắt đầu tính giờ / đưa thêm HS đã chọn tên vào thi; trả số máy nhận đề.</summary>
        Task<int> BeginQuizAsync(QuizRecord record);
        Task<bool> ExtendQuizAsync(QuizRecord record, int minutes);
        Task CancelSessionAsync(QuizRecord record);
        Task<bool> PauseQuizAsync(QuizRecord record, bool paused);
        /// <summary>Gửi điểm / bài chữa tới các máy đã nộp; trả số máy nhận.</summary>
        Task<int> PublishQuizAsync(QuizRecord record, string mode);
        /// <summary>Đưa một máy vào ca: gán tên (null: HS tự chọn), vào trễ / vào lại / đổi máy. Trả lỗi hoặc null.</summary>
        Task<string?> AssignAndStartAsync(QuizRecord record, string machine, string? name);
    }

    /// <summary>Cửa sổ theo dõi đang mở, theo mã bài (mỗi bài một cửa sổ).</summary>
    private static readonly Dictionary<string, QuizMonitorWindow> Monitors = new(StringComparer.Ordinal);

    private readonly QuizBook _book;
    private readonly IHost _host;
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly ObservableCollection<ExamRow> _rows = [];
    private readonly ObservableCollection<ExamRow> _historyRows = [];
    private readonly ICollectionView _view;
    private readonly ObservableCollection<string> _log = [];
    private readonly HashSet<string> _offline = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _eventsSeen = new(StringComparer.Ordinal);
    private readonly TextBlock[] _statValues = new TextBlock[6];
    private readonly TextBlock[] _statLabels = new TextBlock[6];
    private readonly Border[] _statTiles = new Border[6];
    private List<ExamPaper> _papers = [];
    /// <summary>Ca thi đang mở trên trang (phòng chờ / đang thi / vừa thu bài).</summary>
    private string? _currentId;
    /// <summary>Kỳ thi vừa thu bài: chọn sẵn để mở ca tiếp theo.</summary>
    private string? _lastRunId;
    private bool _filling;

    public QuizPage(QuizBook book, IHost host)
    {
        InitializeComponent();
        PageFit.Attach(HistoryScroll, HistoryBody, HistoryHint, _ => 480);
        _book = book;
        _host = host;
        _view = CollectionViewSource.GetDefaultView(_rows);
        _view.Filter = o => o is ExamRow r && MatchesSearch(r);
        Grid.ItemsSource = _view;
        HistoryGrid.ItemsSource = _historyRows;
        LogList.ItemsSource = _log;
        BuildStats();

        // ca chưa thu bài (Console mở lại giữa giờ thi): tiếp tục theo dõi
        var open = _book.All.Where(r => r.IsSession && r.StoppedAt is null).OrderByDescending(r => r.StartedAt).FirstOrDefault();
        _currentId = open?.Args.Id;
        _lastRunId = open?.RunId;
        FillPapers(open?.PaperId);
        FillClasses(open?.ClassId);
        FillRuns();

        _book.JoinAttempted += OnJoin;
        _refresh.Tick += (_, _) => Refresh();
        _refresh.Start();
        Loaded += (_, _) => Refresh();
        Closed += (_, _) => { _book.JoinAttempted -= OnJoin; _refresh.Stop(); };
    }

    private QuizRecord? Current => _currentId is null ? null : _book.Get(_currentId);

    // ═══════════════ Chuẩn bị: đề, lớp, kỳ thi ═══════════════

    private sealed record PaperItem(ExamPaper Paper) { public override string ToString() => Paper.Title; }
    private sealed record ClassItem(SchoolClass? Class, string Text) { public override string ToString() => Text; }
    private sealed record RunItem(string? RunId, string Text) { public override string ToString() => Text; }

    /// <summary>"Tổ chức thi" từ Thư viện đề: chọn sẵn đề này.</summary>
    public void LoadExam(ExamPaper paper)
    {
        Tabs.SelectedIndex = 0;
        FillPapers(paper.Id, paper);
        if (Current is { StoppedAt: null })
            ShowError("Đang có ca thi chưa thu bài: thu bài xong mới đổi đề được.");
    }

    private ExamPaper? Paper => (PaperBox.SelectedItem as PaperItem)?.Paper;
    private SchoolClass? Class => (ClassBox.SelectedItem as ClassItem)?.Class;
    private string? RunId => (RunBox.SelectedItem as RunItem)?.RunId;

    private void FillPapers(string? selectId, ExamPaper? extra = null)
    {
        _filling = true;
        try { _papers = _host.Papers().OrderByDescending(p => p.UpdatedAt).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _papers = []; ShowError("Không đọc được Thư viện đề thi: " + ex.Message); }
        if (extra is not null)
        {
            _papers.RemoveAll(p => p.Id == extra.Id);
            _papers.Insert(0, extra);
        }
        PaperBox.Items.Clear();
        foreach (var p in _papers) PaperBox.Items.Add(new PaperItem(p));
        _filling = false;
        PaperBox.SelectedItem = PaperBox.Items.OfType<PaperItem>().FirstOrDefault(i => i.Paper.Id == selectId)
                                ?? (PaperBox.Items.Count > 0 ? PaperBox.Items[0] : null);
        if (PaperBox.Items.Count == 0) { PaperInfo.Text = "Thư viện đề thi chưa có đề nào: bấm Thư viện đề để soạn hoặc nhập đề Word / Excel."; FillRuns(); }
    }

    private void FillClasses(string? selectId)
    {
        _filling = true;
        string? old = selectId ?? Class?.Id;
        ClassBox.Items.Clear();
        ClassBox.Items.Add(new ClassItem(null, "(Không theo lớp: học sinh tự gõ họ tên)"));
        foreach (var c in _host.Classes())
            ClassBox.Items.Add(new ClassItem(c, c.Describe().TrimEnd(')') + $" • {c.Students.Count} HS)"));
        _filling = false;
        // mặc định: lớp cũ, không thì lớp đầu tiên cùng khối với đề
        ClassBox.SelectedItem = ClassBox.Items.OfType<ClassItem>().FirstOrDefault(i => old is not null && i.Class?.Id == old)
                                ?? ClassBox.Items.OfType<ClassItem>().FirstOrDefault(i => Paper is { Grade.Length: > 0 } p && i.Class?.Grade == p.Grade)
                                ?? ClassBox.Items.OfType<ClassItem>().FirstOrDefault(i => i.Class is not null)
                                ?? ClassBox.Items[0];
    }

    /// <summary>Kỳ thi cùng đề + lớp: tiếp tục (mở ca tiếp theo) hoặc kỳ thi mới.</summary>
    private void FillRuns()
    {
        _filling = true;
        string? keep = _lastRunId ?? RunId;
        RunBox.Items.Clear();
        RunBox.Items.Add(new RunItem(null, "Kỳ thi mới (bắt đầu từ ca 1)"));
        RunItem? best = null;
        if (Paper is { } paper)
            foreach (var run in _book.Runs.Where(g => g[0].PaperId == paper.Id && g[0].ClassId == Class?.Id))
            {
                var done = _book.DoneNames(run[0].RunId!);
                int total = Class?.Students.Count ?? 0;
                var item = new RunItem(run[0].RunId, $"Tiếp tục kỳ thi {run[0].StartedAt.ToLocalTime():dd/MM HH:mm} · {run.Count} ca · {done.Count}" +
                                                    (total > 0 ? $"/{total}" : "") + " HS đã thi");
                RunBox.Items.Add(item);
                // gợi ý tiếp tục: kỳ thi gần nhất trong 30 ngày còn HS chưa thi
                bool remaining = Class is null || QuizNames.Roster(Class.Students.Select(s => s.FullName)).Any(n => !done.Contains(QuizNames.Key(n)));
                if (best is null && remaining && run[^1].StartedAt > DateTimeOffset.UtcNow.AddDays(-30)) best = item;
            }
        _filling = false;
        RunBox.SelectedItem = RunBox.Items.OfType<RunItem>().FirstOrDefault(i => keep is not null && i.RunId == keep) ?? best ?? RunBox.Items[0];
        UpdateRunInfo();
    }

    /// <summary>Tên gửi tới máy HS: cả lớp, bỏ HS đã nộp bài ở các ca trước của kỳ thi.</summary>
    private List<string> Roster()
    {
        if (Class is not { } cls) return [];
        var done = RunId is { } run && AllowRetakeCheck.IsChecked != true ? _book.DoneNames(run) : [];
        return QuizNames.Roster(cls.Students.Select(s => s.FullName)).Where(n => !done.Contains(QuizNames.Key(n))).ToList();
    }

    private int NextSession => RunId is { } run ? _book.SessionsOf(run).Select(r => r.Session).DefaultIfEmpty(0).Max() + 1 : 1;

    private void UpdateRunInfo()
    {
        int next = NextSession;
        var roster = Roster();
        RunInfo.Text = Class is null
            ? $"Ca {next}. Không theo lớp: máy học sinh hiện ô để các em tự gõ họ tên."
            : RunId is null
                ? $"Ca 1 của kỳ thi mới. Máy học sinh sẽ hiện {roster.Count} tên của lớp {Class.Name} để chọn."
                : $"Sẽ mở ca {next}. Còn {roster.Count}/{Class.Students.Count} học sinh chưa thi: danh sách trên máy chỉ có các em này.";
        UpdateButtons(Current);
    }

    private void Paper_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_filling) return;
        if (Paper is { } p)
        {
            PaperInfo.Text = ExamPaper.Summary(p.Questions) + $" · {ExamText.FormatPoints(p.MaxScore)} điểm · {p.DurationMinutes} phút"
                             + (p.Count(ExamQuestionKinds.TrueFalse) > 0 ? " · Đ/S: " + TrueFalseScoring.Label(p.TrueFalseScoring) : "");
            DurationInput.Text = p.DurationMinutes.ToString();
            int bad = p.Questions.Count(q => ExamText.CheckQuestion(q) is not null);
            ShowError(bad > 0 ? $"{bad} câu của đề chưa có đáp án: sửa ở Thư viện đề thi trước khi thi." : null);
        }
        if (ClassBox.Items.Count > 0) FillRuns();
    }

    private void Class_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_filling) return;
        _lastRunId = null;
        FillRuns();
    }

    private void Run_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_filling) return;
        UpdateRunInfo();
        if (ViewRun.IsChecked == true) Refresh();
    }

    private void Reload_Click(object sender, RoutedEventArgs e)
    {
        FillPapers(Paper?.Id);
        FillClasses(Class?.Id);
        FillRuns();
    }

    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (Paper is { } p) new ExamPreviewWindow(p, null) { Owner = OwnerWindow }.ShowDialog();
    }

    private void Library_Click(object sender, RoutedEventArgs e) => _host.OpenExamLibrary();
    private void Classes_Click(object sender, RoutedEventArgs e) => _host.OpenClasses();

    private void ShowError(string? text)
    {
        ErrorText.Text = text ?? "";
        ErrorText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    // ═══════════════ Mở ca, bắt đầu, cộng giờ, thu bài ═══════════════

    private async void OpenSession_Click(object sender, RoutedEventArgs e)
    {
        ShowError(null);
        if (Current is { StoppedAt: null }) { ShowError("Ca thi hiện tại chưa thu bài."); return; }
        if (Paper is not { } paper) { ShowError("Chưa chọn đề. Soạn hoặc nhập đề ở Thư viện đề thi."); return; }
        if (paper.Questions.FirstOrDefault(q => ExamText.CheckQuestion(q) is not null) is { } bad)
        {
            ShowError($"Câu {paper.Questions.IndexOf(bad) + 1} {ExamText.CheckQuestion(bad)}");
            return;
        }
        if (!int.TryParse(DurationInput.Text.Trim(), out int duration) || duration is < 1 or > 300) { ShowError("Thời gian: 1–300 phút."); return; }
        var cls = Class;
        var roster = Roster();
        bool allowOther = AllowOtherCheck.IsChecked == true || cls is null;
        if (roster.Count == 0 && !allowOther)
        {
            ShowError(cls is { Students.Count: 0 } ? $"Lớp {cls.Name} chưa có học sinh: nhập danh sách ở Quản lý lớp." : "Cả lớp đã thi xong ở các ca trước.");
            return;
        }
        if (roster.Count > QuizLobbyArgs.MaxRoster) { ShowError($"Danh sách tối đa {QuizLobbyArgs.MaxRoster} tên."); return; }

        var (key, warnings) = ExamLibrary.ToQuiz(paper, ExamImages.Shrink);
        bool keepChoices = paper.Questions.Any(q => !q.Shuffle && ExamQuestionKinds.IsChoiceLike(q.Kind));
        if (ShuffleC.IsChecked == true && keepChoices)
            warnings.Add("Có câu không cho đảo phương án nên bài này giữ nguyên thứ tự phương án.");
        string title = paper.Title.Length > 100 ? paper.Title[..100] : paper.Title;
        bool keys = KeysCheck.IsChecked == true, closeApps = CloseAppsCheck.IsChecked == true, blockWeb = BlockWebCheck.IsChecked == true;
        var args = new QuizStartArgs(StreamIds.New(), title, key.Select(q => q.Question).ToList(), QuizModes.Exam, duration,
            ShuffleQ.IsChecked == true, ShuffleC.IsChecked == true && !keepChoices, ShowScore.IsChecked == true,
            keys || closeApps || blockWeb ? new ExamLockdown(BlockKeys: keys, CloseApps: closeApps, BlockWeb: blockWeb) : null,
            NoCapture: NoCaptureCheck.IsChecked == true);
        if (!int.TryParse(LateLimitInput.Text.Trim(), out int lateLimit) || lateLimit is < 0 or > 300) { ShowError("Giới hạn vào muộn: 0–300 phút."); return; }
        var options = Options(lateLimit);
        if (args.Validate() is { } error)
        {
            ShowError(error switch
            {
                "bad-title" => "Đề chưa có tên.",
                "too-many-images" or "bad-image" => "Đề có quá nhiều ảnh / ảnh quá lớn để gửi một lần: bớt ảnh hoặc dùng ảnh nhỏ hơn.",
                "bad-math" => "Có công thức quá dài hoặc dùng lệnh không được phép.",
                _ => "Đề không gửi được: " + error,
            });
            return;
        }

        var machines = (ScopeBox.SelectedIndex switch
        {
            1 => _host.SelectedMachines(),
            2 => cls is null ? [] : _host.ClassTargets().FirstOrDefault(t => string.Equals(t.ClassName, cls.Name, StringComparison.OrdinalIgnoreCase)).Machines ?? [],
            _ => _host.OnlineMachines(),
        }).ToList();
        if (machines.Count == 0)
        {
            ShowError(ScopeBox.SelectedIndex switch
            {
                1 => "Chưa chọn máy nào ở Phòng máy (hoặc các máy đang chọn mất kết nối).",
                2 => cls is null ? "Chọn một lớp để dùng phạm vi này." : $"Lớp {cls.Name} chưa có máy nào trực tuyến được xếp chỗ.",
                _ => "Không có máy học sinh nào trực tuyến.",
            });
            return;
        }
        // máy bản Học sinh cũ không có phòng chờ chọn tên: báo rõ để cài lại
        var old = _host.MachinesWithout(machines, AgentCaps.QuizLobby);
        if (old.Count > 0)
        {
            foreach (var m in old) _host.NoteMachine(m, "Cần cài lại bản Học sinh mới để thi theo ca");
            string list = string.Join(", ", old.Take(12)) + (old.Count > 12 ? $" và {old.Count - 12} máy khác" : "");
            if (old.Count == machines.Count)
            {
                FluentMessageBox.Show(OwnerWindow!, $"Tất cả {old.Count} máy đang dùng bản QLPM Học sinh cũ, chưa có màn hình chọn tên để thi theo ca.\n\n" +
                    "Hãy cài lại bộ cài QLPM Học sinh mới trên các máy (chạy QLPM-HocSinh-Setup), rồi mở ca thi lại.", "Cần cài lại máy học sinh",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                ShowError("Các máy cần cài lại bản Học sinh mới.");
                return;
            }
            if (!FluentMessageBox.Confirm(OwnerWindow!, "Cần cài lại máy học sinh",
                $"{old.Count} máy dùng bản QLPM Học sinh cũ, không thi theo ca được: {list}.\n\n" +
                    "Cài lại bộ cài QLPM Học sinh mới trên các máy đó. Vẫn mở ca thi trên các máy còn lại?",
                "Mở trên máy còn lại", image: MessageBoxImage.Warning, enterConfirms: false)) return;
            machines = machines.Except(old, StringComparer.OrdinalIgnoreCase).ToList();
        }

        int session = NextSession;
        string who = cls is null ? "học sinh tự gõ họ tên" : $"{roster.Count} tên của lớp {cls.Name}" + (allowOther ? " (HS ngoài danh sách được tự gõ tên)" : "");
        string strict = args.Lockdown is { } l
            ? "\n• Chống gian lận: " + string.Join(", ", new[] { l.BlockKeys ? "khóa phím chuyển cửa sổ" : null, l.CloseApps ? "đóng trình duyệt, chat" : null,
                  l.BlockWeb ? "ngắt Internet cả phòng khi bắt đầu" : null }.Where(x => x is not null))
            : "";
        if (args.NoCapture) strict += "\n• Chống quay/chụp màn hình: ảnh màn hình GV xem từ máy HS cũng đen phần đề thi";
        strict += "\n• Mã đề: " + ((ComboBoxItem)VariantBox.SelectedItem).Content;
        string notes = warnings.Count > 0 ? "\n\nLưu ý:\n• " + string.Join("\n• ", warnings) : "";
        if (!FluentMessageBox.Confirm(OwnerWindow!, "Mở ca thi",
                $"Mở ca {session}: \"{title}\" ({key.Count} câu, {duration} phút) trên {machines.Count} máy?\n\n" +
                $"• Màn hình học sinh hiện {who} để chọn.\n• Chưa tính giờ: bấm [Bắt đầu tính giờ] khi các em đã chọn tên.{strict}{notes}",
                "Mở ca thi", enterConfirms: false)) return;

        OpenSessionButton.IsEnabled = false;
        try
        {
            var record = _book.OpenSession(args, key, RunId, cls?.Id, cls?.Name, paper.Id, roster, allowOther, machines, options);
            var lobby = new QuizLobbyArgs(args.Id, title, cls?.Name, roster, allowOther, duration, key.Count, record.Session);
            int ok = await _host.OpenLobbyAsync(record, lobby);
            if (ok == 0)
            {
                await _host.CancelSessionAsync(record);
                ShowError("Không máy nào mở được danh sách tên (xem nhật ký).");
                return;
            }
            if (ok < machines.Count) ShowError($"{machines.Count - ok} máy không mở được danh sách tên (xem nhật ký).");
            _currentId = record.Args.Id;
            _lastRunId = record.RunId;
            _offline.Clear();
            _log.Clear();
            Log($"Mở ca {record.Session} \"{title}\" trên {ok} máy" + (cls is null ? "" : $", lớp {cls.Name}: {roster.Count} tên chờ chọn"));
            ViewSession.IsChecked = true;
            FillRuns();
            Refresh();
        }
        finally { UpdateButtons(Current); }
    }

    private async void Begin_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { InLobby: true, StoppedAt: null } record) return;
        int ready = record.Joined.Count, all = record.LobbyMachines.Count;
        if (ready == 0) { ShowError("Chưa có học sinh nào chọn tên."); return; }
        string rest = ready < all ? $"\n\n{all - ready} máy chưa chọn tên sẽ chưa vào thi; các em chọn tên sau thì bấm [Đưa HS vào thi]." : "";
        if (!FluentMessageBox.Confirm(OwnerWindow!, "Bắt đầu ca thi",
                $"Bắt đầu tính giờ cho {ready} học sinh đã chọn tên ({record.Args.DurationMinutes} phút)?{rest}",
                "Bắt đầu tính giờ", enterConfirms: false)) return;
        BeginButton.IsEnabled = false;
        int ok = await _host.BeginQuizAsync(record);
        Log($"Bắt đầu tính giờ: {ok}/{ready} máy nhận đề, hết giờ lúc {record.Deadline.ToLocalTime():HH:mm}");
        if (ok < ready) ShowError($"{ready - ok} máy không nhận được đề (xem nhật ký).");
        Refresh();
    }

    private void Late_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { StoppedAt: null } record) return;
        var window = new AdmitWindow(_book, _host, record) { Owner = OwnerWindow };
        window.ShowDialog();
        foreach (var line in window.Done) Log(line);
        Refresh();
    }

    private async void Extend_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { InLobby: false, StoppedAt: null } record) return;
        ExtendButton.IsEnabled = false;
        if (await _host.ExtendQuizAsync(record, 5)) Log($"Cộng thêm 5 phút (tổng +{record.ExtraMinutes}), hết giờ lúc {record.Deadline.ToLocalTime():HH:mm}");
        else ShowError("Không cộng thêm giờ được (tối đa 120 phút).");
        Refresh();
    }

    private async void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { InLobby: false, StoppedAt: null } record) return;
        int working = record.Machines.Count(record.IsWorking);
        string text = working > 0 ? $"Kết thúc ca {record.Session} và thu bài? {working} học sinh chưa nộp sẽ nộp ngay phần đã làm." : $"Kết thúc ca {record.Session}?";
        if (!FluentMessageBox.Confirm(OwnerWindow!, "Kết thúc & thu bài", text, working > 0 ? "Kết thúc và thu bài" : "Kết thúc ca", enterConfirms: false)) return;
        StopButton.IsEnabled = false;
        await _host.StopQuizAsync(record);
        Log($"Thu bài ca {record.Session}. Kết quả đã lưu.");
        _lastRunId = record.RunId;
        FillRuns();
        Refresh();
    }

    private async void CancelSession_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { InLobby: true } record) return;
        if (!FluentMessageBox.Confirm(OwnerWindow!, "Hủy ca thi", $"Hủy ca {record.Session}? Danh sách tên trên các máy sẽ đóng, ca này không lưu.", "Hủy ca thi", FluentMessageBox.Kind.Danger, cancelText: "Không hủy")) return;
        await _host.CancelSessionAsync(record);
        _currentId = null;
        _log.Clear();
        FillRuns();
        Refresh();
    }

    private static string TagOf(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string ?? "";

    private QuizSessionOptions Options(int lateLimit)
    {
        string v = TagOf(VariantBox);
        return new QuizSessionOptions(
            VariantMode: v switch { "student" => VariantModes.PerStudent, "none" => VariantModes.None, _ => VariantModes.Codes },
            CodeCount: int.TryParse(v, out int n) ? n : 4,
            ReviewMode: TagOf(ReviewModeBox), ReviewTime: TagOf(ReviewTimeBox), RetakePolicy: TagOf(RetakeBox),
            AllowRetake: AllowRetakeCheck.IsChecked == true, SaveProgress: SaveProgressCheck.IsChecked == true, LateLimitMinutes: lateLimit);
    }

    private async void Pause_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { InLobby: false, StoppedAt: null } record) return;
        PauseButton.IsEnabled = false;
        bool pause = !record.IsPaused;
        if (await _host.PauseQuizAsync(record, pause))
            Log(pause ? "Tạm dừng bài thi: đồng hồ dừng, đề bị che trên các máy" : $"Làm tiếp. Hết giờ lúc {record.Deadline.ToLocalTime():HH:mm}");
        Refresh();
    }

    private async void PublishScore_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } record) return;
        int submitted = record.Results.Values.Count(r => r.Final);
        if (submitted == 0) { ShowError("Chưa có học sinh nào nộp bài."); return; }
        if (!FluentMessageBox.Confirm(OwnerWindow!, "Công bố điểm", $"Gửi điểm tới máy của {submitted} học sinh đã nộp bài ca {record.Session}?", "Gửi điểm", enterConfirms: false)) return;
        int ok = await _host.PublishQuizAsync(record, ReviewModes.Score);
        Log($"Công bố điểm tới {ok}/{submitted} máy");
    }

    private async void PublishReview_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } record) return;
        int submitted = record.Results.Values.Count(r => r.Final);
        if (submitted == 0) { ShowError("Chưa có học sinh nào nộp bài."); return; }
        string mode = record.ReviewMode is ReviewModes.None or ReviewModes.Score ? ReviewModes.Full : record.ReviewMode;
        string what = mode switch
        {
            ReviewModes.Marks => "câu đúng / sai của từng em (không lộ đáp án)",
            ReviewModes.Answers => "câu đúng / sai và đáp án đúng",
            _ => "câu đúng / sai, đáp án đúng và lời giải",
        };
        string warn = record.StoppedAt is null ? "\n\nCa thi CHƯA thu bài: học sinh đã nộp có thể nhắc đáp án cho bạn đang làm." : "";
        if (!FluentMessageBox.Confirm(OwnerWindow!, "Mở bài chữa", $"Mở bài chữa cho {submitted} học sinh đã nộp ca {record.Session}: {what}?{warn}", "Mở bài chữa", enterConfirms: false)) return;
        int ok = await _host.PublishQuizAsync(record, mode);
        Log($"Mở bài chữa tới {ok}/{submitted} máy");
    }

    private void Ranking_Click(object sender, RoutedEventArgs e)
    {
        string? run = Current?.RunId ?? RunId;
        if (run is null) return;
        new RankingWindow(_book, _host, run, null) { Owner = OwnerWindow }.Show();
    }

    // ═══════════════ Theo dõi ═══════════════

    private void BuildStats()
    {
        (string Label, SymbolRegular Icon, string Color)[] specs =
        [
            ("Vào thi / Sẵn sàng", SymbolRegular.PeopleQueue24, "#2563EB"),
            ("Đã nộp bài", SymbolRegular.DocumentCheckmark24, "#4F46E5"),
            ("Điểm TB", SymbolRegular.DataBarVertical24, "#16A34A"),
            ("Điểm cao nhất", SymbolRegular.Trophy24, "#7C3AED"),
            ("Đạt (≥ 5 điểm)", SymbolRegular.CheckmarkCircle24, "#D97706"),
            ("Mất kết nối", SymbolRegular.PlugDisconnected24, "#DC2626"),
        ];
        for (int i = 0; i < specs.Length; i++)
        {
            var color = (Color)ColorConverter.ConvertFromString(specs[i].Color);
            var brush = new SolidColorBrush(color);
            _statLabels[i] = new TextBlock { Text = specs[i].Label, FontSize = 12, TextWrapping = TextWrapping.Wrap };
            _statLabels[i].SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            _statValues[i] = new TextBlock { Text = "—", FontSize = 20, FontWeight = FontWeights.Bold };
            var tile = new Border
            {
                Width = 34, Height = 34, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Color.FromArgb(0x38, color.R, color.G, color.B)),
                Child = new SymbolIcon { Symbol = specs[i].Icon, Filled = true, FontSize = 18, Foreground = brush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            _statTiles[i] = tile;
            var body = new DockPanel();
            DockPanel.SetDock(tile, Dock.Left);
            body.Children.Add(tile);
            body.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _statLabels[i], _statValues[i] } });
            var card = new Border
            {
                BorderBrush = brush,
                BorderThickness = new Thickness(4, 0, 0, 0), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10, 10, 10),
                Margin = new Thickness(4, 4, 4, 0), Child = body,
            };
            card.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
            StatsPanel.Children.Add(card);
        }
    }

    private void Refresh()
    {
        if (!IsLoaded) return;
        var record = Current;
        var now = DateTimeOffset.UtcNow;
        UpdateHeader(record, now);
        UpdateStats(record);
        UpdateButtons(record);
        WatchEvents(record);

        List<ExamRow> fresh;
        if (ViewRun.IsChecked == true)
        {
            string? run = record?.RunId ?? RunId;
            fresh = run is null ? [] : RunRows(run);
            TableTitle.Text = "Kết quả cả kỳ thi (gộp mọi ca)";
            EmptyText.Text = run is null ? "Chọn một kỳ thi đã có ở ô Kỳ thi bên trái." : "Không có học sinh nào khớp từ khóa tìm kiếm.";
        }
        else
        {
            fresh = record is null ? [] : SessionRows(record, now);
            TableTitle.Text = record is null ? "Giám sát thí sinh trong ca thi" : $"Giám sát thí sinh · Ca {record.Session}";
            EmptyText.Text = record is null ? "Chưa có thí sinh nào vào phòng thi hoặc không khớp từ khóa tìm kiếm." : "Chưa có máy nào trong ca hoặc không khớp từ khóa tìm kiếm.";
        }
        Sync(_rows, fresh);
        EmptyBox.Visibility = _view.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
        int submitted = fresh.Count(r => r.Kind == RowKind.Submitted);
        TotalText.Text = $"Tổng số: {fresh.Count(r => r.Kind != RowKind.NoName)} thí sinh · {submitted} bài nộp";
    }

    private void UpdateHeader(QuizRecord? record, DateTimeOffset now)
    {
        string pill, text, sub = "";
        string tag; // nhóm bút Tag* của nhãn trạng thái ca
        bool hurry = false; // còn dưới 5 phút
        if (record is null)
        {
            (pill, tag, text) = ("CHƯA MỞ CA THI", "TagNeutral", "Chọn đề kiểm tra, lớp ở bên trái rồi bấm [Mở ca thi]");
            ClockLabel.Text = "THỜI GIAN LÀM BÀI";
            ClockText.Text = int.TryParse(DurationInput.Text, out int d) ? $"{d:00}:00" : "00:00";
        }
        else
        {
            sub = $"{record.Args.Title}" + (record.ClassName is { Length: > 0 } c ? $" · Lớp {c}" : "") + $" · {record.Key.Count} câu · {record.Args.DurationMinutes} phút"
                  + (record.ExtraMinutes > 0 ? $" (+{record.ExtraMinutes})" : "") + (record.Args.Lockdown is not null ? " · nghiêm ngặt" : "");
            if (record.InLobby)
            {
                int ready = record.Joined.Count;
                (pill, tag) = ($"PHÒNG CHỜ · CA {record.Session}", "TagWarn");
                text = $"Học sinh đang chọn tên: {ready}/{record.LobbyMachines.Count} máy sẵn sàng. Đủ thì bấm [Bắt đầu tính giờ].";
                ClockLabel.Text = "CHƯA TÍNH GIỜ";
                ClockText.Text = $"{record.Args.DurationMinutes:00}:00";
            }
            else if (record.StoppedAt is { } stopped)
            {
                (pill, tag) = ($"ĐÃ THU BÀI · CA {record.Session}", "TagNeutral");
                text = "Kết quả ca này đã lưu. Bấm [Mở ca tiếp theo] cho nhóm học sinh tiếp theo của lớp.";
                ClockLabel.Text = $"ĐÃ THU LÚC {stopped.ToLocalTime():HH:mm}";
                ClockText.Text = Format(stopped - record.StartedAt);
            }
            else
            {
                var deadline = record.DeadlineAt(now);
                (pill, tag) = record.IsPaused ? ($"TẠM DỪNG · CA {record.Session}", "TagWarn") : ($"ĐANG THI · CA {record.Session}", "TagClass");
                text = record.IsPaused ? $"Đã tạm dừng lúc {record.PausedAt!.Value.ToLocalTime():HH:mm}: đồng hồ trên các máy đứng yên. Bấm [Tiếp tục] để làm tiếp."
                    : $"Đang làm bài từ {record.StartedAt.ToLocalTime():HH:mm}, hết giờ lúc {deadline.ToLocalTime():HH:mm}."
                      + (record.LateLimitMinutes > 0 && now - record.StartedAt < TimeSpan.FromMinutes(record.LateLimitMinutes)
                          ? $" HS chọn tên muộn được tự vào đến {record.StartedAt.AddMinutes(record.LateLimitMinutes).ToLocalTime():HH:mm}." : "");
                var left = deadline - now;
                if (left < TimeSpan.Zero) left = TimeSpan.Zero;
                ClockLabel.Text = record.IsPaused ? "ĐANG TẠM DỪNG" : "THỜI GIAN CÒN LẠI";
                ClockText.Text = Format(left);
                hurry = left < TimeSpan.FromMinutes(5);
            }
        }
        ClockText.SetResourceReference(TextBlock.ForegroundProperty, hurry ? "SystemFillColorCriticalBrush" : "AccentTextFillColorPrimaryBrush");
        StatusPillText.Text = pill;
        StatusPill.SetResourceReference(Border.BackgroundProperty, tag + "Brush");
        StatusPillText.SetResourceReference(TextBlock.ForegroundProperty, tag + "TextBrush");
        StatusText.Text = text;
        StatusSub.Text = sub;
        StatusSub.Visibility = sub.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string Format(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes:00}:{t.Seconds:00}";

    private void UpdateStats(QuizRecord? record)
    {
        if (record is null)
        {
            foreach (var v in _statValues) v.Text = "—";
            _statValues[0].Text = "0 / 0";
            return;
        }
        double max = record.Key.Sum(k => k.Question.Points);
        var finals = record.Results.Values.Where(r => r.Final && r.Score is not null).ToList();
        int offline = record.LobbyMachines.Union(record.Machines, StringComparer.OrdinalIgnoreCase)
            .Count(m => _host.RowFor(m)?.Online != true && !record.Submitted(m) && !record.Transferred.ContainsKey(m));
        _statValues[0].Text = $"{record.Machines.Count} / {record.Joined.Count}";
        _statValues[1].Text = $"{finals.Count}" + (record.Machines.Count > 0 ? $" / {record.Machines.Count}" : "");
        _statValues[2].Text = finals.Count == 0 ? "—" : $"{finals.Average(r => r.Score!.Value):0.##}";
        _statValues[3].Text = finals.Count == 0 ? "—" : $"{finals.Max(r => r.Score!.Value):0.##}";
        _statValues[4].Text = finals.Count == 0 ? "—" : $"{(double)finals.Count(r => ExamPaper.ToScale10(r.Score!.Value, max) >= 5) / finals.Count:0%}";
        _statValues[5].Text = offline.ToString();
        _statLabels[2].Text = max == 10 ? "Điểm TB" : $"Điểm TB (/{max:0.##})";
    }

    private void UpdateButtons(QuizRecord? record)
    {
        bool active = record is { StoppedAt: null };
        bool lobby = record is { InLobby: true, StoppedAt: null };
        bool running = record is { InLobby: false, StoppedAt: null };
        int late = record is null ? 0 : record.Joined.Keys.Count(m => !record.Machines.Contains(m, StringComparer.OrdinalIgnoreCase));
        string noExam = record is null ? "Chưa có ca thi nào." : record.StoppedAt is not null ? "Ca thi đã kết thúc." : "Ca thi chưa bắt đầu tính giờ.";
        SetupPanel.Allow(!active, "Đang có ca thi. Kết thúc ca này rồi mới đổi được cài đặt.");
        OpenSessionButton.Allow(!active && Paper is not null, active ? "Đang có ca thi. Kết thúc ca này rồi mới mở ca khác." : "Chọn đề thi trước.");
        OpenSessionButton.Content = active ? $"Đang có ca {record!.Session}" : RunId is null ? "Mở ca thi" : $"Mở ca tiếp theo (ca {NextSession})";
        BeginButton.Allow(lobby && record!.Joined.Count > 0, lobby ? "Chưa có học sinh nào chọn tên." : running ? "Ca thi đang tính giờ." : "Mở ca thi trước.");
        BeginButton.Content = (_compact ? "Bắt đầu" : "Bắt đầu tính giờ") + (lobby ? $" ({record!.Joined.Count} HS)" : "");
        ExtendButton.Allow(running && record!.IsPaused == false, running ? "Ca thi đang tạm dừng. Bấm Tiếp tục trước." : noExam);
        PauseButton.Allow(running, noExam);
        PauseButton.Content = record is { IsPaused: true } ? "Tiếp tục" : _compact ? "Dừng" : "Tạm dừng";
        PauseButton.Icon = new SymbolIcon { Symbol = record is { IsPaused: true } ? SymbolRegular.Play24 : SymbolRegular.Pause24 };
        LateButton.Allow(active, record is null ? "Mở ca thi trước." : "Ca thi đã kết thúc.");
        LateButton.Content = (_compact ? "Đưa vào" : "Đưa HS vào thi") + (late > 0 ? $" ({late} chờ)" : "");
        bool anyFinal = record is not null && record.Results.Values.Any(r => r.Final);
        PublishScoreButton.Allow(anyFinal, "Chưa có học sinh nào nộp bài.");
        PublishReviewButton.Allow(anyFinal, "Chưa có học sinh nào nộp bài.");
        bool hasRun = (record?.RunId ?? RunId) is not null;
        RankingButton.Allow(hasRun, "Chưa có kỳ thi nào.");
        StopButton.Allow(running, noExam);
        CancelButton.Allow(lobby, running ? "Ca thi đã bắt đầu. Muốn dừng thì bấm Kết thúc & thu bài." : "Không có phòng chờ nào đang mở.");
        MonitorButton.Allow(record is { InLobby: false }, noExam);
        ExportButton.Allow(hasRun, "Chưa có kỳ thi nào.");
    }

    // ── Bố cục theo bề rộng cửa sổ ──

    /// <summary>Cửa sổ hẹp: nút ghi nhãn ngắn (rê chuột xem đủ), ẩn cột phụ của bảng, cột trái hẹp lại.</summary>
    private bool _compact, _sized, _minorHidden, _codeHidden;
    private readonly Dictionary<Wpf.Ui.Controls.Button, string?> _tips = [];

    /// <summary>Hẹp: ẩn điểm từng phần, giờ nộp, lớp (rê chuột vào Tổng điểm xem điểm từng phần). Cột Ca chỉ có số khi xem cả kỳ thi.</summary>
    private void UpdateColumns()
    {
        var minor = _minorHidden ? Visibility.Collapsed : Visibility.Visible;
        ClassColumn.Visibility = SubmittedColumn.Visibility = minor;
        ChoiceColumn.Visibility = TrueFalseColumn.Visibility = ShortColumn.Visibility = minor;
        bool run = ViewRun.IsChecked == true;
        SessionColumn.Visibility = run ? Visibility.Visible : Visibility.Collapsed;
        CodeColumn.Visibility = _codeHidden || (run && _minorHidden) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Layout_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double page = e.NewSize.Width;
        SetupColumn.Width = new GridLength(page < 1250 ? 320 : 380);
        HistoryColumn.Width = new GridLength(page < 1000 ? 260 : 380);
        double right = page - SetupColumn.Width.Value - 14;
        bool compact = right < 1060;
        // nút xếp gọn trong một hàng: hẹp nữa thì bỏ nhãn nhóm
        SessionGroupLabel.Visibility = ResultGroupLabel.Visibility = right < 760 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var tile in _statTiles) tile.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        // thấp hơn mức này thì cả cột phải cuộn dọc thay vì che mất bảng và nhật ký
        // hẹp: 6 ô số liệu xếp hai hàng để số không bị cắt
        StatsPanel.Columns = right < 700 ? 3 : 6;
        bool scrolls = e.NewSize.Height < 640;
        MonitorPanel.Height = scrolls ? 780 : e.NewSize.Height;
        MonitorPanel.Margin = new Thickness(0, 0, scrolls ? 14 : 0, 0);
        _minorHidden = right < 1000;
        _codeHidden = right < 720;
        UpdateColumns();
        if (_sized && compact == _compact) return;
        (_sized, _compact) = (true, compact);
        (Wpf.Ui.Controls.Button Button, string Full, string Short)[] labels =
        [
            (ExtendButton, "+5 phút", "+5′"), (StopButton, "Kết thúc & thu bài", "Thu bài"), (CancelButton, "Đóng phòng chờ", "Đóng chờ"),
            (PublishScoreButton, "Công bố điểm", "Công bố"), (PublishReviewButton, "Mở bài chữa", "Bài chữa"), (MonitorButton, "Xem màn hình HS", "Màn hình"),
            (ExportButton, "Xuất bảng điểm Excel", "Excel"), (RankingButton, "Thống kê & xếp hạng", "Xếp hạng"), (PollButton, "Bình chọn nhanh", "Bình chọn"),
        ];
        foreach (var (button, full, shortText) in labels)
        {
            button.Content = compact ? shortText : full;
            // nhãn ngắn: tooltip ghi lại tên đầy đủ trước lời giải thích
            if (!_tips.ContainsKey(button)) _tips[button] = button.Tip() as string;
            button.SetTip(compact ? full + (_tips[button] is { } tip ? "\n" + tip : "") : _tips[button]);
        }
        foreach (var b in new[] { BeginButton, PauseButton, ExtendButton, LateButton, StopButton, CancelButton, PublishScoreButton, PublishReviewButton,
                     MonitorButton, ExportButton, RankingButton, PollButton })
        {
            b.Padding = compact ? new Thickness(8, 6, 8, 6) : new Thickness(12, 6, 12, 6);
            b.Margin = compact ? new Thickness(0, 0, 6, 8) : new Thickness(0, 0, 8, 8);
        }
        UpdateButtons(Current);
    }

    private enum RowKind { NoName, Ready, Late, Working, Submitted, Offline, Missed, NotYet }

    private static StatusTone ToneOf(RowKind kind) => kind switch
    {
        RowKind.Ready or RowKind.Submitted => StatusTone.Good,
        RowKind.Working => StatusTone.Busy,
        RowKind.Late => StatusTone.Warn,
        RowKind.Offline or RowKind.Missed => StatusTone.Error,
        _ => StatusTone.Neutral,
    };

    /// <summary>Dòng của ca đang mở: mọi máy đã nhận danh sách tên / đề.</summary>
    private List<ExamRow> SessionRows(QuizRecord record, DateTimeOffset now)
    {
        var rosterIndex = record.Roster.Select((n, i) => (n, i)).ToDictionary(x => QuizNames.Key(x.n), x => x.i);
        var machines = record.LobbyMachines.Concat(record.Machines).Concat(record.Results.Keys).Distinct(StringComparer.OrdinalIgnoreCase);
        var rows = new List<ExamRow>();
        foreach (var m in machines)
        {
            record.Results.TryGetValue(m, out var r);
            string? joined = record.Joined.GetValueOrDefault(m);
            string name = joined ?? (r?.StudentName is { Length: > 0 } n ? n : "");
            bool online = _host.RowFor(m)?.Online == true;
            bool started = record.Machines.Contains(m, StringComparer.OrdinalIgnoreCase);
            var (kind, status) = record.Transferred.TryGetValue(m, out var movedTo) ? (RowKind.NotYet, "Đã đổi sang " + movedTo)
                : r is { Final: true } ? (RowKind.Submitted, "Đã nộp")
                : record.StoppedAt is not null ? (started ? (RowKind.Missed, "Không nộp") : (RowKind.NotYet, "Không vào thi"))
                : !online ? (RowKind.Offline, "Mất kết nối")
                : started && record.IsPaused ? (RowKind.Late, "Tạm dừng")
                : started ? (RowKind.Working, r is null ? "Đang mở đề" : $"Đang làm {r.AnsweredCount}/{record.Key.Count}")
                : joined is not null ? (record.InLobby ? (RowKind.Ready, "Sẵn sàng") : (RowKind.Late, "Sẵn sàng (chưa vào)"))
                : (RowKind.NoName, "Chưa chọn tên");
            if (record.Transferred.ContainsKey(m) && name.Length == 0 && r?.StudentName is { Length: > 0 } rn) name = rn;
            var row = Fill(new ExamRow { Key = m, Machine = m, Name = name.Length > 0 ? name : "—", Kind = kind, Status = status }, record, r, m, now);
            row.CanControl = online;
            row.CanUnjoin = joined is not null && !started && record.StoppedAt is null;
            if (joined is not null && record.Roster.Count > 0 && !rosterIndex.ContainsKey(QuizNames.Key(joined))) row.Warning = "Ngoài DS lớp" + (row.Warning.Length > 0 ? " · " + row.Warning : "");
            rows.Add(row);
        }
        // HS đã chọn tên theo thứ tự danh sách lớp, rồi máy chưa chọn tên
        rows = rows.OrderBy(x => x.Kind == RowKind.NoName).ThenBy(x => rosterIndex.GetValueOrDefault(QuizNames.Key(x.Name), int.MaxValue))
            .ThenBy(x => x.Name, StringComparer.CurrentCulture).ThenBy(x => x.Machine, StringComparer.OrdinalIgnoreCase).ToList();
        for (int i = 0; i < rows.Count; i++) rows[i].Index = i + 1;
        return rows;
    }

    /// <summary>Dòng cả kỳ thi: mỗi HS của lớp một dòng (chưa thi cũng có), thêm HS ngoài danh sách.</summary>
    private List<ExamRow> RunRows(string runId)
    {
        var sessions = _book.SessionsOf(runId);
        if (sessions.Count == 0) return [];
        var cls = _host.Classes().FirstOrDefault(c => c.Id == sessions[0].ClassId);
        var now = DateTimeOffset.UtcNow;
        return _book.RunResults(runId, cls is null ? null : QuizNames.Roster(cls.Students.Select(s => s.FullName))).Select(e =>
        {
            if (e.Record is not { } rec) return new ExamRow { Key = "#" + e.StudentName, Index = e.Index, Name = e.StudentName, Kind = RowKind.NotYet, Status = "Chưa thi" };
            var (kind, status) = e.Result is { Final: true } ? (RowKind.Submitted, "Đã nộp")
                : rec.StoppedAt is not null ? (RowKind.Missed, "Không nộp")
                : rec.InLobby ? (RowKind.Ready, "Sẵn sàng") : (RowKind.Working, "Đang thi");
            var row = Fill(new ExamRow { Key = "#" + e.StudentName + "|" + rec.Args.Id, Index = e.Index, Name = e.StudentName, Machine = e.Machine ?? "",
                Session = rec.Session.ToString(), Kind = kind, Status = status }, rec, e.Result, e.Machine, now);
            if (!e.InRoster && cls is not null) row.Warning = "Ngoài DS lớp" + (row.Warning.Length > 0 ? " · " + row.Warning : "");
            row.CanControl = false;
            return row;
        }).ToList();
    }

    /// <summary>Thời gian làm, giờ nộp, điểm từng phần, vi phạm.</summary>
    private static ExamRow Fill(ExamRow row, QuizRecord record, QuizResult? r, string? machine, DateTimeOffset now)
    {
        row.ClassName = record.ClassName ?? "";
        if (machine is not null) row.Code = record.Codes.GetValueOrDefault(machine) ?? (record.VariantMode == VariantModes.None && record.Machines.Contains(machine, StringComparer.OrdinalIgnoreCase) ? "Chung" : "");
        if (!record.InLobby && machine is not null && record.Machines.Contains(machine, StringComparer.OrdinalIgnoreCase))
        {
            var end = r is { Final: true } ? r.UpdatedAt : record.StoppedAt ?? now;
            row.Duration = Format(record.WorkTime(end));
        }
        if (r is { Final: true }) row.SubmittedAt = r.UpdatedAt.ToLocalTime().ToString("HH:mm");
        if (r is not null)
        {
            var b = QuizBreakdown.Of(record.Key, r);
            row.Choice = b.HasChoice ? $"{b.Choice:0.##}" : "";
            row.TrueFalse = b.HasTrueFalse ? $"{b.TrueFalse:0.##}" : "";
            row.Short = b.HasShort ? $"{b.Short:0.##}" : "";
            row.Total = r.Score is { } s ? $"{s:0.##}" : "";
        }
        int v = machine is null ? 0 : record.Violations(machine);
        string? note = machine is null ? null : record.Notes.GetValueOrDefault(machine);
        row.Warning = string.Join(" · ", new[] { note, v > 0 ? $"⚠ {v} vi phạm" : null }.Where(x => x is not null));
        return row;
    }

    private static void Sync(ObservableCollection<ExamRow> target, List<ExamRow> fresh)
    {
        if (target.Count == fresh.Count && target.Select(r => r.Key).SequenceEqual(fresh.Select(r => r.Key)))
        {
            for (int i = 0; i < fresh.Count; i++) target[i].CopyFrom(fresh[i]);
            return;
        }
        target.Clear();
        foreach (var r in fresh) target.Add(r);
    }

    private bool MatchesSearch(ExamRow r)
    {
        string q = QuizNames.Key(SearchBox.Text);
        return q.Length == 0 || QuizNames.Key(r.Name).Contains(q, StringComparison.Ordinal) || r.Machine.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        _view.Refresh();
        EmptyBox.Visibility = _view.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
    }

    private void View_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        UpdateColumns();
        Refresh();
    }

    private void RowControl_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ExamRow { Machine.Length: > 0 } row) _host.ControlMachine(row.Machine);
    }

    private void RowUnjoin_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ExamRow row || Current is not { } record) return;
        if (_book.Unjoin(record.Args.Id, row.Machine)) Log($"Gỡ tên {row.Name} khỏi máy {row.Machine}: em chọn lại tên");
        Refresh();
    }

    private void Grid_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (Grid.SelectedItem is ExamRow { CanControl: true } row) _host.ControlMachine(row.Machine);
    }

    // ── Nhật ký giám sát ──

    private void Log(string text)
    {
        _log.Insert(0, $"{DateTime.Now:HH:mm:ss}  {text}");
        while (_log.Count > 300) _log.RemoveAt(_log.Count - 1);
    }

    private void OnJoin(QuizRecord record, string machine, string? name, string? error) => Dispatcher.BeginInvoke(() =>
    {
        if (record.Args.Id != _currentId) return;
        if (error is null)
            Log(name is null ? $"{machine}: bỏ chọn tên (chọn lại)"
                : $"{machine}: {name} sẵn sàng" + (record.Roster.Count > 0 && !record.Roster.Any(n => QuizNames.Same(n, name)) ? " (HS ngoài danh sách lớp, tự gõ tên)" : ""));
        else if (error == QuizJoinErrors.Taken)
            Log($"⚠ {machine}: chọn trùng tên \"{name}\" (đã có máy khác chọn), đã từ chối");
        else if (error == QuizJoinErrors.NotInRoster)
            Log($"⚠ {machine}: gõ tên \"{name}\" không có trong danh sách lớp, đã từ chối");
        else if (error != QuizJoinErrors.Started)
            Log($"⚠ {machine}: chọn tên \"{name}\" bị từ chối ({QuizJoinErrors.Text(error)})");
    });

    /// <summary>Vi phạm thi nghiêm ngặt và mất kết nối của ca đang mở.</summary>
    private void WatchEvents(QuizRecord? record)
    {
        if (record is null || record.StoppedAt is not null) return;
        int seen = _eventsSeen.GetValueOrDefault(record.Args.Id);
        var events = record.Events.ToList();
        foreach (var ev in events.Skip(seen).Where(e => ExamEventKinds.IsViolation(e.Kind)))
            Log($"⚠ {ev.Machine} ({record.Joined.GetValueOrDefault(ev.Machine) ?? "?"}): {ev.Text}");
        _eventsSeen[record.Args.Id] = events.Count;
        foreach (var m in record.LobbyMachines.Union(record.Machines, StringComparer.OrdinalIgnoreCase))
        {
            if (record.Submitted(m) || record.Transferred.ContainsKey(m)) continue;
            bool online = _host.RowFor(m)?.Online == true;
            if (!online && _offline.Add(m)) Log($"⚠ {m} ({record.Joined.GetValueOrDefault(m) ?? "chưa chọn tên"}): mất kết nối");
            else if (online && _offline.Remove(m)) Log($"{m}: kết nối lại");
        }
    }

    // ── Cửa sổ theo dõi, xuất Excel, bình chọn ──

    private void Monitor_Click(object sender, RoutedEventArgs e)
    {
        if (Current is { InLobby: false } record) OpenMonitor(record.Args.Id);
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
        if ((Current?.RunId ?? RunId) is { } run) ExportRun(run);
    }

    private void ExportRun(string runId)
    {
        var sessions = _book.SessionsOf(runId);
        if (sessions.Count == 0) return;
        var first = sessions[0];
        var dialog = new SaveFileDialog
        {
            Filter = "Excel (*.xlsx)|*.xlsx",
            FileName = AssignmentLimits.SafeFolderName(first.Args.Title + (first.ClassName is { Length: > 0 } c ? " - " + c : ""), "bang-diem")
                       + $" {first.StartedAt.ToLocalTime():yyyyMMdd}.xlsx",
        };
        if (dialog.ShowDialog(OwnerWindow) != true) return;
        var cls = _host.Classes().FirstOrDefault(x => x.Id == first.ClassId);
        try { QLPM.Reports.QuizExcel.ExportRun(dialog.FileName, sessions, _book.RunResults(runId, cls is null ? null : QuizNames.Roster(cls.Students.Select(s => s.FullName)))); }
        catch (IOException ex) { FluentMessageBox.Show(OwnerWindow!, "Không ghi được file (đang mở trong Excel?): " + ex.Message, "Xuất bảng điểm", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void Poll_Click(object sender, RoutedEventArgs e)
    {
        var window = new PollWindow(_host) { Owner = OwnerWindow };
        if (window.ShowDialog() == true && window.StartedId is { } id) OpenMonitor(id);
    }

    // ═══════════════ Lịch sử ═══════════════

    private sealed record HistoryItem(string? RunId, string? QuizId, string Text) { public override string ToString() => Text; }

    private void Tabs_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, Tabs)) return;
        if (Tabs.SelectedIndex == 2) { FillProgressClasses(); return; }
        if (Tabs.SelectedIndex != 1) return;
        var old = HistoryList.SelectedItem as HistoryItem;
        HistoryList.Items.Clear();
        var items = _book.Runs.Select(g => (At: g[^1].StartedAt, Item: new HistoryItem(g[0].RunId, null,
                $"{g[0].Args.Title}\n     {(g[0].ClassName is { Length: > 0 } c ? "Lớp " + c + " · " : "")}{g.Count} ca · " +
                $"{g.Sum(r => r.Results.Values.Count(x => x.Final))} bài nộp · {g[0].StartedAt.ToLocalTime():dd/MM/yyyy}")))
            .Concat(_book.All.Where(r => !r.IsSession).Select(r => (At: r.StartedAt, Item: new HistoryItem(null, r.Args.Id,
                $"{r.Args.Title}\n     {(r.Args.Mode == QuizModes.Poll ? "Bình chọn" : "Bài thi (không theo ca)")} · " +
                $"{r.Results.Values.Count(x => x.Final)} bài nộp · {r.StartedAt.ToLocalTime():dd/MM/yyyy HH:mm}"))))
            .OrderByDescending(x => x.At).Select(x => x.Item);
        foreach (var item in items) HistoryList.Items.Add(item);
        HistoryList.SelectedItem = HistoryList.Items.OfType<HistoryItem>().FirstOrDefault(i => old is not null && i.RunId == old.RunId && i.QuizId == old.QuizId)
                                   ?? (HistoryList.Items.Count > 0 ? HistoryList.Items[0] : null);
        if (HistoryList.Items.Count == 0) ShowHistory(null);
    }

    private void History_Changed(object sender, SelectionChangedEventArgs e) => ShowHistory(HistoryList.SelectedItem as HistoryItem);

    private void ShowHistory(HistoryItem? item)
    {
        HistoryExportButton.Allow(item is not null, "Chọn một kỳ thi trong danh sách.");
        HistoryMonitorButton.Allow(item is not null, "Chọn một kỳ thi trong danh sách.");
        HistoryRankingButton.Allow(item?.RunId is not null, item is null ? "Chọn một kỳ thi trong danh sách." : "Chỉ có với kỳ thi mở theo ca.");
        var analyzed = item?.RunId is { } r0 ? _book.SessionsOf(r0) : item?.QuizId is { } q0 && _book.Get(q0) is { Args.Mode: QuizModes.Exam } one ? [one] : [];
        QuestionGrid.ItemsSource = QLPM.Core.Classroom.QuestionStat.Analyze(analyzed).Select(q => new QuestionRow(q)).ToList();
        if (item is null)
        {
            HistoryTitle.Text = "Chưa có kỳ thi nào";
            HistoryInfo.Text = "Mở ca thi ở tab Tổ chức thi; kết quả mọi ca lưu ở đây.";
            Sync(_historyRows, []);
            return;
        }
        var now = DateTimeOffset.UtcNow;
        if (item.RunId is { } run)
        {
            var sessions = _book.SessionsOf(run);
            var rows = RunRows(run);
            var finals = sessions.SelectMany(s => s.Results.Values.Where(r => r.Final && r.Score is not null)).ToList();
            HistoryTitle.Text = sessions[0].Args.Title + (sessions[0].ClassName is { Length: > 0 } c ? " · Lớp " + c : "");
            HistoryInfo.Text = $"{sessions.Count} ca (" + string.Join(", ", sessions.Select(s => $"ca {s.Session} lúc {s.StartedAt.ToLocalTime():dd/MM HH:mm}")) + ") · " +
                               $"{rows.Count(r => r.Kind == RowKind.Submitted)} đã nộp · {rows.Count(r => r.Kind == RowKind.NotYet)} chưa thi" +
                               (finals.Count > 0 ? $" · điểm TB {finals.Average(r => r.Score!.Value):0.##}" : "");
            Sync(_historyRows, rows);
            return;
        }
        if (_book.Get(item.QuizId!) is not { } record) return;
        HistoryTitle.Text = record.Args.Title;
        HistoryInfo.Text = (record.Args.Mode == QuizModes.Poll ? "Bình chọn nhanh" : $"Bài thi {record.Key.Count} câu") + $" · {record.StartedAt.ToLocalTime():dd/MM/yyyy HH:mm}";
        var list = record.Machines.Concat(record.Results.Keys).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Select((m, i) =>
        {
            record.Results.TryGetValue(m, out var r);
            var (kind, status) = r is { Final: true } ? (RowKind.Submitted, "Đã nộp") : record.StoppedAt is not null ? (RowKind.Missed, "Không nộp") : (RowKind.Working, "Đang làm");
            return Fill(new ExamRow { Key = m, Index = i + 1, Machine = m, Name = r?.StudentName ?? "—", Kind = kind, Status = status }, record, r, m, now);
        }).ToList();
        Sync(_historyRows, list);
    }

    private void HistoryExport_Click(object sender, RoutedEventArgs e)
    {
        if (HistoryList.SelectedItem is not HistoryItem item) return;
        if (item.RunId is { } run) { ExportRun(run); return; }
        if (_book.Get(item.QuizId!) is not { } record) return;
        var dialog = new SaveFileDialog
        {
            Filter = "Excel (*.xlsx)|*.xlsx",
            FileName = AssignmentLimits.SafeFolderName(record.Args.Title, "ket-qua") + $" {record.StartedAt.ToLocalTime():yyyyMMdd-HHmm}.xlsx",
        };
        if (dialog.ShowDialog(OwnerWindow) != true) return;
        try { QLPM.Reports.QuizExcel.ExportRecord(dialog.FileName, record); }
        catch (IOException ex) { FluentMessageBox.Show(OwnerWindow!, "Không ghi được file (đang mở trong Excel?): " + ex.Message, "Xuất bảng điểm", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void HistoryRanking_Click(object sender, RoutedEventArgs e)
    {
        if (HistoryList.SelectedItem is HistoryItem { RunId: { } run }) new RankingWindow(_book, _host, run, null) { Owner = OwnerWindow }.Show();
    }

    /// <summary>Một dòng bảng phân tích câu.</summary>
    private sealed class QuestionRow(QLPM.Core.Classroom.QuestionStat q)
    {
        public int Number => q.Number;
        public string Text => q.Text;
        public string Kind => q.Kind;
        public string Key => q.Key;
        public double Rate => Math.Round(q.RightRate * 100, 1);
        public string RateText => q.Answered == 0 ? "—" : $"{q.Right}/{q.Answered} ({q.RightRate:0%})";
        public StatusTone Tone => q.RightRate < 0.4 ? StatusTone.Error : q.RightRate < 0.7 ? StatusTone.Warn : StatusTone.Good;
        public string Average => $"{q.AverageScore:0.##}/{q.Points:0.##}";
        public string CommonWrong => q.CommonWrong ?? "";
    }

    // ═══════════════ Tiến bộ từng học sinh ═══════════════

    private ProgressMatrix? _progress;

    private void FillProgressClasses()
    {
        string? keep = (ProgressClassBox.SelectedItem as ClassItem)?.Class?.Id;
        var used = _book.Runs.Where(g => g[0].SaveProgress && g[0].ClassId is not null).Select(g => g[0].ClassId!).ToHashSet();
        _filling = true;
        ProgressClassBox.Items.Clear();
        var classes = _host.Classes();
        foreach (var c in classes.OrderBy(c => c.Grade, StringComparer.CurrentCulture).ThenBy(c => c.Name, StringComparer.CurrentCulture))
            ProgressClassBox.Items.Add(new ClassItem(c, $"Lớp {c.Name}" + ClassPromotion.YearSuffix(c, classes) + (used.Contains(c.Id) ? "" : " (chưa có kỳ thi)")));
        _filling = false;
        ProgressClassBox.SelectedItem = ProgressClassBox.Items.OfType<ClassItem>().FirstOrDefault(i => i.Class!.Id == (keep ?? Current?.ClassId ?? Class?.Id))
                                        ?? ProgressClassBox.Items.OfType<ClassItem>().FirstOrDefault(i => used.Contains(i.Class!.Id))
                                        ?? (ProgressClassBox.Items.Count > 0 ? ProgressClassBox.Items[0] : null);
        ShowProgress();
    }

    private void ProgressClass_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_filling) ShowProgress();
    }

    private void ShowProgress()
    {
        ProgressGrid.Columns.Clear();
        _progress = null;
        if ((ProgressClassBox.SelectedItem as ClassItem)?.Class is not { } cls)
        {
            ProgressInfo.Text = "Chưa có lớp nào: tạo lớp ở Quản lý lớp học.";
            ProgressGrid.ItemsSource = null;
            ProgressExportButton.Allow(false, "Chọn một lớp có kỳ thi được lưu vào hồ sơ tiến bộ.");
            return;
        }
        var m = _progress = QuizProgress.Build(_book, cls.Id, QuizNames.Roster(cls.Students.Select(s => s.FullName)));
        ProgressExportButton.Allow(m.Columns.Count > 0, "Lớp này chưa có kỳ thi nào lưu vào hồ sơ tiến bộ.");
        int up = m.Rows.Count(r => r.Trend >= 0.5), down = m.Rows.Count(r => r.Trend <= -0.5);
        ProgressInfo.Text = m.Columns.Count == 0 ? "Lớp chưa có kỳ thi nào được lưu vào hồ sơ tiến bộ."
            : $"{m.Columns.Count} kỳ thi · {m.Rows.Count} HS · ▲ {up} tiến bộ · ▼ {down} sa sút";
        ProgressGrid.Columns.Add(new DataGridTextColumn { Header = "STT", Binding = new Binding("Index"), Width = DataGridLength.Auto, MinWidth = 50 });
        ProgressGrid.Columns.Add(new DataGridTextColumn { Header = "Họ và tên", Binding = new Binding("Name"), Width = DataGridLength.Auto, MinWidth = 200 });
        for (int i = 0; i < m.Columns.Count; i++)
            ProgressGrid.Columns.Add(new DataGridTextColumn
            {
                Header = ProgressHeader(m.Columns[i].Title, m.Columns[i].At), Binding = new Binding($"Scores[{i}]"), Width = 140,
            });
        ProgressGrid.Columns.Add(new DataGridTextColumn { Header = "Điểm TB", Binding = new Binding("Average"), Width = DataGridLength.Auto, MinWidth = 80, FontWeight = FontWeights.Bold });
        ProgressGrid.Columns.Add(new DataGridTextColumn { Header = "Xu hướng", Binding = new Binding("Trend"), Width = DataGridLength.Auto, MinWidth = 100 });
        ProgressGrid.ItemsSource = m.Rows.Select((r, i) => new
        {
            Index = i + 1,
            Name = r.Name + (r.InClass ? "" : " (ngoài DS)"),
            Scores = r.Scores.Select(x => x is { } v ? v.ToString("0.##") : "").ToList(),
            Average = r.Average is { } a ? a.ToString("0.##") : "",
            Trend = r.Trend switch { null => "", >= 0.5 => $"▲ +{r.Trend:0.##}", <= -0.5 => $"▼ {r.Trend:0.##}", _ => $"= {r.Trend:+0.##;-0.##;0}" },
        }).ToList();
    }

    /// <summary>Tiêu đề cột của bảng tiến bộ: tên kỳ thi tối đa hai dòng, rê chuột xem đủ, rồi tới ngày thi.</summary>
    private static StackPanel ProgressHeader(string title, DateTimeOffset at)
    {
        var name = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 40 };
        var date = new TextBlock { Text = at.ToLocalTime().ToString("dd/MM") };
        foreach (var t in new[] { name, date }) t.SetResourceReference(TextBlock.ForegroundProperty, "TableHeaderTextBrush");
        return new StackPanel { ToolTip = title, Children = { name, date } };
    }

    private void ProgressExport_Click(object sender, RoutedEventArgs e)
    {
        if (_progress is not { Columns.Count: > 0 } m || (ProgressClassBox.SelectedItem as ClassItem)?.Class is not { } cls) return;
        var dialog = new SaveFileDialog
        {
            Filter = "Excel (*.xlsx)|*.xlsx",
            FileName = AssignmentLimits.SafeFolderName("Tien bo - Lop " + cls.Name, "tien-bo") + $" {DateTime.Now:yyyyMMdd}.xlsx",
        };
        if (dialog.ShowDialog(OwnerWindow) != true) return;
        try { QLPM.Reports.QuizExcel.ExportProgress(dialog.FileName, "Lớp " + cls.Name, m); }
        catch (IOException ex) { FluentMessageBox.Show(OwnerWindow!, "Không ghi được file (đang mở trong Excel?): " + ex.Message, "Xuất Excel", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void HistoryMonitor_Click(object sender, RoutedEventArgs e)
    {
        if (HistoryList.SelectedItem is not HistoryItem item) return;
        string? id = item.QuizId ?? (item.RunId is { } run ? _book.SessionsOf(run).LastOrDefault(s => !s.InLobby)?.Args.Id : null);
        if (id is not null) OpenMonitor(id);
    }

    /// <summary>Một dòng bảng giám sát / bảng điểm.</summary>
    private sealed class ExamRow : INotifyPropertyChanged
    {
        private int _index;
        private string _code = "", _className = "";
        private string _name = "", _session = "", _machine = "", _duration = "", _submittedAt = "", _choice = "", _trueFalse = "", _short = "",
            _total = "", _status = "", _warning = "";
        private RowKind _kind;
        private bool _canControl, _canUnjoin;

        public required string Key { get; init; }
        public RowKind Kind { get => _kind; set { if (_kind != value) { _kind = value; Changed(nameof(Kind)); Changed(nameof(Tone)); } } }
        public StatusTone Tone => ToneOf(_kind);
        public int Index { get => _index; set => Set(ref _index, value); }
        public string Name { get => _name; set => Set(ref _name, value); }
        public string Session { get => _session; set => Set(ref _session, value); }
        public string Code { get => _code; set => Set(ref _code, value); }
        public string ClassName { get => _className; set => Set(ref _className, value); }
        public string Machine { get => _machine; set => Set(ref _machine, value); }
        public string Duration { get => _duration; set => Set(ref _duration, value); }
        public string SubmittedAt { get => _submittedAt; set => Set(ref _submittedAt, value); }
        public string Choice { get => _choice; set => Set(ref _choice, value); }
        public string TrueFalse { get => _trueFalse; set => Set(ref _trueFalse, value); }
        public string Short { get => _short; set => Set(ref _short, value); }
        public string Total { get => _total; set { if (_total != value) { _total = value; Changed(nameof(Total)); Changed(nameof(TotalTip)); } } }
        /// <summary>Điểm từng phần (cột TN / Đ/S / TL ngắn bị ẩn khi cửa sổ hẹp).</summary>
        public string? TotalTip => Total.Length == 0 ? null
            : string.Join(" · ", new[] { ("Trắc nghiệm", Choice), ("Đúng/Sai", TrueFalse), ("Trả lời ngắn", Short) }.Where(x => x.Item2.Length > 0).Select(x => $"{x.Item1}: {x.Item2}"))
              is { Length: > 0 } parts ? parts : null;
        public string Status { get => _status; set => Set(ref _status, value); }
        public string Warning { get => _warning; set => Set(ref _warning, value); }
        public bool CanControl { get => _canControl; set => Set(ref _canControl, value); }
        public bool CanUnjoin { get => _canUnjoin; set => Set(ref _canUnjoin, value); }

        public void CopyFrom(ExamRow o)
        {
            Kind = o.Kind;
            Index = o.Index; Name = o.Name; Session = o.Session; Code = o.Code; ClassName = o.ClassName; Machine = o.Machine; Duration = o.Duration; SubmittedAt = o.SubmittedAt;
            Choice = o.Choice; TrueFalse = o.TrueFalse; Short = o.Short; Total = o.Total; Status = o.Status; Warning = o.Warning;
            CanControl = o.CanControl; CanUnjoin = o.CanUnjoin;
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        private void Set<T>(ref T field, T value, [CallerMemberName] string name = "")
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return;
            field = value;
            Changed(name);
        }
    }
}
