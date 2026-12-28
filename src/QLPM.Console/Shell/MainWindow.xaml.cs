using QLPM.Ui;
using System.Collections;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using QLPM.Core;
using QLPM.Core.Admin;
using QLPM.Core.Audit;
using QLPM.Core.Config;
using QLPM.Core.Logging;
using QLPM.Core.Net;
using QLPM.Core.Protocol;
using QLPM.Core.Security;
using QLPM.Core.Teacher;
using QLPM.Console.Common;
using QLPM.Console.Features.Assignments;
using QLPM.Console.Features.Classroom;
using QLPM.Console.Features.Classroom.Map;
using QLPM.Console.Features.Exams;
using QLPM.Console.Features.Lessons;
using QLPM.Console.Features.Machines;
using QLPM.Console.Features.Reports;
using QLPM.Console.Features.ScreenShare;

namespace QLPM.Console.Shell;

public partial class MainWindow : Wpf.Ui.Controls.FluentWindow, QuizPage.IHost, LessonPage.IHost, AssignmentsPage.IHost, ControlWindow.IProjectionHost
{
    /// <summary>Bật máy theo đợt để tránh sụt áp khi cả phòng khởi động cùng lúc.</summary>
    private const int WakeBatchSize = 5;
    private static readonly TimeSpan WakeBatchDelay = TimeSpan.FromSeconds(3);
    /// <summary>Cỡ ảnh màn hình đang dùng; đổi theo ô "Chất lượng ảnh" (Tự động: theo số máy trực tuyến).</summary>
    private ThumbnailSettings Thumbs = new(MaxWidth: 400, IntervalMs: 1000);

    private static ThumbnailSettings ThumbsFor(string quality, int online) => quality switch
    {
        "high" => new(640, 1000),
        "medium" => new(400, 1000),
        "low" => new(240, 2000),
        _ => online <= 8 ? new(560, 1000) : online <= 20 ? new(400, 1000) : online <= 40 ? new(320, 1500) : new(240, 2000),
    };

    private readonly ObservableCollection<StudentRow> _rows = [];
    private readonly ObservableCollection<LogEntry> _log = [];
    private const int MaxLog = 5000;
    private static string LogPath => Path.Combine(QlpmPaths.UserDataDir, "logs", "console.log");
    private readonly Dictionary<string, StudentRow> _rowsByMachine = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _ticker = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger _logger;
    private readonly TeacherSettings _settings;
    private readonly QLPM.Console.Features.Ai.AiService _ai;
    private readonly AuditLog _audit;
    private readonly QLPM.Core.Classroom.AssignmentBook _assignments;
    private readonly AssignmentDispatcher _assignmentSender;
    private readonly ReturnDispatcher _assignmentReturns;
    private readonly QLPM.Core.Classroom.AssignmentDraftStore _assignmentDrafts;
    private readonly QLPM.Core.Classroom.AssignmentTemplateLibrary _assignmentTemplates = new(QlpmPaths.TemplatesDir);
    /// <summary>Báo hết giờ nộp bài, chạy dù đang mở trang nào.</summary>
    private readonly DispatcherTimer _dueTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly QLPM.Core.Classroom.QuizBook _quizzes;
    private readonly QuizResync _quizResync;
    /// <summary>Ghi câu trả lời lưu tạm xuống đĩa, để Console tắt giữa giờ thi vẫn còn bài.</summary>
    private readonly DispatcherTimer _quizFlush = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly QLPM.Core.Classroom.LessonBoard _lessons = new();
    /// <summary>Lớp học, học sinh (dùng chung mọi phòng) và thư viện đề thi.</summary>
    private readonly QLPM.Core.Classroom.ClassBook _classBook = new(QLPM.Core.Classroom.ClassBook.DefaultPath);
    private readonly QLPM.Core.Classroom.ExamLibrary _examLibrary = new(QLPM.Core.Classroom.ExamLibrary.DefaultFolder);
    private TeacherIdentity? _identity;
    private TeacherServer? _server;
    private MachineRoster? _roster;
    private PresentationController? _presentation;
    private WebPolicyArgs? _webPolicy;
    /// <summary>Gia hạn chính sách web mỗi 60s (hạn thuê 180s): Console tắt thì máy HS tự gỡ chặn.</summary>
    private readonly DispatcherTimer _webRenew = new() { Interval = TimeSpan.FromSeconds(60) };

    public MainWindow()
    {
        InitializeComponent();
        Application.Current.SessionEnding += (_, _) => _exitConfirmed = true;
        // Logo ở thanh tiêu đề: khung 16 px vẽ riêng (khung lớn hơn khi DPI cao)
        AppTitleBar.Icon = new Wpf.Ui.Controls.ImageIcon
        {
            Source = AppIcon.Frame(16, System.Windows.Media.VisualTreeHelper.GetDpi(this)),
            Width = 16,
            Height = 16,
        };
        // Tên đọc màn hình / UI Automation của nút thanh công cụ = chữ trên nút
        foreach (var button in ToolBarPanel.Children.OfType<ButtonBase>())
            if (button.Content is StackPanel { Children.Count: > 1 } panel && panel.Children[1] is TextBlock label)
                System.Windows.Automation.AutomationProperties.SetName(button, label.Text.Replace(" ▾", ""));
        TileList.ItemsSource = _rows;
        StudentGrid.ItemsSource = _rows;
        RoomMap.SelectionChanged += (_, _) => UpdateCommandButtons();
        RoomMap.MachineActivated += OpenControl;
        _rows.CollectionChanged += (_, _) => RoomMap.SyncRows(_rows);
        // Nhật ký các lần chạy trước (đọc trước khi mở logger để không lặp dòng của lần này)
        foreach (var old in LogFileReader.ReadRecent(LogPath, MaxLog)) _log.Add(new LogEntry(old.Time, old.Level, old.Text));
        _logView = System.Windows.Data.CollectionViewSource.GetDefaultView(_log);
        _logView.Filter = o => o is LogEntry l && MatchesLogFilter(l);
        LogGrid.ItemsSource = _logView;

        _loggerFactory = LoggerFactory.Create(b => b
            .SetMinimumLevel(LogLevel.Debug)
            .AddProvider(new FileLoggerProvider(LogPath, LogLevel.Debug))
            .AddProvider(new UiLoggerProvider(AppendLog)));
        _logger = _loggerFactory.CreateLogger("Console");

        _settings = TeacherSettings.LoadOrDefault(TeacherSettings.DefaultPath);
        if (ArgValue("--listen") is { } listen) _settings.ListenAddress = listen;
        if (ArgValue("--room") is { } room) _settings.RoomId = room;
        ClassBox.Text = _settings.ClassName;
        ToolBarCollapse.IsExpanded = !_settings.ToolbarCollapsed;
        ToolBarCollapse.Toggled += expanded => SaveSetting(s => s.ToolbarCollapsed = !expanded);
        InitSidebar();
        ApplySidebar(_settings.SidebarCollapsed, animate: false);
        CodeBox.Text = _settings.AssignmentCode;
        foreach (ComboBoxItem item in QualityBox.Items)
            if ((string)item.Tag == _settings.ThumbQuality) QualityBox.SelectedItem = item;
        if (QualityBox.SelectedItem is null) QualityBox.SelectedIndex = 0;
        _view = System.Windows.Data.CollectionViewSource.GetDefaultView(_rows);
        _view.Filter = o => o is StudentRow row && MatchesFilter(row);
        (_settings.Theme switch { "light" => ThemeLight, "dark" => ThemeDark, _ => ThemeSystem }).IsChecked = true;
        (_settings.RoomView switch { "list" => ViewList, "map" => ViewMap, _ => ViewTiles }).IsChecked = true;
        _themeReady = true;
        PresentLockCheck.IsChecked = _settings.PresentLockInput;
        RequireAuthCheck.IsChecked = _settings.RequireMachineAuth;
        _ai = new QLPM.Console.Features.Ai.AiService(_settings, () => _settings.Save(TeacherSettings.DefaultPath),
            new QLPM.Core.Ai.AiKeyStore(QLPM.Core.Ai.AiKeyStore.DefaultPath));
        AiSettings.Attach(_ai);
        BackupSettings.Attach(this);
        SyncQualitySettings();
        _audit = new AuditLog(Path.Combine(QlpmPaths.UserDataDir, "audit", "console-audit.jsonl"));
        if (AuditLog.Verify(_audit.FilePath) is { } broken)
        {
            _audit.Append("audit.broken", new { line = broken });
            Dispatcher.BeginInvoke(() => _logger.LogError("Nhật ký hoạt động bị sửa hoặc hỏng từ dòng {Line} ({Path}).", broken, _audit.FilePath));
        }
        // Mặc định C:\QLPM\Bài nộp (không để Documents: OneDrive/Controlled Folder Access chặn ghi), đổi được ở trình cài và Cài đặt
        var submissionFolders = QLPM.Core.Classroom.SubmissionFolders.Load();
        _assignments = new QLPM.Core.Classroom.AssignmentBook(Path.Combine(QlpmPaths.UserDataDir, "assignments"), submissionFolders);
        InitSubmissionFolders();
        if (_assignments.BrokenFiles.Count > 0)
            Dispatcher.BeginInvoke(() => _logger.LogWarning("Không đọc được {Count} file bài đã giao, danh sách Giao bài thiếu các bài này: {Files}",
                _assignments.BrokenFiles.Count, string.Join(", ", _assignments.BrokenFiles)));
        _assignmentSender = new AssignmentDispatcher(_assignments, () => _server, _audit, _logger);
        _assignmentDrafts = new QLPM.Core.Classroom.AssignmentDraftStore(Path.Combine(QlpmPaths.UserDataDir, "assignments", "drafts"));
        if (_assignmentDrafts.BrokenFiles.Count > 0) _logger.LogWarning("Không đọc được {Count} bản nháp giao bài: {Files}", _assignmentDrafts.BrokenFiles.Count, string.Join(", ", _assignmentDrafts.BrokenFiles));
        _assignmentReturns = new ReturnDispatcher(_assignments, () => _server, _audit, _logger);
        _assignmentSender.MachineReport += (machine, text) => Dispatcher.BeginInvoke(() =>
        {
            if (_rowsByMachine.TryGetValue(machine, out var row)) row.LastResult = text;
        });
        _dueTimer.Tick += DueTimer_Tick;
        _quizzes = new QLPM.Core.Classroom.QuizBook(Path.Combine(QlpmPaths.UserDataDir, "quizzes"));
        _quizzes.LobbyChanged += record => _ = BroadcastLobbyAsync(record);
        _quizResync = new QuizResync(_quizzes, () => _server, _audit, _logger);
        _quizFlush.Tick += (_, _) => Task.Run(_quizzes.Flush).Forget();
        _quizzes.SaveFailed += (record, error) => _logger.LogError(
            "CHƯA ghi được kết quả \"{Title}\" xuống ổ đĩa: {Error}. Bài vẫn còn trong bộ nhớ và được ghi lại sau mỗi 15 giây; đừng tắt QLPM trước khi hết lỗi (kiểm tra ổ đĩa còn chỗ không).",
            record.Args.Title, error);
        // HS chọn tên sau khi đã bắt đầu, còn trong giới hạn vào trễ: tự vào thi
        _quizzes.JoinAttempted += (record, machine, name, error) =>
        {
            if (error is null && name is not null && _quizzes.CanAutoStart(record))
                Dispatcher.BeginInvoke(async () => await BeginQuizAsync(record));
        };
        _quizzes.ResultChanged += (record, r) =>
        {
            if (!r.Final) return;
            // GV đặt cho xem bài ngay sau khi nộp: gửi bài chữa (sau phản hồi nộp bài)
            if (record.ReviewTime == QLPM.Core.Classroom.ReviewTimes.OnSubmit && record.ReviewMode != QLPM.Core.Classroom.ReviewModes.None
                && _server is { } srv && QLPM.Core.Classroom.QuizBook.BuildReview(record, r.Machine, record.ReviewMode) is { } review)
                _ = Task.Delay(1500).ContinueWith(_ => srv.SendToManyAsync([r.Machine], review), TaskScheduler.Default);
            Dispatcher.BeginInvoke(() =>
            {
                if (_rowsByMachine.TryGetValue(r.Machine, out var row))
                    row.LastResult = $"Nộp \"{record.Args.Title}\": {r.StudentName}" + (r.Score is { } s ? $", {s:0.##}/{r.Max:0.##} điểm" : "");
            });
        };
        _assignments.SubmissionAdded += (record, s) => Dispatcher.BeginInvoke(() =>
        {
            if (_rowsByMachine.TryGetValue(s.Machine, out var row))
                row.LastResult = $"{(s.Collected ? "Thu bài" : "Nộp bài")} \"{record.Args.Title}\": {s.StudentName}, {s.Files.Count} file, mã {s.Receipt}";
            _logger.LogInformation("📥 {Machine} ({Student}) {Action} \"{Title}\": {Files}. Mã {Receipt}.",
                s.Machine, s.StudentName, s.Collected ? "được thu bài" : "nộp bài", record.Args.Title, string.Join(", ", s.Files), s.Receipt);
        });

        _ticker.Tick += (_, _) =>
        {
            foreach (var r in _rows) r.Tick();
            ApplyThumbQualityAsync(quiet: true).Forget();
            UpdatePresentStats();
        };
        _ticker.Start();
        _dueTimer.Start();
        _quizFlush.Start();
        _webRenew.Tick += async (_, _) => await PushWebPolicyAsync(_rows.Where(r => r.Online).ToList(), quiet: true);

    }

    private bool _reportingError;
    private DateTime _lastErrorShown;

    /// <summary>
    /// Lỗi chưa được xử lý ở giao diện. Chỉ hiện một hộp thoại mỗi phút: lỗi lặp trong bộ đếm giây sẽ chồng hộp thoại lên nhau.
    /// </summary>
    public void ReportUnexpected(Exception ex)
    {
        _logger.LogError(ex, "Lỗi không mong đợi ở giao diện.");
        if (_reportingError || DateTime.UtcNow - _lastErrorShown < TimeSpan.FromMinutes(1)) return;
        _reportingError = true;
        try
        {
            FluentMessageBox.Show(IsVisible ? this : null, "Thao tác vừa rồi gặp lỗi và có thể chưa xong. QLPM vẫn chạy tiếp; anh/chị kiểm tra lại rồi thử lần nữa.\n\n"
                + $"Chi tiết: {ex.Message}\n\nLỗi đã được ghi ở trang Nhật ký.", "QLPM gặp lỗi", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _reportingError = false; _lastErrorShown = DateTime.UtcNow; }
    }

    private static string? ArgValue(string name)
    {
        string[] args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    /// <summary>Phòng đã lưu (hoặc --room) để điền sẵn ở cửa sổ chọn phòng.</summary>
    public string CurrentRoom => _settings.RoomId;

    /// <summary>Hiện cửa sổ chọn phòng; màn hình chính chỉ hiện lại khi đã vào phòng.</summary>
    public void ShowLogin(string? error = null) => new StartWindow(this, _settings.RoomId, error).Show();

    /// <summary>Nạp khóa GV trước khi hiện cửa sổ nào; false nếu không nạp được (thoát ứng dụng).</summary>
    public bool Initialize()
    {
        try
        {
            _identity = TeacherIdentity.LoadOrCreate(TeacherIdentity.DefaultPath, out bool created);
            FingerprintBox.Text = Fingerprint.Pretty(_identity.Fingerprint);
            if (created)
            {
                _logger.LogInformation("Đã tạo khóa GV mới. Máy HS phải được cài lại student.json chứa vân tay này.");
                _audit.Append("identity.created", new { fingerprint = _identity.Fingerprint });
            }
            ExportButton.IsEnabled = true;
            LoadRotation();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Không nạp được khóa GV.");
            FluentMessageBox.Show($"Không nạp được khóa GV:\n{ex.Message}", "QLPM", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }

        if (ArgValue("--export-student") is { } exportPath) ExportStudentConfig(exportPath);
        return true;
    }

    // ───────────── Bắt đầu / dừng ─────────────

    /// <summary>Dừng phòng đang mở: ngắt mọi máy, xóa lưới.</summary>
    private async Task StopServerAsync()
    {
        if (_server is null) return;
        await StopPresentationAsync();
        _webRenew.Stop();
        _webPolicy = _webBeforeExam = null;
        _examWebBlocked = false; // mở lại phòng khi còn bài đang chạy thì ResumeExamsAsync chặn lại
        await _server.DisposeAsync();
        _server = null;
        _roster = null;
        CloseRoomRecords();
        _rows.Clear();
        _rowsByMachine.Clear();
        RoomMap.Clear();
        SetServerState(running: false);
        StatusText.Text = "Đã dừng.";
        UpdateCommandButtons();
        UpdateRotationUi();
    }

    private async void ChangeRoom_Click(object sender, RoutedEventArgs e)
    {
        if (!FluentMessageBox.Confirm(this, "Đổi phòng",
                $"Dừng phòng {_settings.RoomId}? Mọi máy học sinh của phòng sẽ mất kết nối tới khi anh/chị mở lại phòng.",
                "Dừng phòng", enterConfirms: false)) return;
        foreach (var w in _controlWindows.Values.ToList()) w.Close();
        await StopServerAsync();
        MainTabs.SelectedItem = RoomTab;
        Hide();
        ShowLogin();
    }

    /// <summary>Mở phòng (bật máy chủ TLS + tìm kiếm UDP). Trả về lỗi để hiện ở cửa sổ chọn phòng, null nếu thành công.</summary>
    public async Task<string?> StartRoomAsync(string roomName)
    {
        if (_identity is null) return "Chưa nạp được khóa GV.";
        if (_server is not null) return null;
        string room = roomName.Trim();
        if (!StudentConfig.IsValidRoomId(room)) return "Tên phòng chỉ gồm 1–32 ký tự chữ, số, '-' hoặc '_'.";
        _settings.RoomId = room;
        _settings.Save(TeacherSettings.DefaultPath);

        CheckSubmissionFolders();
        _roster = new MachineRoster(MachineRoster.PathForRoom(room));
        foreach (var entry in _roster.Entries) GetOrAddRow(entry.MachineName).UpdateRoster(entry);
        OpenRoomRecords(room);
        RoomMap.LoadRoom(room, _rows);
        // Phòng mới (chưa có máy nào): lần dựng phòng đầu tiên tự duyệt mọi máy. Từ đó, máy lạ phải chờ GV duyệt.
        _autoApprove = _roster.Entries.Count == 0;
        Thumbs = ThumbsFor(_settings.ThumbQuality, 0);

        var server = new TeacherServer(_identity, _settings, _audit, _loggerFactory.CreateLogger("Server"))
        {
            AutoThumbnails = WatchCheck.IsChecked == true ? Thumbs : null,
        };
        server.Authorize = info => TrustOf(info) == MachineTrust.Trusted;
        server.AuditTamperDetected += (machine, kind, anchor) => Dispatcher.BeginInvoke(() =>
            FluentMessageBox.Show(this, (kind == QLPM.Core.Audit.AnchorCheck.Truncated
                    ? $"Máy {machine} đã nhận lệnh ghi ở dòng {anchor.Seq} của nhật ký, nhưng nhật ký trên máy này chỉ còn {_audit.Head.Seq} dòng.\n\nNhật ký hoạt động đã bị xóa bớt hoặc bị thay bằng bản khác."
                    : $"Dòng {anchor.Seq} của nhật ký không khớp với bản máy {machine} đã nhận.\n\nNhật ký hoạt động đã bị sửa.")
                + "\n\nSự việc đã được ghi vào nhật ký. Máy HS giữ bản ghi riêng mọi lệnh đã nhận (C:\\ProgramData\\QLPM\\logs\\teacher-commands.jsonl).",
                "Nhật ký bị can thiệp", MessageBoxButton.OK, MessageBoxImage.Warning));
        server.StudentChanged += info =>
        {
            var entry = _roster?.Observe(info, _autoApprove);
            var trust = TrustOf(info);
            Dispatcher.BeginInvoke(() =>
            {
                var row = GetOrAddRow(info.MachineName);
                bool wasPending = row.Pending;
                if (entry is not null) row.UpdateRoster(entry);
                Upsert(info);
                row.Trust = trust;
                OnMachineReadyForKeys(info, trust);
                if (trust == MachineTrust.Trusted) _quizResync.OnMachineAsync(info).Forget();
                if (info.Online && !wasPending && row.Pending)
                {
                    if (trust == MachineTrust.KeyMismatch)
                        _logger.LogError("Máy {Machine} ({Address}) có khóa máy KHÁC khóa đã duyệt ({Status}): có thể máy giả mạo tên. Máy này không nhận lệnh.",
                            info.MachineName, info.RemoteAddress, MachineAuthStatus.Describe(info.AuthStatus));
                    else if (trust == MachineTrust.Unverified)
                        _logger.LogWarning("Máy {Machine} ({Address}) chưa xác thực được khóa máy ({Status}): kiểm tra dịch vụ QLPM Helper, hoặc duyệt tạm cho buổi này.",
                            info.MachineName, info.RemoteAddress, MachineAuthStatus.Describe(info.AuthStatus));
                    else
                        _logger.LogWarning("Máy mới {Machine} ({Address}) xin vào phòng: chọn máy rồi bấm Duyệt máy.", info.MachineName, info.RemoteAddress);
                }
                UpdateCommandButtons();
                RefreshFilter();
            });
        };
        server.StudentDisconnected += info =>
        {
            // Mất kết nối giữa giờ thi nghiêm ngặt (rút dây mạng, tắt Agent) là vi phạm: ghi vào bài thi.
            foreach (var q in _quizzes.All.Where(q => q.StoppedAt is null && !q.InLobby && q.Args.Lockdown is not null
                                                      && q.Machines.Contains(info.MachineName, StringComparer.OrdinalIgnoreCase)
                                                      && q.IsWorking(info.MachineName)))
                _quizzes.AddLocalEvent(q.Args.Id, info.MachineName, QLPM.Core.Classroom.ExamEventKinds.Disconnected);
            Dispatcher.BeginInvoke(() =>
            {
                // Phiên cũ đóng sau khi máy đã nối phiên mới: máy vẫn trực tuyến, đừng hiện "mất kết nối"
                if (_server?.Students.Any(s => s.SessionId != info.SessionId && string.Equals(s.MachineName, info.MachineName, StringComparison.OrdinalIgnoreCase)) == true) return;
                Upsert(info);
            });
        };
        server.ThumbnailReceived += OnThumbnail;
        server.QuizHandler = _quizzes.Accept;
        server.QuizJoinHandler = _quizzes.Join;
        server.ExamEventHandler = (machine, ev) =>
        {
            var accepted = _quizzes.AddEvent(machine, ev);
            if (accepted is not null && QLPM.Core.Classroom.ExamEventKinds.IsViolation(accepted.Kind))
                _logger.LogWarning("{Machine}: thi nghiêm ngặt: {Event}", machine, accepted.Text);
            return accepted;
        };
        server.LessonReportHandler = (machine, report) => _lessons.Accept(machine, report);
        server.SubmissionHandler = (machine, message, paths) =>
        {
            var (error, record) = _assignments.Accept(machine, message, paths);
            // Máy HS bản 0.2.0 chưa biết mã "assignment-closed" và sẽ hiện chữ sai; mã này cho ra "giáo viên không còn nhận bài này"
            if (error == "assignment-closed" && MachinesWithout([machine], AgentCaps.Assignments2).Count > 0) error = "unknown-assignment";
            return (error, record?.Receipt);
        };
        server.CollectReportHandler = _assignmentSender.OnCollectFailed;
        server.AssignmentNamesHandler = _assignmentSender.OnNames;
        server.ResultAckHandler = _assignmentReturns.OnAck;
        server.ReturnPickHandler = _assignmentReturns.OnPickAsync;
        try
        {
            server.Start();
        }
        catch (Exception ex) when (ex is SocketException or QLPM.Core.Net.PortUnavailableException)
        {
            await server.DisposeAsync();
            _roster = null;
            _rows.Clear();
            _rowsByMachine.Clear();
            RoomMap.Clear();
            _logger.LogError("Không mở được cổng TCP {Port}/UDP {DPort}: {Message}", _settings.TlsPort, _settings.DiscoveryPort, ex.Message);
            return ex is QLPM.Core.Net.PortUnavailableException
                ? ex.Message
                : $"Không mở được cổng TCP {_settings.TlsPort} hoặc UDP {_settings.DiscoveryPort}: {ex.Message}";
        }

        _server = server;
        SetServerState(running: true);
        StatusText.Text = $"Đang nghe {_settings.ListenAddress}:{server.TlsPort} (TLS), UDP {server.DiscoveryPort} — phòng {room}";
        UpdateCommandButtons();
        UpdateRotationUi();
        _ = WarnDuplicateRoomAsync(room, server.DiscoveryPort);
        ResumeExamsAsync().Forget();
        return null;
    }

    /// <summary>
    /// Máy HS cài chỉ với tên phòng sẽ KHÔNG tự ghép khi có hai máy GV cùng mở một tên phòng. Hỏi thử trong mạng
    /// ngay khi mở phòng để GV biết mà đổi tên phòng.
    /// </summary>
    private async Task WarnDuplicateRoomAsync(string room, int discoveryPort)
    {
        try
        {
            var seen = await QLPM.Core.Discovery.TeacherDiscovery.CollectAsync(room, discoveryPort, TimeSpan.FromSeconds(2),
                Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, CancellationToken.None);
            var others = seen.Where(a => !Fingerprint.Matches(a.Fingerprint, _identity?.Fingerprint)).ToList();
            if (others.Count == 0) return;
            _logger.LogWarning("Trong mạng còn {Count} máy GV khác cũng mở phòng {Room}: {List}. Máy HS cài chỉ với tên phòng sẽ không " +
                               "tự ghép được: đặt tên phòng khác (vd. PHONG-TIN-1, PHONG-TIN-2).",
                others.Count, room, string.Join(", ", others.Select(a => $"{a.Name} ({a.Address})")));
        }
        catch (Exception ex) when (ex is SocketException or IOException) { }
    }

    // ───────────── Cập nhật lưới ─────────────

    private StudentRow GetOrAddRow(string machine)
    {
        if (!_rowsByMachine.TryGetValue(machine, out var row))
        {
            row = new StudentRow(machine);
            _rowsByMachine[machine] = row;
            Annotate(row);
            // giữ thứ tự theo tên máy
            int index = 0;
            while (index < _rows.Count && string.Compare(_rows[index].MachineName, machine, StringComparison.OrdinalIgnoreCase) < 0) index++;
            _rows.Insert(index, row);
        }
        return row;
    }

    private void Upsert(StudentInfo info)
    {
        var row = GetOrAddRow(info.MachineName);
        bool handWasRaised = row.HandRaised, wasOnline = row.Online;
        string? oldSession = row.SessionId;
        row.Update(info);
        // Phiên mới (kể cả khi chưa kịp thấy phiên cũ đứt) chưa có chính sách web và chưa nhận chiếu
        bool newSession = row.Online && (!wasOnline || oldSession != row.SessionId);
        if (newSession && _webPolicy is not null) PushWebPolicyAsync([row], quiet: false).Forget();
        if (_presentation is not null)
        {
            if (wasOnline && (newSession || !row.Online)) _presentation.RemoveViewer(row.MachineName);
            if (newSession) _presentation.AddViewersAsync([row.MachineName]).Forget();
        }
        if (!handWasRaised && row.HandRaised) System.Media.SystemSounds.Asterisk.Play();
        UpdateCommandButtons();
        RefreshFilter();
    }

    /// <summary>Giải mã JPEG trên luồng mạng (đóng băng để dùng chéo luồng), rồi gán vào ô trên luồng UI.</summary>
    private void OnThumbnail(string machine, ThumbnailMessage message)
    {
        BitmapImage? image = ImageDecode.TryJpeg(message.Jpeg);
        if (image is null && message.Jpeg is { Length: > 0 })
        {
            _logger.LogDebug("Ảnh từ {Machine} hỏng.", machine);
            return;
        }
        Dispatcher.BeginInvoke(() =>
        {
            if (_rowsByMachine.TryGetValue(machine, out var row)) row.SetThumbnail(image, message.Unavailable);
        });
    }

    // ───────────── Chọn máy ─────────────

    private IReadOnlyList<StudentRow> SelectedRows()
    {
        if (ViewMap.IsChecked == true) return RoomMap.SelectedRows;
        IList items = ViewTiles.IsChecked == true ? TileList.SelectedItems : StudentGrid.SelectedItems;
        return items.OfType<StudentRow>().ToList();
    }

    private void View_Checked(object sender, RoutedEventArgs e)
    {
        if (TileList is null || StudentGrid is null || RoomMap is null || ViewMap is null) return;
        bool tiles = ViewTiles.IsChecked == true, map = ViewMap.IsChecked == true;
        TileList.Visibility = tiles ? Visibility.Visible : Visibility.Collapsed;
        RoomMap.Visibility = map ? Visibility.Visible : Visibility.Collapsed;
        StudentGrid.Visibility = !tiles && !map ? Visibility.Visible : Visibility.Collapsed;
        // Cỡ ô chỉ dùng cho lưới màn hình (sơ đồ có thu phóng riêng)
        TileSize.Visibility = TileZoomOutIcon.Visibility = TileZoomInIcon.Visibility = map ? Visibility.Collapsed : Visibility.Visible;
        if (map) RoomMap.Focus();
        if (IsLoaded)
        {
            UpdateCommandButtons();
            string view = tiles ? "tiles" : map ? "map" : "list";
            if (_settings.RoomView != view)
            {
                _settings.RoomView = view; // nhớ cách xem cho lần mở sau
                try { _settings.Save(TeacherSettings.DefaultPath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _logger.LogWarning("Không lưu được cài đặt: {Error}", ex.Message); }
            }
        }
    }

    private void MainTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != MainTabs) return;
        SyncNav();
        if (IsLoaded) UpdateCommandButtons();
    }

    private void RoomNav_Click(object sender, RoutedEventArgs e) => MainTabs.SelectedItem = RoomTab;
    private void LogNav_Click(object sender, RoutedEventArgs e) => MainTabs.SelectedItem = LogTab;
    private void SettingsNav_Click(object sender, RoutedEventArgs e) => MainTabs.SelectedItem = SettingsTab;

    /// <summary>Trang trò chuyện với AI: mở một lần rồi giữ tới khi tắt Console (cuộc trò chuyện nằm trong trang).</summary>
    private void ChatNav_Click(object sender, RoutedEventArgs e)
    {
        if (SelectPage("chat")) return;
        OpenPage("chat", "Trò chuyện với AI", Wpf.Ui.Controls.SymbolRegular.Sparkle24, new QLPM.Console.Features.Ai.ChatPage(_ai, OpenAiSettings));
    }

    private void OpenAiSettings()
    {
        MainTabs.SelectedItem = SettingsTab;
        AiSettings.BringIntoView();
    }

    /// <summary>Tô sáng mục menu của trang đang hiển thị.</summary>
    private void SyncNav()
    {
        var current = MainTabs.SelectedItem;
        string key = current == RoomTab ? "room" : current == LogTab ? "log" : current == SettingsTab ? "settings"
            : _pages.FirstOrDefault(p => p.Value.Tab == current).Key ?? "";
        (string Key, Button Button)[] nav =
        [
            ("room", RoomNav), ("give", GiveButton), ("quiz", QuizButton),
            ("lesson", LessonButton), ("chat", ChatNav), ("web", WebButton), ("log", LogNav), ("settings", SettingsNav),
            ("classes", ClassesNav), ("exams", ExamLibraryNav), ("devices", DevicesNav), ("repairs", RepairsNav), ("report", ReportNav),
        ];
        foreach (var (k, button) in nav) button.Tag = k == key ? "active" : null;
        if (key == "log")
        {
            _unseenWarnings = 0;
            UpdateLogBadge();
            ApplyLogFilter(); // "15 phút gần đây"… tính lại theo giờ hiện tại
            if (_logView.Cast<object>().LastOrDefault() is { } last) LogGrid.ScrollIntoView(last);
        }
        if (key == "settings") // ước tính băng thông theo số máy đang trực tuyến lúc này
            PresentQualityHint.Text = QualityChoices.PresentEstimate(PresentPreset, _rows.Count(r => r.Online), Bandwidth.DetectLinkSpeedBps());
    }

    // ───────────── Lọc máy, chọn nhanh, duyệt máy ─────────────

    private System.ComponentModel.ICollectionView? _view;
    private bool _autoApprove;
    private string _filter = "all";

    private bool MatchesFilter(StudentRow row) => _filter switch
    {
        "online" => row.Online,
        "pending" => row.Pending,
        "hand" => row.HandRaised,
        _ => true,
    };

    private void Filter_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string filter } || _view is null) return;
        _filter = filter;
        _view.Refresh();
        RoomMap.ApplyFilter(_filter == "all" ? null : MatchesFilter);
        UpdateCommandButtons();
    }

    private void RefreshFilter()
    {
        if (_filter == "all") return;
        _view?.Refresh();
        RoomMap.ApplyFilter(MatchesFilter);
    }

    private void UpdateFilterCounts()
    {
        int pending = _rows.Count(r => r.Pending);
        FilterAllText.Text = $"Tất cả ({_rows.Count})";
        FilterOnlineText.Text = $"Đang kết nối ({_rows.Count(r => r.Online)})";
        FilterPendingText.Text = $"Chờ duyệt ({pending})";
        FilterHandText.Text = $"Đang giơ tay ({_rows.Count(r => r.HandRaised)})";
        ApproveAllButton.Visibility = pending > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        if (ViewMap.IsChecked == true) RoomMap.SelectAll();
        else if (ViewTiles.IsChecked == true) TileList.SelectAll(); else StudentGrid.SelectAll();
    }

    // Thanh cuộn ngang của WPF-UI nằm đè lên nội dung: khi thanh công cụ dài hơn cửa sổ thì chừa chỗ bên dưới cho thanh cuộn.
    private void ToolBarScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentWidthChange == 0 && e.ViewportWidthChange == 0) return;
        double bottom = ToolBarScroll.ExtentWidth > ToolBarScroll.ViewportWidth + 0.5 ? 14 : 0;
        if (ToolBarPanel.Margin.Bottom != bottom) ToolBarPanel.Margin = new Thickness(0, 0, 0, bottom);
    }

    private void ClearSelection()
    {
        if (ViewMap.IsChecked == true) RoomMap.ClearSelection();
        else if (ViewTiles.IsChecked == true) TileList.UnselectAll(); else StudentGrid.UnselectAll();
    }

    /// <summary>Máy (ô lưới hoặc dòng danh sách) dưới phần tử được bấm; null = bấm vào chỗ trống.</summary>
    private static StudentRow? MachineAt(object source)
    {
        for (var node = source as DependencyObject; node is not null;
             node = node is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                 ? System.Windows.Media.VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
        {
            if (node is ListBoxItem { DataContext: StudentRow tile }) return tile;
            if (node is DataGridRow { DataContext: StudentRow row }) return row;
            if (node is FrameworkElement { DataContext: MapNode { Row: { } seat } }) return seat;
            if (node is ListBox or DataGrid or RoomMapView) return null;
        }
        return null;
    }

    private static bool IsUnder<T>(object source) where T : DependencyObject
    {
        for (var node = source as DependencyObject; node is not null;
             node = node is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                 ? System.Windows.Media.VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if (node is T) return true;
        return false;
    }

    // Bấm chuột trái vào chỗ trống trong lưới/danh sách (không trúng máy nào, không phải thanh cuộn hay tiêu đề cột) thì bỏ chọn.
    private void Machines_PreviewMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (MachineAt(e.OriginalSource) is not null) return;
        if (IsUnder<ScrollBar>(e.OriginalSource) || IsUnder<System.Windows.Controls.Primitives.DataGridColumnHeader>(e.OriginalSource)) return;
        ClearSelection();
    }

    private void Machines_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape) { ClearSelection(); e.Handled = true; }
    }

    private void Approve_Click(object sender, RoutedEventArgs e)
    {
        var pending = SelectedRows().Where(r => r.Pending).ToList();
        ApproveRows(pending.Count > 0 ? pending : _rows.Where(r => r.Pending).ToList());
    }

    private void ApproveAll_Click(object sender, RoutedEventArgs e) => ApproveRows(_rows.Where(r => r.Pending).ToList());

    /// <summary>Phiên chưa xác thực được khóa máy mà GV cho vào tạm (chỉ phiên kết nối hiện tại, không lưu).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _sessionApproved = new();

    /// <summary>Gọi cả từ luồng mạng (TeacherServer.Authorize): chỉ đọc roster (có khóa) và bộ duyệt tạm.</summary>
    private MachineTrust TrustOf(StudentInfo info)
    {
        var trust = _roster?.Evaluate(info, _settings.RequireMachineAuth) ?? MachineTrust.NewMachine;
        if (trust == MachineTrust.Unverified && _sessionApproved.ContainsKey(info.SessionId)) trust = MachineTrust.Trusted;
        return trust;
    }

    private void ApproveRows(IReadOnlyList<StudentRow> rows)
    {
        if (_roster is null || rows.Count == 0) return;
        var mismatch = rows.Where(r => r.KeyMismatch).ToList();
        var unverified = rows.Where(r => r.Trust == MachineTrust.Unverified || (r.Pending && r.SessionMachineKey is null && _settings.RequireMachineAuth)).ToList();
        string list = string.Join("\n", rows.Take(10).Select(r => $"• {r.MachineName} ({r.RemoteAddress}) — khóa máy: {r.MachineKeyText}")) + (rows.Count > 10 ? "\n…" : "");
        string warn = "";
        if (mismatch.Count > 0)
            warn += $"\n\n⚠ {mismatch.Count} máy có khóa máy KHÁC khóa đã duyệt trước đây ({string.Join(", ", mismatch.Select(r => r.MachineName))}). " +
                    "Chỉ duyệt nếu máy đó vừa cài lại Windows/QLPM. Nếu không, đây có thể là máy giả mạo tên.";
        if (unverified.Count > 0)
            warn += $"\n\n{unverified.Count} máy chưa xác thực được khóa máy (Helper không chạy hoặc Agent cũ): chỉ được duyệt TẠM cho lần kết nối này.";
        if (!FluentMessageBox.Confirm(this, "Duyệt máy",
                $"Duyệt {rows.Count} máy vào phòng {_settings.RoomId}?\n\n{list}{warn}\n\n" +
                "So vân tay khóa máy với cửa sổ QLPM trên máy HS (mục Thông tin máy). Chỉ duyệt máy đúng là của phòng này.",
                $"Duyệt {rows.Count} máy", image: mismatch.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Question, enterConfirms: false)) return;
        var approved = new List<StudentRow>();
        foreach (var row in rows)
        {
            bool temporary = row.SessionMachineKey is null && _settings.RequireMachineAuth;
            if (_roster.Approve(row.MachineName, row.SessionMachineKey) is not { } entry) continue;
            if (temporary && row.SessionId is { } sid) _sessionApproved[sid] = true;
            row.UpdateRoster(entry);
            if (_server?.Students.FirstOrDefault(s => s.MachineName == row.MachineName) is { } info) row.Trust = TrustOf(info);
            _audit.Append("machine.approve", new { machine = row.MachineName, address = row.RemoteAddress, machineKey = row.SessionMachineKey, temporary, replacedKey = row.KeyMismatch });
            _logger.LogInformation(temporary ? "Đã duyệt TẠM máy {Machine} (chưa xác thực khóa máy)." : "Đã duyệt máy {Machine} vào phòng.", row.MachineName);
            if (row.Online) approved.Add(row);
        }
        if (approved.Count > 0)
        {
            if (_webPolicy is not null) PushWebPolicyAsync(approved, quiet: false).Forget();
            _presentation?.AddViewersAsync(approved.Select(r => r.MachineName).ToList()).Forget();
            if (_server is not null && WatchCheck.IsChecked == true)
                _server.SendCommandToManyAsync(approved.Select(r => r.MachineName).ToList(), CommandTypes.ScreenThumbsStart, CommandArgs.ToElement(Thumbs)).Forget();
        }
        UpdateCommandButtons();
        RefreshFilter();
    }

    /// <summary>Quét phòng: hỏi lại mọi máy đang kết nối (Agent và Helper) và báo máy nào không trả lời.</summary>
    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (_server is null) return;
        var online = _rows.Where(r => r.Online).ToList();
        ScanButton.IsEnabled = false;
        try
        {
            var results = await Task.WhenAll(online.Select(async r =>
            {
                var res = await _server.SendCommandAsync(r.MachineName, CommandTypes.AgentPing, null);
                r.LastResult = res.Ok ? "Quét phòng: trả lời" : "Quét phòng: KHÔNG trả lời " + res.Error;
                return res.Ok;
            }));
            await RunOnRowsAsync(online, CommandTypes.HelperStatus, null);
            int pending = _rows.Count(r => r.Pending), off = _rows.Count(r => !r.Connected);
            _logger.LogInformation("Quét phòng: {Ok}/{Total} máy trả lời, {Pending} chờ duyệt, {Off} đang tắt.",
                results.Count(x => x), online.Count, pending, off);
        }
        finally { UpdateCommandButtons(); }
    }

    // ───────────── Phòng, lớp, mã bài, chất lượng ảnh ─────────────

    private void ClassInfo_LostFocus(object sender, RoutedEventArgs e)
    {
        string cls = ClassBox.Text.Trim(), code = CodeBox.Text.Trim();
        if (cls == _settings.ClassName && code == _settings.AssignmentCode) return;
        (_settings.ClassName, _settings.AssignmentCode) = (cls, code);
        _settings.Save(TeacherSettings.DefaultPath);
        AnnotateAll(); // tên HS trên ô máy theo lớp đang dạy
    }

    private void Quality_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (QualityBox.SelectedItem is not ComboBoxItem { Tag: string q } || _settings is null) return;
        if (q != _settings.ThumbQuality)
        {
            _settings.ThumbQuality = q;
            _settings.Save(TeacherSettings.DefaultPath);
        }
        ApplyThumbQualityAsync(quiet: false).Forget();
    }

    /// <summary>Đổi cỡ ảnh khi GV chọn chất lượng khác, hoặc (Tự động) khi số máy trực tuyến sang nấc khác.</summary>
    private async Task ApplyThumbQualityAsync(bool quiet)
    {
        var wanted = ThumbsFor(_settings.ThumbQuality, _rows.Count(r => r.Online));
        if (wanted == Thumbs) return;
        Thumbs = wanted;
        if (_server is null || WatchCheck.IsChecked != true) return;
        _server.AutoThumbnails = Thumbs;
        if (!quiet) _logger.LogInformation("Ảnh màn hình: rộng {Width}px, {Interval} giây/ảnh.", Thumbs.MaxWidth, Thumbs.IntervalMs / 1000.0);
        await _server.SendCommandToManyAsync(_rows.Where(r => r.Online).Select(r => r.MachineName).ToList(),
            CommandTypes.ScreenThumbsStart, CommandArgs.ToElement(Thumbs));
    }

    // ───────────── Chức năng dạng tab ─────────────

    private readonly Dictionary<string, (TabItem Tab, HostedPage Page)> _pages = new();

    /// <summary>Tab của chức năng đã mở thì chuyển sang nó.</summary>
    private bool SelectPage(string key)
    {
        if (!_pages.TryGetValue(key, out var open)) return false;
        MainTabs.SelectedItem = open.Tab;
        return true;
    }

    private void OpenPage(string key, string title, Wpf.Ui.Controls.SymbolRegular icon, HostedPage page)
    {
        // Tiêu đề và nội dung cùng lề trái (0) như các trang Phòng máy, Nhật ký, Cài đặt
        var heading = new TextBlock { Text = title, Style = (Style)FindResource("PageTitle") };
        var body = new DockPanel();
        DockPanel.SetDock(heading, Dock.Top);
        body.Children.Add(heading);
        body.Children.Add(page);
        var tab = new TabItem { Content = body };
        _pages[key] = (tab, page);
        MainTabs.Items.Add(tab);
        MainTabs.SelectedItem = tab;
    }

    private void ClosePage(string key)
    {
        if (!_pages.Remove(key, out var open)) return;
        if (MainTabs.SelectedItem == open.Tab) MainTabs.SelectedItem = RoomTab;
        MainTabs.Items.Remove(open.Tab);
        open.Page.RaiseClosed();
    }

    /// <summary>Mở trang kiểu hộp thoại trong vùng nội dung; true khi người dùng bấm nút chính. Xong thì quay về Phòng máy.</summary>
    private Task<bool> ShowPageAsync(string key, string title, Wpf.Ui.Controls.SymbolRegular icon, HostedPage page)
    {
        var done = new TaskCompletionSource<bool>();
        page.Finished += ok => { done.TrySetResult(ok); ClosePage(key); };
        page.Closed += (_, _) => done.TrySetResult(false);
        OpenPage(key, title, icon, page);
        return done.Task;
    }

    private void Selection_Changed(object sender, SelectionChangedEventArgs e)
    {
        e.Handled = true; // không để sự kiện nổi lên TabControl
        UpdateCommandButtons();
    }

    /// <summary>Máy vào, ra, đổi máy đang chọn, mở hoặc dừng phòng.</summary>
    public event Action? MachinesChanged;

    private void UpdateCommandButtons()
    {
        MachinesChanged?.Invoke();
        var selected = SelectedRows();
        bool running = _server is not null;
        bool room = MainTabs.SelectedItem == RoomTab; // thanh công cụ chỉ thao tác được khi đang xem phòng máy
        int online = selected.Count(r => r.Online);
        bool anyOnline = _rows.Any(r => r.Online);
        string? blocked = !running ? "Chưa mở phòng." : !room ? "Mở trang Phòng máy để dùng." : null;
        // nút trên thanh công cụ: khóa thì nói vì sao
        void Gate(ButtonBase button, bool ok, string reason) => button.Allow(blocked is null && ok, blocked ?? reason);
        const string NoneOnline = "Không có máy trực tuyến.", PickOnline = "Chọn ít nhất một máy đang trực tuyến.";
        Gate(PingButton, online > 0, PickOnline);
        Gate(HelperButton, online > 0, PickOnline);
        Gate(LowerHandButton, selected.Any(r => r.HandRaised), "Chọn máy đang giơ tay.");
        Gate(MessageButton, anyOnline, NoneOnline);
        Gate(BlankButton, anyOnline, NoneOnline);
        WebButton.Allow(running, "Chưa mở phòng.");
        Gate(PowerButton, anyOnline, NoneOnline);
        Gate(NetButton, online > 0, PickOnline);
        Gate(DeployButton, online > 0 && !_deploying, _deploying ? "Đang cài một gói khác. Chờ xong hoặc bấm Dừng." : PickOnline);
        Gate(ApproveButton, _rows.Any(r => r.Pending), "Không có máy nào chờ duyệt.");
        Gate(ScanButton, anyOnline, NoneOnline);
        UpdateFilterCounts();
        Gate(ControlButton, selected.Count == 1 && selected[0].Online, "Chọn đúng một máy đang trực tuyến.");
        Gate(PresentToggle, _presentation is not null || anyOnline, NoneOnline);
        Gate(ProjectStudentToggle, _presentation is { RelaySource: not null } || ProjectionSource() is not null, "Chọn đúng một máy đang trực tuyến.");
        PresentLockCheck.Allow(_presentation is null, "Đang chiếu màn hình. Dừng chiếu rồi mới đổi được.");
        UpdatePresentLabel();
        Gate(UnblankButton, _rows.Any(r => r.Blanked), "Không có máy nào đang khóa màn hình.");
        Gate(WakeButton, selected.Any(r => r.CanWake), "Chọn máy đang tắt và đã từng kết nối.");
        Gate(ForgetButton, selected.Count > 0 && selected.All(r => !r.Online), "Chỉ xóa được máy đang tắt. Chọn máy đang tắt trước.");
        Gate(PushFilesButton, anyOnline && !_pushing, _pushing ? "Đang gửi file. Chờ xong rồi gửi tiếp." : NoneOnline);
        Gate(CloseBrowserButton, anyOnline, NoneOnline);
        Gate(SpotlightButton, anyOnline, NoneOnline);
        Gate(MoveRoomButton, online > 0, PickOnline);
        int hands = _rows.Count(r => r.HandRaised);
        SelectionText.Text = $"{_rows.Count(r => r.Online)}/{_rows.Count} máy trực tuyến" +
                             (_webPolicy is null ? "" : " · " + WebPolicyLabel(_webPolicy)) +
                             (hands > 0 ? $" · {hands} máy giơ tay" : "") +
                             (selected.Count > 0 ? $" · đang chọn {selected.Count}" : "");
    }

    // ───────────── Lệnh ─────────────

    private async void PingAgent_Click(object sender, RoutedEventArgs e) => await RunOnSelectedAsync(CommandTypes.AgentPing, null);
    private async void HelperStatus_Click(object sender, RoutedEventArgs e) => await RunOnSelectedAsync(CommandTypes.HelperStatus, null);
    private async void LowerHand_Click(object sender, RoutedEventArgs e) =>
        await RunOnRowsAsync(SelectedRows().Where(r => r.HandRaised).ToList(), CommandTypes.HandLower, null);

    // Gắn vào Checked/Unchecked (không phải Click) để bật/tắt qua bàn phím hay UI Automation cũng chạy.
    private bool _syncingPresent;

    // Chiếu màn hình GV: đang chiếu GV thì dừng; đang chiếu một máy HS thì dừng buổi đó rồi chiếu GV.
    private async void Present_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingPresent) return;
        if (_server is null) { SetPresentToggle(); return; }
        PresentToggle.IsEnabled = false;
        try
        {
            bool wasTeacher = _presentation is { RelaySource: null };
            if (wasTeacher) { await StopPresentationAsync(); return; }
            // Chọn màn hình/chất lượng trước khi dừng buổi chiếu đang có: GV bấm Hủy thì không mất gì.
            var options = PickPresentOptions();
            if (options is null) return;
            await StopPresentationAsync();
            var presentation = new PresentationController(_server, _logger, PresentLockCheck.IsChecked == true, options);
            _presentation = presentation;
            await presentation.StartAsync(_rows.Where(r => r.Online).Select(r => r.MachineName));
            _audit.Append("present.start", new { source = "teacher", viewers = presentation.ViewerCount, lockInput = PresentLockCheck.IsChecked == true,
                quality = options.Preset.Key, display = options.Display });
        }
        finally
        {
            SetPresentToggle();
        }
    }

    // Chiếu máy HS đang chọn (đúng một máy): đang chiếu máy HS thì dừng; đang chiếu GV thì buổi chiếu GV được thay.
    private async void ProjectStudent_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingPresent) return;
        if (_server is null) { SetPresentToggle(); return; }
        ProjectStudentToggle.IsEnabled = false;
        try
        {
            if (_presentation is { RelaySource: not null }) await StopPresentationAsync();
            else if (ProjectionSource() is { } source) await ProjectStudentAsync(source); // khung hình lấy qua cửa sổ điều khiển máy đó
        }
        finally
        {
            SetPresentToggle();
        }
    }

    // ───────────── Internet ─────────────

    private static string WebPolicyLabel(WebPolicyArgs p) => p.Mode switch
    {
        WebModes.BlockAll => "đang chặn Internet",
        WebModes.Blocklist => $"chặn {p.Domains?.Count ?? 0} trang",
        WebModes.Allowlist => $"chỉ cho {p.Domains?.Count ?? 0} trang",
        _ => "",
    };

    private async void Web_Click(object sender, RoutedEventArgs e)
    {
        if (SelectPage("web")) return;
        var dialog = new WebPolicyPage(_webPolicy);
        if (!await ShowPageAsync("web", "Kiểm soát Internet", Wpf.Ui.Controls.SymbolRegular.Globe24, dialog) || dialog.Result is null) return;
        var policy = dialog.Result;
        _webPolicy = policy.Mode == WebModes.Off ? null : policy;
        if (_webPolicy is null) _webRenew.Stop(); else _webRenew.Start();
        _audit.Append("web.policy", new { mode = policy.Mode, domains = policy.Domains });
        _logger.LogInformation("Internet cả phòng: {Mode}.", policy.Mode == WebModes.Off ? "cho phép" : WebPolicyLabel(policy));
        await PushWebPolicyAsync(_rows.Where(r => r.Online).ToList(), quiet: false, policy);
        UpdateCommandButtons();
    }

    private async Task PushWebPolicyAsync(IReadOnlyList<StudentRow> rows, bool quiet, WebPolicyArgs? policy = null)
    {
        policy ??= _webPolicy;
        if (_server is null || policy is null || rows.Count == 0) return;
        if (quiet)
        {
            var results = await _server.SendCommandToManyAsync(rows.Select(r => r.MachineName), CommandTypes.HelperWebPolicy, CommandArgs.ToElement(policy));
            foreach (var (machine, r) in results.Where(r => !r.Value.Ok))
                _logger.LogWarning("{Machine}: gia hạn chính sách Internet lỗi: {Error}", machine, r.Error);
        }
        else
        {
            await RunOnRowsAsync(rows, CommandTypes.HelperWebPolicy, CommandArgs.ToElement(policy));
        }
    }

    // ───────────── Thi trắc nghiệm / bình chọn ─────────────

    private void Quiz_Click(object sender, RoutedEventArgs e)
    {
        if (SelectPage("quiz")) return;
        OpenPage("quiz", "Thi trắc nghiệm", Wpf.Ui.Controls.SymbolRegular.ClipboardTask24, new QuizPage(_quizzes, this));
    }

    public IReadOnlyList<string> QuizTargets()
    {
        var selected = SelectedRows().Where(r => r.Online).ToList();
        return (selected.Count > 0 ? selected : _rows.Where(r => r.Online)).Select(r => r.MachineName).ToList();
    }

    public async Task<int> StartQuizAsync(QLPM.Core.Classroom.QuizStartArgs args, List<QLPM.Core.Classroom.QuizKeyQuestion> key, IReadOnlyList<string> machines)
    {
        if (_server is null) return 0;
        var record = _quizzes.Start(args, key, machines);
        _audit.Append("quiz.start", new { id = args.Id, title = args.Title, mode = args.Mode, questions = args.Questions.Count, args.DurationMinutes, machines });
        var results = await _server.SendCommandToManyAsync(machines, CommandTypes.QuizStart, CommandArgs.ToElement(args), QuizResync.StartTimeout);
        foreach (var (machine, result) in results)
        {
            if (_rowsByMachine.TryGetValue(machine, out var row))
                row.LastResult = result.Ok ? $"Đang làm \"{args.Title}\"" : $"Mở \"{args.Title}\": LỖI {result.Error}";
            if (!result.Ok) _logger.LogWarning("{Machine}: mở bài thi lỗi: {Error}", machine, result.Error);
        }
        int ok = results.Count(r => r.Value.Ok);
        _logger.LogInformation("Mở {Mode} \"{Title}\" trên {Ok}/{Total} máy.", args.Mode == "poll" ? "bình chọn" : "bài thi", args.Title, ok, machines.Count);
        if (args.Mode == QLPM.Core.Classroom.QuizModes.Exam)
            ArmAutoStop(record); // hết giờ (+30s cho máy chậm) thì tự thu
        if (args.Lockdown is { BlockWeb: true } && ok > 0) await BlockWebForExamAsync();
        return ok;
    }

    private readonly HashSet<string> _autoStop = new(StringComparer.Ordinal);

    private void ArmAutoStop(QLPM.Core.Classroom.QuizRecord record)
    {
        if (_autoStop.Add(record.Args.Id)) AutoStopAsync(record).Forget();
    }

    /// <summary>
    /// Mở phòng khi còn bài thi chưa thu (Console bị tắt hoặc đổi phòng giữa giờ): đặt lại giờ tự thu bài và chặn Internet. Bài đã quá giờ
    /// thì đóng ngay, nếu không nó giữ Internet bị chặn và máy vẫn bị coi là đang thi.
    /// </summary>
    private async Task ResumeExamsAsync()
    {
        var open = _quizzes.All.Where(q => q.StoppedAt is null && !q.InLobby).ToList();
        foreach (var q in open.Where(q => q.IsAbandoned(DateTimeOffset.UtcNow))) _quizzes.Stop(q.Args.Id);
        var running = open.Where(q => q.StoppedAt is null && q.Args.Mode == QLPM.Core.Classroom.QuizModes.Exam).ToList();
        foreach (var q in running) ArmAutoStop(q);
        if (running.Any(q => q.Args.Lockdown is { BlockWeb: true } && (q.IsPaused || q.DeadlineAt(DateTimeOffset.UtcNow) > DateTimeOffset.UtcNow))) await BlockWebForExamAsync();
    }

    private async Task AutoStopAsync(QLPM.Core.Classroom.QuizRecord record)
    {
        // GV cộng giờ / tạm dừng thì hạn nộp lùi lại: chờ tiếp
        while (record.StoppedAt is null && (record.IsPaused || record.DeadlineAt(DateTimeOffset.UtcNow).AddSeconds(30) > DateTimeOffset.UtcNow))
            await Task.Delay(TimeSpan.FromSeconds(1));
        _autoStop.Remove(record.Args.Id);
        if (record.StoppedAt is null) await StopQuizAsync(record);
    }

    // ───────────── Ca thi: phòng chờ, bắt đầu, cộng giờ ─────────────

    public IReadOnlyList<QLPM.Core.Classroom.SchoolClass> Classes() => _classBook.Classes;

    public IReadOnlyList<QLPM.Core.Classroom.ExamPaper> Papers() => _examLibrary.LoadAll();

    public IReadOnlyList<string> OnlineMachines() => _rows.Where(r => r.Online).Select(r => r.MachineName).ToList();

    public IReadOnlyList<string> SelectedMachines() => SelectedRows().Where(r => r.Online).Select(r => r.MachineName).ToList();

    public void OpenExamLibrary() => ExamLibraryNav_Click(this, new RoutedEventArgs());

    public void OpenClasses() => ClassesNav_Click(this, new RoutedEventArgs());

    public async Task<int> OpenLobbyAsync(QLPM.Core.Classroom.QuizRecord record, QLPM.Core.Classroom.QuizLobbyArgs args)
    {
        if (_server is null) return 0;
        _audit.Append("quiz.lobby", new { id = args.Id, run = record.RunId, session = record.Session, title = args.Title, cls = args.ClassName,
            roster = args.Roster.Count, machines = record.LobbyMachines });
        var results = await _server.SendCommandToManyAsync(record.LobbyMachines, CommandTypes.QuizLobby, CommandArgs.ToElement(args));
        foreach (var (machine, result) in results)
        {
            if (_rowsByMachine.TryGetValue(machine, out var row))
                row.LastResult = result.Ok ? $"Phòng chờ \"{args.Title}\" ca {args.Session}" : $"Mở phòng chờ: LỖI {result.Error}";
            if (!result.Ok) _logger.LogWarning("{Machine}: mở phòng chờ thi lỗi: {Error}", machine, result.Error);
        }
        int ok = results.Count(r => r.Value.Ok);
        _logger.LogInformation("Mở ca {Session} \"{Title}\" (lớp {Class}): phòng chờ trên {Ok}/{Total} máy.", args.Session, args.Title,
            args.ClassName ?? "—", ok, record.LobbyMachines.Count);
        return ok;
    }

    /// <summary>Gửi trạng thái phòng chờ (tên đã chọn) cho các máy còn ở phòng chờ của ca.</summary>
    private async Task BroadcastLobbyAsync(QLPM.Core.Classroom.QuizRecord record)
    {
        if (_server is not { } server || record.StoppedAt is not null) return;
        var taken = _quizzes.TakenNames(record);
        var waiting = record.LobbyMachines.Where(m => !record.Machines.Contains(m, StringComparer.OrdinalIgnoreCase)).ToList();
        await Task.WhenAll(waiting.Select(m => server.SendToManyAsync([m],
            new QLPM.Core.Classroom.QuizLobbyMessage(record.Args.Id, record.Joined.GetValueOrDefault(m), taken))));
    }

    /// <summary>Bắt đầu (lần đầu: bắt đầu tính giờ) hoặc đưa thêm HS vừa chọn tên vào làm bài. Trả số máy nhận đề.</summary>
    public async Task<int> BeginQuizAsync(QLPM.Core.Classroom.QuizRecord record)
    {
        if (_server is null || record.StoppedAt is not null) return 0;
        bool first = record.InLobby;
        var machines = _quizzes.Begin(record.Args.Id);
        if (first)
        {
            // đã tính giờ thì phải tự thu và chặn Internet, kể cả khi chưa máy nào nhận được đề (máy nối lại sẽ được gửi lại)
            ArmAutoStop(record);
            if (record.Args.Lockdown is { BlockWeb: true }) await BlockWebForExamAsync();
        }
        if (machines.Count == 0) return 0;
        return await SendQuizStartAsync(record, machines, late: !first);
    }

    /// <summary>
    /// Gửi đề tới từng máy (mỗi máy có thể khác mã đề). Vào trễ / vào lại: máy HS tính giờ từ lúc ca bắt đầu, nhận luôn phút cộng thêm
    /// và trạng thái tạm dừng như các máy khác.
    /// </summary>
    private async Task<int> SendQuizStartAsync(QLPM.Core.Classroom.QuizRecord record, IReadOnlyList<string> machines, bool late)
    {
        if (_server is not { } server) return 0;
        var title = record.Args.Title;
        _audit.Append("quiz.start", new { id = record.Args.Id, title, mode = record.Args.Mode, questions = record.Args.Questions.Count,
            record.Args.DurationMinutes, machines, session = record.Session, late, variant = record.VariantMode });
        var results = await Task.WhenAll(machines.Select(async m =>
            (Machine: m, Result: late ? await QuizResync.StartLateAsync(server, _quizzes, record, m)
                : await server.SendCommandAsync(m, CommandTypes.QuizStart, CommandArgs.ToElement(_quizzes.ArgsFor(record, m, late: false)), QuizResync.StartTimeout))));
        foreach (var (machine, result) in results)
        {
            if (_rowsByMachine.TryGetValue(machine, out var row))
                row.LastResult = result.Ok ? $"Đang làm \"{title}\"" : $"Mở \"{title}\": LỖI {result.Error}";
            if (!result.Ok) _logger.LogWarning("{Machine}: mở bài thi lỗi: {Error}", machine, result.Error);
        }
        var ok = results.Where(r => r.Result.Ok).Select(r => r.Machine).ToList();
        _logger.LogInformation("{What} ca {Session} \"{Title}\": {Ok}/{Total} máy nhận đề.", late ? "Đưa thêm HS vào" : "Bắt đầu", record.Session,
            title, ok.Count, machines.Count);
        return ok.Count;
    }

    /// <summary>Hộp thoại Đưa HS vào thi: gán tên (có thể chuyển HS từ máy khác), rồi đưa vào ngay, bỏ qua giới hạn vào trễ.</summary>
    public async Task<string?> AssignAndStartAsync(QLPM.Core.Classroom.QuizRecord record, string machine, string? name)
    {
        if (_server is not { } server || record.StoppedAt is not null) return "Ca thi đã kết thúc.";
        string? movedFrom = null;
        if (name is { Length: > 0 })
        {
            if (_quizzes.Assign(record.Args.Id, machine, name, out movedFrom) is { } error) return QLPM.Core.Classroom.QuizJoinErrors.Text(error);
            if (movedFrom is not null)
            {
                _audit.Append("quiz.move", new { id = record.Args.Id, from = movedFrom, to = machine, student = name });
                // máy cũ (nếu còn chạy) đóng bài; bài từ máy cũ không được nhận nữa
                _ = server.SendCommandAsync(movedFrom, CommandTypes.QuizStop, CommandArgs.ToElement(new QLPM.Core.Classroom.QuizStopArgs(record.Args.Id)));
            }
        }
        else if (!record.Joined.ContainsKey(machine))
        {
            // không gán tên: máy hiện danh sách tên để HS tự chọn
            _quizzes.AddLobbyMachine(record.Args.Id, machine);
            var r = await server.SendCommandAsync(machine, CommandTypes.QuizLobby, CommandArgs.ToElement(_quizzes.LobbyArgs(record)));
            return r.Ok ? null : "Không mở được danh sách tên: " + r.Error;
        }
        if (record.InLobby) return null; // chưa bắt đầu: máy đã sẵn sàng, vào thi khi GV bấm Bắt đầu
        if (record.Machines.Contains(machine, StringComparer.OrdinalIgnoreCase))
        {
            // vào lại cùng máy (Agent khởi động lại, mất bài): gửi lại đề
            _quizzes.MarkRejoin(record.Args.Id, machine);
            return await SendQuizStartAsync(record, [machine], late: true) > 0 ? null : "Máy không nhận được đề.";
        }
        var added = _quizzes.Begin(record.Args.Id);
        if (movedFrom is null) _quizzes.SetNote(record.Args.Id, machine, "GV đưa vào");
        return added.Count == 0 || await SendQuizStartAsync(record, added, late: true) > 0 ? null : "Máy không nhận được đề.";
    }

    public async Task<bool> PauseQuizAsync(QLPM.Core.Classroom.QuizRecord record, bool paused)
    {
        if (_server is null || !_quizzes.SetPaused(record.Args.Id, paused)) return false;
        _audit.Append("quiz.pause", new { id = record.Args.Id, paused, record.PausedSeconds });
        var pending = record.Machines.Where(record.IsWorking).ToList();
        await _server.SendCommandToManyAsync(pending, CommandTypes.QuizPause,
            CommandArgs.ToElement(new QLPM.Core.Classroom.QuizPauseArgs(record.Args.Id, paused, record.PausedSeconds)));
        _logger.LogInformation("Ca {Session} \"{Title}\": {State}.", record.Session, record.Args.Title, paused ? "tạm dừng" : "làm tiếp");
        return true;
    }

    /// <summary>Gửi điểm (mode score) hoặc bài chữa tới các máy đã nộp của ca. Trả số máy nhận.</summary>
    public async Task<int> PublishQuizAsync(QLPM.Core.Classroom.QuizRecord record, string mode)
    {
        if (_server is not { } server) return 0;
        var sends = record.Results.Where(kv => kv.Value.Final && !record.Transferred.ContainsKey(kv.Key))
            .Select(kv => (Machine: kv.Key, Message: QLPM.Core.Classroom.QuizBook.BuildReview(record, kv.Key, mode)))
            .Where(x => x.Message is not null).ToList();
        int ok = (await Task.WhenAll(sends.Select(x => server.SendToManyAsync([x.Machine], x.Message!)))).Sum();
        _quizzes.MarkPublished(record.Args.Id, mode != QLPM.Core.Classroom.ReviewModes.Score);
        _audit.Append("quiz.publish", new { id = record.Args.Id, mode, machines = ok });
        _logger.LogInformation("Ca {Session} \"{Title}\": gửi {What} tới {Ok}/{Total} máy.", record.Session, record.Args.Title,
            mode == QLPM.Core.Classroom.ReviewModes.Score ? "điểm" : "bài chữa", ok, sends.Count);
        return ok;
    }

    public async Task<bool> ExtendQuizAsync(QLPM.Core.Classroom.QuizRecord record, int minutes)
    {
        if (_server is null || _quizzes.Extend(record.Args.Id, minutes) is not { } total) return false;
        _audit.Append("quiz.extend", new { id = record.Args.Id, extra = total });
        var pending = record.Machines.Where(record.IsWorking).ToList();
        await _server.SendCommandToManyAsync(pending, CommandTypes.QuizExtend, CommandArgs.ToElement(new QLPM.Core.Classroom.QuizExtendArgs(record.Args.Id, total)));
        _logger.LogInformation("Cộng giờ \"{Title}\" ca {Session}: thêm {Total} phút, hết giờ lúc {End:HH:mm}.", record.Args.Title, record.Session, total,
            record.Deadline.ToLocalTime());
        return true;
    }

    /// <summary>Hủy ca còn ở phòng chờ: đóng phòng chờ trên các máy, xóa ca.</summary>
    public async Task CancelSessionAsync(QLPM.Core.Classroom.QuizRecord record)
    {
        if (_server is null || !record.InLobby) return;
        _audit.Append("quiz.cancel", new { id = record.Args.Id, session = record.Session });
        await _server.SendCommandToManyAsync(record.LobbyMachines, CommandTypes.QuizStop, CommandArgs.ToElement(new QLPM.Core.Classroom.QuizStopArgs(record.Args.Id)));
        _quizzes.Cancel(record.Args.Id);
        _logger.LogInformation("Hủy ca {Session} \"{Title}\" (chưa bắt đầu).", record.Session, record.Args.Title);
    }

    public StudentRow? RowFor(string machine) => _rowsByMachine.GetValueOrDefault(machine);

    public IReadOnlyList<(string ClassName, IReadOnlyList<string> Machines)> ClassTargets()
    {
        if (_studentList is null) return [];
        var online = _rows.Where(r => r.Online).Select(r => r.MachineName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return _studentList.All.Where(s => s is { ClassName.Length: > 0, Machine.Length: > 0 })
            .GroupBy(s => s.ClassName!, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, Comparer<string>.Create(QLPM.Core.Classroom.ClassBook.NaturalCompare))
            .Select(g => (g.Key, (IReadOnlyList<string>)g.Select(s => s.Machine!).Where(online.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToList()))
            .ToList();
    }

    public IReadOnlyList<string> MachinesWithout(IEnumerable<string> machines, string cap)
    {
        var students = _server?.Students ?? [];
        return machines.Where(m => students.FirstOrDefault(s => string.Equals(s.MachineName, m, StringComparison.OrdinalIgnoreCase)) is not { } s || !s.Supports(cap)).ToList();
    }

    public void NoteMachine(string machine, string text)
    {
        if (_rowsByMachine.TryGetValue(machine, out var row)) row.LastResult = text;
    }

    public void ControlMachine(string machine)
    {
        if (!_rowsByMachine.TryGetValue(machine, out var row)) return;
        if (!row.Online) { _logger.LogWarning("{Machine} đang mất kết nối, chưa điều khiển được.", machine); return; }
        OpenControl(row);
    }

    public async Task StopQuizAsync(QLPM.Core.Classroom.QuizRecord record)
    {
        // phòng đang đóng vẫn phải đóng bài: không thì bài mở mãi (máy HS tự nộp khi hết giờ, nối lại thì gửi)
        if (record.StoppedAt is not null) return;
        if (record.IsPaused) _quizzes.SetPaused(record.Args.Id, false); // thời gian làm bài tính đến lúc dừng
        _quizzes.Stop(record.Args.Id);
        _audit.Append("quiz.stop", new { id = record.Args.Id });
        int submitted = record.Machines.Count(record.Submitted);
        var pending = record.Machines.Where(record.IsWorking)
            .Concat(record.LobbyMachines.Except(record.Machines, StringComparer.OrdinalIgnoreCase)) // máy còn ở phòng chờ: đóng phòng chờ
            .ToList();
        if (pending.Count > 0 && _server is { } server)
            await server.SendCommandToManyAsync(pending, CommandTypes.QuizStop, CommandArgs.ToElement(new QLPM.Core.Classroom.QuizStopArgs(record.Args.Id)));
        _logger.LogInformation("Kết thúc \"{Title}\": {Submitted}/{Total} máy đã nộp trước khi thu.", record.Args.Title,
            submitted, record.Machines.Count);
        if (record.Args.Lockdown is { BlockWeb: true }) await RestoreWebAfterExamAsync();
    }

    // Chặn Internet trong giờ thi nghiêm ngặt: nhớ chính sách GV đang đặt, thu bài xong thì trả lại.
    private bool _examWebBlocked;
    private WebPolicyArgs? _webBeforeExam;

    private async Task BlockWebForExamAsync()
    {
        if (!_examWebBlocked)
        {
            _webBeforeExam = _webPolicy;
            _examWebBlocked = true;
        }
        _webPolicy = new WebPolicyArgs(WebModes.BlockAll);
        _webRenew.Start();
        _audit.Append("web.policy", new { mode = WebModes.BlockAll, reason = "exam" });
        _logger.LogInformation("Thi nghiêm ngặt: chặn Internet cả phòng đến khi thu bài.");
        await PushWebPolicyAsync(_rows.Where(r => r.Online).ToList(), quiet: false);
        UpdateCommandButtons();
    }

    private async Task RestoreWebAfterExamAsync()
    {
        if (!_examWebBlocked) return;
        if (_quizzes.All.Any(q => q.StoppedAt is null && !q.InLobby && q.Args.Lockdown is { BlockWeb: true })) return; // còn bài thi khác đang chặn
        _examWebBlocked = false;
        var restore = _webBeforeExam ?? new WebPolicyArgs(WebModes.Off);
        _webBeforeExam = null;
        _webPolicy = restore.Mode == WebModes.Off ? null : restore;
        if (_webPolicy is null) _webRenew.Stop();
        _audit.Append("web.policy", new { mode = restore.Mode, domains = restore.Domains, reason = "exam-end" });
        _logger.LogInformation("Thu bài xong: Internet trở lại {Mode}.", restore.Mode == WebModes.Off ? "bình thường" : WebPolicyLabel(restore));
        await PushWebPolicyAsync(_rows.Where(r => r.Online).ToList(), quiet: false, restore);
        UpdateCommandButtons();
    }

    // ───────────── Bài giảng / game HTML ─────────────

    private void Lesson_Click(object sender, RoutedEventArgs e)
    {
        if (SelectPage("lesson")) return;
        OpenPage("lesson", "Bài giảng / Game", Wpf.Ui.Controls.SymbolRegular.HatGraduation24, new LessonPage(_lessons, this, _ai));
    }

    public async Task<int> OpenLessonAsync(QLPM.Core.Classroom.LessonArgs args, string path, IReadOnlyList<string> machines)
    {
        if (_server is null) return 0;
        _lessons.Open(args, machines);
        _audit.Append("lesson.open", new { id = args.Id, title = args.Title, file = args.Package.Name, sha256 = args.Package.Sha256, machines });
        using var gate = new SemaphoreSlim(5);
        var results = await Task.WhenAll(machines.Select(async machine =>
        {
            await gate.WaitAsync();
            try
            {
                var server = _server;
                if (server is null) return false;
                var mine = args with { Package = args.Package with { TransferId = StreamIds.New() } };
                if (!await server.SendFileAsync(machine, mine.Package.TransferId, path)) return false;
                var r = await server.SendCommandAsync(machine, CommandTypes.LessonOpen, CommandArgs.ToElement(mine), TimeSpan.FromSeconds(60));
                if (!r.Ok) _logger.LogWarning("{Machine}: mở bài giảng lỗi: {Error}", machine, r.Error);
                if (_rowsByMachine.TryGetValue(machine, out var row)) row.LastResult = r.Ok ? $"Đang mở bài giảng \"{args.Title}\"" : "Bài giảng: LỖI " + r.Error;
                return r.Ok;
            }
            finally { gate.Release(); }
        }));
        int ok = results.Count(x => x);
        _logger.LogInformation("Mở bài giảng \"{Title}\" trên {Ok}/{Total} máy.", args.Title, ok, machines.Count);
        return ok;
    }

    public async Task CloseLessonAsync(QLPM.Core.Classroom.LessonArgs args)
    {
        if (_server is null) return;
        var online = _rows.Where(r => r.Online).Select(r => r.MachineName).ToList();
        await _server.SendCommandToManyAsync(online, CommandTypes.LessonClose, CommandArgs.ToElement(new QLPM.Core.Classroom.LessonCloseArgs(args.Id)));
        _audit.Append("lesson.close", new { id = args.Id });
        _logger.LogInformation("Đóng bài giảng \"{Title}\".", args.Title);
    }

    // ───────────── Giao bài ─────────────

    private void Give_Click(object sender, RoutedEventArgs e)
    {
        if (SelectPage("give")) return;
        OpenPage("give", "Giao bài", Wpf.Ui.Controls.SymbolRegular.BookOpen24, new AssignmentsPage(_assignments, _assignmentSender, _assignmentReturns, _assignmentDrafts, _assignmentTemplates, this, _logger));
    }

    public string? CurrentRoomId => _server is null ? null : _settings.RoomId;

    public string DefaultClassName => _settings.ClassName;

    public string DefaultTitle => string.IsNullOrWhiteSpace(_settings.AssignmentCode) ? $"Bài {DateTime.Now:dd/MM HH'h'mm}" : _settings.AssignmentCode.Trim();

    public bool IsInExam(string machine) => _quizzes.All.Any(q => q.StoppedAt is null && !q.InLobby
        && q.Args.Mode == QLPM.Core.Classroom.QuizModes.Exam && q.IsWorking(machine));

    /// <summary>Báo hết giờ cho máy chưa nộp. Bỏ máy đang thi: thông báo sẽ che đề và bị tính là rời màn hình thi.</summary>
    private async void DueTimer_Tick(object? sender, EventArgs e)
    {
        if (_assignments.Folders.RetryDue) _ = _assignments.Folders.CheckAsync();
        if (_server is null) return;
        try
        {
            var online = OnlineMachines();
            await _assignmentSender.SyncMachinesAsync(_settings.RoomId, online);
            if (online.Count == 0) return;
            var free = online.Where(m => !IsInExam(m)).ToList();
            await _assignmentSender.NotifyDueAsync(_settings.RoomId, free);
            await _assignmentReturns.InviteAsync(free);
        }
        catch (Exception ex) { _logger.LogWarning("Không gửi được thông báo hết giờ nộp bài: {Error}", ex.Message); }
    }

    // ───────────── Cài phần mềm ─────────────

    private bool _deploying;
    private CancellationTokenSource? _deployCts;
    private readonly Dictionary<string, string> _installing = new(); // máy → transferId đang cài

    private async void Deploy_Click(object sender, RoutedEventArgs e)
    {
        if (_server is null || _deploying) return;
        // Cài phần mềm là thao tác trên máy cụ thể: chỉ các máy đang chọn (dùng "Chọn tất cả" để cài cả phòng)
        var targets = SelectedRows().Where(r => r.Online).ToList();
        if (targets.Count == 0) return;
        var dialog = new DeployPage(targets.Select(r => r.MachineName).ToList());
        if (!PageWindow.Show(this, "Cài phần mềm", Wpf.Ui.Controls.SymbolRegular.AppsAddIn24, dialog, 820) || dialog.Result is null) return;
        if (_deploying) return;
        var request = dialog.Result;
        _audit.Append("deploy.start", new
        {
            machines = targets.Select(r => r.MachineName), file = request.Args.FileName, size = request.Args.Size,
            sha256 = request.Args.Sha256, signer = request.Signer, request.Args.Arguments, request.Args.AllowUnsigned,
            canary = request.Rollout.CanaryCount, batch = request.Rollout.BatchSize, stopOnFailure = request.Rollout.StopOnFailure,
        });
        _deploying = true;
        _deployCts = new CancellationTokenSource();
        DeployCancelButton.Visibility = Visibility.Visible;
        DeployCancelButton.IsEnabled = true;
        UpdateCommandButtons();
        try { await DeployAsync(targets, request, _deployCts.Token); }
        finally
        {
            _deploying = false;
            _deployCts.Dispose();
            _deployCts = null;
            _installing.Clear();
            DeployCancelButton.Visibility = Visibility.Collapsed;
            UpdateCommandButtons();
        }
    }

    private async void DeployCancel_Click(object sender, RoutedEventArgs e)
    {
        if (_server is null || _deployCts is null) return;
        if (!FluentMessageBox.Confirm(this, "Dừng cài", "Dừng bộ cài đang chạy trên các máy và bỏ qua các máy chưa cài?", "Dừng cài", FluentMessageBox.Kind.Danger)) return;
        DeployCancelButton.IsEnabled = false;
        _deployCts.Cancel();
        _audit.Append("deploy.cancel", new { machines = _installing.Keys.ToList() });
        foreach (var (machine, transferId) in _installing.ToList())
        {
            var r = await _server.SendCommandAsync(machine, CommandTypes.HelperDeployCancel, CommandArgs.ToElement(new DeployCancelArgs(transferId)));
            _logger.LogInformation("{Machine}: dừng cài: {Result}", machine, r.Ok ? "OK" : r.Error);
        }
    }

    /// <summary>
    /// Cài theo đợt: các máy cài thử trước (phải thành công hết), rồi từng đợt; trong một đợt tối đa 5 máy nhận file cùng lúc
    /// để không nghẽn mạng. Đợt có máy lỗi thì dừng các đợt sau (nếu GV chọn).
    /// </summary>
    private async Task DeployAsync(IReadOnlyList<StudentRow> targets, DeployRequest request, CancellationToken ct)
    {
        string name = request.Args.FileName;
        var waves = RolloutPlan.Waves(targets, request.Rollout);
        _logger.LogInformation("Cài {File} lên {Count} máy: {Plan}", name, targets.Count, RolloutPlan.Describe(waves));
        foreach (var w in waves.Skip(1))
            foreach (var r in w.Targets) r.LastResult = $"Cài {name}: chờ đợt {w.Number}/{waves.Count}";
        int ok = 0, failed = 0;
        for (int i = 0; i < waves.Count; i++)
        {
            var wave = waves[i];
            if (ct.IsCancellationRequested) break;
            if (i > 0 && request.Rollout.PauseSeconds > 0)
            {
                foreach (var r in wave.Targets) r.LastResult = $"Cài {name}: đợt {wave.Number} bắt đầu sau {request.Rollout.PauseSeconds} giây";
                try { await Task.Delay(TimeSpan.FromSeconds(request.Rollout.PauseSeconds), ct); }
                catch (OperationCanceledException) { break; }
            }
            if (waves.Count > 1)
                _logger.LogInformation("Cài {File}: đợt {N}/{Total}{Canary}: {Machines}", name, wave.Number, waves.Count,
                    wave.Canary ? " (cài thử)" : "", string.Join(", ", wave.Targets.Select(r => r.MachineName)));
            // Có giao diện: GV phải bấm từng máy, không giới hạn số máy chạy cùng lúc (gửi file vẫn tuần tự theo mạng).
            using var gate = new SemaphoreSlim(request.Args.Interactive ? Math.Max(1, wave.Targets.Count) : 5);
            var results = await Task.WhenAll(wave.Targets.Select(async row =>
            {
                try { await gate.WaitAsync(ct); }
                catch (OperationCanceledException)
                {
                    row.LastResult = $"Cài {name}: đã bỏ qua (GV dừng)";
                    return false;
                }
                try { return await DeployOneAsync(row, request, ct); }
                finally { gate.Release(); }
            }));
            int waveFailed = results.Count(r => !r);
            ok += results.Length - waveFailed;
            failed += waveFailed;
            _audit.Append("deploy.wave", new { file = name, wave = wave.Number, canary = wave.Canary, ok = results.Length - waveFailed, failed = waveFailed });
            if (i < waves.Count - 1 && !RolloutPlan.ShouldContinue(wave.Canary, waveFailed, request.Rollout))
            {
                var skipped = waves.Skip(i + 1).SelectMany(w => w.Targets).ToList();
                _logger.LogWarning("Cài {File}: {What} có {Failed} máy lỗi, dừng: chưa cài {Count} máy còn lại.", name,
                    wave.Canary ? "đợt cài thử" : $"đợt {wave.Number}", waveFailed, skipped.Count);
                foreach (var r in skipped) r.LastResult = $"Cài {name}: bỏ qua ({(wave.Canary ? "máy cài thử lỗi" : $"đợt {wave.Number} có máy lỗi")})";
                break;
            }
        }
        if (ct.IsCancellationRequested)
            foreach (var r in targets.Where(r => r.LastResult.Contains("chờ đợt") || r.LastResult.Contains("bắt đầu sau")))
                r.LastResult = $"Cài {name}: đã bỏ qua (GV dừng)";
        _logger.LogInformation("Cài {File}: {Ok} máy thành công, {Failed} máy lỗi.", name, ok, failed);
        _audit.Append("deploy.done", new { file = name, ok, failed });
    }

    private async Task<bool> DeployOneAsync(StudentRow row, DeployRequest request, CancellationToken ct)
    {
        var server = _server;
        if (server is null) return false;
        // Mỗi máy một mã chuyển riêng; lệnh ký vẫn mang SHA-256 của gói.
        var args = request.Args with { TransferId = StreamIds.New() };
        string name = args.FileName;
        int lastPercent = -1;
        var progress = new Progress<long>(sent =>
        {
            int percent = (int)(sent * 100 / Math.Max(1, args.Size));
            if (percent == lastPercent) return;
            lastPercent = percent;
            row.LastResult = $"Cài {name}: gửi file {percent}%";
        });
        if (ct.IsCancellationRequested)
        {
            row.LastResult = $"Cài {name}: đã bỏ qua (GV dừng)";
            return false;
        }
        row.LastResult = $"Cài {name}: gửi file…";
        bool sent;
        try { sent = await server.SendFileAsync(row.MachineName, args.TransferId, request.Path, progress, ct); }
        catch (OperationCanceledException) { sent = false; }
        if (ct.IsCancellationRequested)
        {
            row.LastResult = $"Cài {name}: đã dừng khi đang gửi file";
            return false;
        }
        if (!sent)
        {
            row.LastResult = $"Cài {name}: LỖI gửi file (máy mất kết nối?)";
            _logger.LogWarning("{Machine}: gửi {File} lỗi.", row.MachineName, name);
            return false;
        }
        row.LastResult = args.Interactive ? $"Cài {name}: bộ cài đang hiện trên máy, mở Điều khiển để bấm" : $"Cài {name}: đang cài…";
        _installing[row.MachineName] = args.TransferId;
        if (args.Interactive) OpenControl(row); // bộ phát input SYSTEM đã bật, GV bấm Next được ngay
        var started = Stopwatch.StartNew();
        var ticker = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        ticker.Tick += (_, _) => row.LastResult = (args.Interactive ? "Cài (có giao diện) " : "Cài ") +
            $"{name}: đang cài… {started.Elapsed:mm\\:ss} (tối đa {args.TimeoutMinutes} phút)";
        ticker.Start();
        CommandResultMessage result;
        try
        {
            result = await server.SendCommandAsync(row.MachineName, CommandTypes.HelperDeploy, CommandArgs.ToElement(args),
                TimeSpan.FromMinutes(args.TimeoutMinutes + 5));
        }
        finally
        {
            ticker.Stop();
            _installing.Remove(row.MachineName);
        }
        if (result.Ok && args.AgentUpdate)
        {
            string to = result.Data?.TryGetProperty("to", out var t) == true ? t.GetString() ?? "" : "";
            string from = result.Data?.TryGetProperty("from", out var f) == true ? f.GetString() ?? "" : "";
            row.LastResult = $"Cập nhật QLPM {from} → {to}: đã chạy bộ cài, máy sẽ vào lại phòng sau ít phút {DateTime.Now:HH:mm}";
            _logger.LogInformation("{Machine}: cập nhật QLPM {From} → {To}. {Detail}", row.MachineName, from, to, Summarize(result.Data));
        }
        else if (result.Ok)
        {
            bool reboot = result.Data?.TryGetProperty("rebootRequired", out var rb) == true && rb.GetBoolean();
            row.LastResult = $"Cài {name}: OK{(reboot ? " (cần khởi động lại)" : "")} {DateTime.Now:HH:mm}";
            _logger.LogInformation("{Machine}: cài {File} xong. {Detail}", row.MachineName, name, Summarize(result.Data));
        }
        else
        {
            row.LastResult = $"Cài {name}: LỖI {DeployErrorText(result.Error)}";
            _logger.LogWarning("{Machine}: cài {File} lỗi: {Error}", row.MachineName, name, result.Error);
        }
        _audit.Append("deploy.result", new { machine = row.MachineName, file = name, ok = result.Ok, error = result.Error });
        return result.Ok;
    }

    private static string DeployErrorText(string? error) => error switch
    {
        "hash-mismatch" => "file nhận được bị sai lệch",
        "file-incomplete" => "file nhận chưa đủ",
        "timeout" => "quá thời gian, đã dừng bộ cài (bộ cài .exe chờ bấm Next? cần tham số cài im lặng)",
        "cancelled" => "GV đã dừng bộ cài",
        "untrusted-no-signature" => "gói không có chữ ký số",
        "busy" => "máy đang cài gói khác",
        "no-user-session" => "chưa có ai đăng nhập máy (cài có giao diện cần người dùng đăng nhập)",
        "exit-code-1618" => "máy đang chạy bộ cài khác (1618)",
        "exit-code-1603" => "bộ cài báo lỗi (1603)",
        "exit-code-1638" => "đã cài phiên bản khác (1638)",
        "untrusted-publisher" or "no-publisher" or "not-qlpm-student" or "same-version" or "downgrade" or "no-version"
            or "unsigned-update" or "untrusted-bad-digest" => AgentUpdatePolicy.Describe(error),
        "not-supported" => "máy chưa có Helper hỗ trợ cập nhật QLPM",
        _ when error?.StartsWith("untrusted-") == true => "chữ ký không hợp lệ: " + error["untrusted-".Length..],
        _ => error ?? "",
    };

    // ───────────── IP / DNS ─────────────

    private async void Net_Click(object sender, RoutedEventArgs e)
    {
        if (_server is null) return;
        var targets = SelectedRows().Where(r => r.Online).ToList();
        if (targets.Count == 0) return;
        string? current = targets.Count == 1 ? targets[0].RemoteAddress.Split(':')[0] : null;
        var dialog = new NetConfigPage(targets.Select(r => r.MachineName).ToList(), current);
        if (!PageWindow.Show(this, "Đổi IP / DNS", Wpf.Ui.Controls.SymbolRegular.NetworkCheck24, dialog, 680) || dialog.Result is null) return;
        var args = dialog.Result;
        _audit.Append("net.config", new { machines = targets.Select(r => r.MachineName), args });
        await Task.WhenAll(targets.Select(r => ApplyNetConfigAsync(r, args)));
    }

    /// <summary>
    /// Gửi cấu hình rồi thử xác nhận mỗi 3s. Đổi IP làm Agent rớt và kết nối lại; xác nhận chỉ tới được máy
    /// khi Agent đã kết nối lại bằng cấu hình mới. Không xác nhận được trước hạn thì máy tự hoàn tác.
    /// </summary>
    private async Task ApplyNetConfigAsync(StudentRow row, NetConfigArgs args)
    {
        var server = _server;
        if (server is null) return;
        row.LastResult = "IP/DNS: đang gửi…";
        var result = await server.SendCommandAsync(row.MachineName, CommandTypes.HelperNetConfig, CommandArgs.ToElement(args));
        if (!result.Ok || result.Data?.TryGetProperty("changeId", out var idElement) != true)
        {
            row.LastResult = "IP/DNS: LỖI " + result.Error;
            _logger.LogWarning("{Machine}: đổi IP/DNS lỗi: {Error}", row.MachineName, result.Error);
            return;
        }
        string changeId = idElement.GetString()!;
        _logger.LogInformation("{Machine}: đã áp thử cấu hình mạng {Id}, chờ máy liên lạc lại để xác nhận…", row.MachineName, changeId);
        row.LastResult = "IP/DNS: đang chờ máy liên lạc lại…";

        var deadline = DateTime.UtcNow.AddSeconds(args.RevertSeconds - 5);
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            var confirm = await server.SendCommandAsync(row.MachineName, CommandTypes.HelperNetConfirm,
                CommandArgs.ToElement(new NetConfirmArgs(changeId)), TimeSpan.FromSeconds(5));
            if (confirm.Ok)
            {
                row.LastResult = $"IP/DNS: đã đổi và xác nhận ({DateTime.Now:HH:mm:ss})";
                _logger.LogInformation("{Machine}: xác nhận cấu hình mạng {Id}.", row.MachineName, changeId);
                _audit.Append("net.confirm", new { machine = row.MachineName, changeId });
                return;
            }
            if (confirm.Error == "no-such-change") break; // máy đã tự hoàn tác
        }
        row.LastResult = "IP/DNS: không liên lạc lại được, máy sẽ tự trả về cấu hình cũ";
        _logger.LogWarning("{Machine}: không xác nhận được cấu hình mạng {Id}; máy tự hoàn tác.", row.MachineName, changeId);
    }

    // ───────────── Nguồn ─────────────

    private void Power_Click(object sender, RoutedEventArgs e)
    {
        PowerButton.ContextMenu.PlacementTarget = PowerButton;
        PowerButton.ContextMenu.IsOpen = true;
    }

    private async void PowerItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string action } item) return;
        var selected = SelectedRows().Where(r => r.Online).ToList();
        var targets = selected.Count > 0 ? selected : _rows.Where(r => r.Online).ToList();
        if (targets.Count == 0) return;
        string scope = selected.Count > 0 ? $"{targets.Count} máy đang chọn" : $"CẢ PHÒNG ({targets.Count} máy)";
        if (action != PowerActions.Cancel &&
            !FluentMessageBox.Confirm(this, "Nguồn máy học sinh",
                $"{item.Header} cho {scope}?" + Environment.NewLine + Environment.NewLine +
                "Học sinh chưa lưu bài có thể mất dữ liệu.",
                item.Header?.ToString() ?? "Thực hiện", FluentMessageBox.Kind.Danger, image: MessageBoxImage.Warning)) return;
        int delay = action is PowerActions.Shutdown or PowerActions.Restart ? 30 : 0;
        _audit.Append("power", new { action, machines = targets.Select(r => r.MachineName) });
        await RunOnRowsAsync(targets, CommandTypes.HelperPower, CommandArgs.ToElement(new PowerArgs(action, delay)));
    }

    public event Action? PresentationEnded;

    public async Task StopPresentationAsync()
    {
        var presentation = _presentation;
        _presentation = null;
        if (presentation is null) return;
        await presentation.DisposeAsync();
        _audit.Append("present.stop", new { source = presentation.RelaySource ?? "teacher" });
        SetPresentToggle();
        PresentationEnded?.Invoke();
    }

    /// <summary>Chiếu màn hình một máy HS cho các máy còn lại (thay buổi chiếu đang có, nếu có).</summary>
    public async Task<PresentationController?> StartStudentProjectionAsync(string machine)
    {
        if (_server is null) return null;
        await StopPresentationAsync();
        var options = new PresentationController.PresentOptions(PresentPreset, null, Bandwidth.DefaultBudgetBps(Bandwidth.DetectLinkSpeedBps()));
        var presentation = new PresentationController(_server, _logger, PresentLockCheck.IsChecked == true, options, relaySource: machine);
        _presentation = presentation;
        await presentation.StartAsync(_rows.Where(r => r.Online).Select(r => r.MachineName));
        _audit.Append("present.start", new { source = machine, viewers = presentation.ViewerCount, lockInput = PresentLockCheck.IsChecked == true });
        SetPresentToggle();
        return presentation;
    }

    /// <summary>Mức chất lượng chiếu đang chọn (cũng dùng khi chiếu máy HS cho cả lớp).</summary>
    public StreamPreset PresentPreset => StreamPresets.Present(_settings.PresentQuality);

    public bool ControlToolbarCollapsed
    {
        get => _settings.ControlToolbarCollapsed;
        set => SaveSetting(s => s.ControlToolbarCollapsed = value);
    }

    /// <summary>Đổi một lựa chọn giao diện rồi lưu teacher.json; lỗi ghi đĩa chỉ ghi nhật ký.</summary>
    private void SaveSetting(Action<TeacherSettings> change)
    {
        change(_settings);
        try { _settings.Save(TeacherSettings.DefaultPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _logger.LogWarning("Không lưu được cài đặt: {Error}", ex.Message); }
    }

    /// <summary>Mức chất lượng xem/điều khiển máy HS; đổi trong cửa sổ điều khiển thì nhớ cho lần sau.</summary>
    public string ControlQuality
    {
        get => StreamPresets.Normalize(_settings.ControlQuality);
        set
        {
            value = StreamPresets.Normalize(value);
            if (value == _settings.ControlQuality) return;
            _settings.ControlQuality = value;
            _settings.Save(TeacherSettings.DefaultPath);
            SyncQualitySettings();
        }
    }

    /// <summary>
    /// Màn hình + chất lượng cho buổi chiếu GV. Máy có từ 2 màn hình thì hỏi (chọn sẵn lần trước), một màn hình thì
    /// dùng luôn mức trong Cài đặt. Null = GV bấm Hủy.
    /// </summary>
    private PresentationController.PresentOptions? PickPresentOptions()
    {
        var displays = QLPM.Core.Agent.Displays.Enumerate();
        long? link = Bandwidth.DetectLinkSpeedBps();
        if (displays.Count > 1)
        {
            var pick = new PresentPickWindow(displays, _settings.PresentDisplay, _settings.PresentQuality, _rows.Count(r => r.Online), link) { Owner = this };
            if (pick.ShowDialog() != true) return null;
            if (pick.DisplayId != _settings.PresentDisplay || pick.Quality != _settings.PresentQuality)
            {
                (_settings.PresentDisplay, _settings.PresentQuality) = (pick.DisplayId, pick.Quality);
                _settings.Save(TeacherSettings.DefaultPath);
                SyncQualitySettings();
            }
        }
        return new PresentationController.PresentOptions(PresentPreset, _settings.PresentDisplay, Bandwidth.DefaultBudgetBps(link),
            UseH264: !string.Equals(_settings.PresentCodec, "jpeg", StringComparison.OrdinalIgnoreCase),
            Multicast: _settings.MulticastEndPoint(), MulticastTtl: Math.Clamp(_settings.MulticastTtl, 1, 8));
    }

    private void SetPresentToggle()
    {
        _syncingPresent = true;
        try
        {
            PresentToggle.IsChecked = _presentation is { RelaySource: null };
            ProjectStudentToggle.IsChecked = _presentation is { RelaySource: not null };
        }
        finally { _syncingPresent = false; }
        UpdateCommandButtons();
    }

    /// <summary>Máy HS sẽ được chiếu khi bấm "Chiếu máy HS": đúng một máy đang chọn và đang trực tuyến.</summary>
    private StudentRow? ProjectionSource()
    {
        var selected = SelectedRows();
        return selected.Count == 1 && selected[0].Online ? selected[0] : null;
    }

    private void UpdatePresentLabel()
    {
        bool teacher = _presentation is { RelaySource: null };
        PresentToggleText.Text = teacher ? "Dừng chiếu GV" : "Chiếu màn hình GV";
        PresentToggle.SetTip(teacher ? "Dừng chiếu màn hình GV"
            : "Chiếu màn hình máy GV cho mọi máy đang trực tuyến (khóa phím HS: xem Cài đặt)");
        if (_presentation?.RelaySource is { } src)
        {
            ProjectStudentText.Text = "Dừng chiếu HS";
            ProjectStudentToggle.SetTip($"Dừng chiếu màn hình máy {src}");
        }
        else
        {
            ProjectStudentText.Text = "Chiếu máy HS";
            ProjectStudentToggle.SetTip(ProjectionSource() is { } row
                ? $"Chiếu màn hình máy {row.MachineName} cho các máy còn lại"
                : "Chiếu màn hình máy đang chọn cho các máy còn lại");
        }
    }

    /// <summary>Mở (hoặc dùng lại) cửa sổ điều khiển của máy HS rồi bắt đầu chiếu máy đó cho cả lớp.</summary>
    private async Task ProjectStudentAsync(StudentRow row)
    {
        if (_server is null || !row.Online) return;
        if (_controlWindows.TryGetValue(row.MachineName, out var existing))
        {
            existing.Activate();
            await existing.StartProjectionAsync();
            return;
        }
        var window = new ControlWindow(_server, row.MachineName, _logger, this) { Owner = this, ProjectOnStart = true };
        _controlWindows[row.MachineName] = window;
        window.Closed += (_, _) => _controlWindows.Remove(row.MachineName);
        window.Show();
    }

    private readonly Dictionary<string, ControlWindow> _controlWindows = new(StringComparer.OrdinalIgnoreCase);

    private void Control_Click(object sender, RoutedEventArgs e)
    {
        var selected = SelectedRows();
        if (selected.Count == 1) OpenControl(selected[0]);
    }

    private void Tile_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { DataContext: StudentRow row }) OpenControl(row);
    }

    private void OpenControl(StudentRow row)
    {
        if (_server is null || !row.Online) return;
        if (_controlWindows.TryGetValue(row.MachineName, out var existing)) { existing.Activate(); return; }
        var window = new ControlWindow(_server, row.MachineName, _logger, this) { Owner = this };
        _controlWindows[row.MachineName] = window;
        window.Closed += (_, _) => _controlWindows.Remove(row.MachineName);
        window.Show();
    }

    // Khóa/mở: áp cho các máy đang chọn; không chọn máy nào thì áp cả phòng (khóa cả phòng phải xác nhận).
    private async void Blank_Click(object sender, RoutedEventArgs e)
    {
        var targets = SelectedRows().Where(r => r.Online).ToList();
        if (targets.Count == 0)
        {
            targets = _rows.Where(r => r.Online).ToList();
            if (!FluentMessageBox.Confirm(this, "Khóa màn hình", $"Khóa màn hình cả phòng ({targets.Count} máy)?", "Khóa cả phòng", enterConfirms: false)) return;
        }
        await RunOnRowsAsync(targets, CommandTypes.ScreenBlank, CommandArgs.ToElement(new BlankArgs()));
    }

    private async void Unblank_Click(object sender, RoutedEventArgs e)
    {
        var selected = SelectedRows().Where(r => r.Online).ToList();
        var targets = selected.Count > 0 ? selected : _rows.Where(r => r.Blanked).ToList();
        await RunOnRowsAsync(targets, CommandTypes.ScreenUnblank, null);
    }

    private Task RunOnSelectedAsync(string type, JsonElement? args) =>
        RunOnRowsAsync(SelectedRows().Where(r => r.Online).ToList(), type, args);

    private async Task RunOnRowsAsync(IReadOnlyList<StudentRow> rows, string type, JsonElement? args)
    {
        if (_server is null || rows.Count == 0) return;
        foreach (var r in rows) r.LastResult = $"{type}: đang gửi…";
        var sw = Stopwatch.StartNew();
        var results = await _server.SendCommandToManyAsync(rows.Select(r => r.MachineName), type, args);
        sw.Stop();

        foreach (var (machine, result) in results)
        {
            string detail = result.Ok ? $"OK ({sw.ElapsedMilliseconds} ms) {Summarize(result.Data)}" : $"LỖI: {result.Error}";
            if (_rowsByMachine.TryGetValue(machine, out var row))
            {
                row.LastResult = $"{type}: {detail}";
                if (result.Ok && type == CommandTypes.ScreenBlank) row.Blanked = true;
                if (result.Ok && type == CommandTypes.ScreenUnblank) row.Blanked = false;
            }
            if (rows.Count <= 3 || !result.Ok) _logger.LogInformation("{Machine} ← {Type}: {Detail}", machine, type, detail);
        }
        if (rows.Count > 3) _logger.LogInformation("{Type}: {Ok}/{Total} máy OK.", type, results.Count(r => r.Value.Ok), results.Count);
        UpdateCommandButtons();
    }

    private static string Summarize(JsonElement? data)
    {
        if (data is not { ValueKind: JsonValueKind.Object } obj) return "";
        return string.Join(", ", obj.EnumerateObject().Select(p => $"{p.Name}={p.Value}"));
    }

    private async void WatchCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_server is null) return;
        bool on = WatchCheck.IsChecked == true;
        _server.AutoThumbnails = on ? Thumbs : null;
        if (!on) foreach (var r in _rows) r.ClearThumbnail();
        var online = _rows.Where(r => r.Online).ToList();
        await RunOnRowsAsync(online, on ? CommandTypes.ScreenThumbsStart : CommandTypes.ScreenThumbsStop,
            on ? CommandArgs.ToElement(Thumbs) : null);
    }

    private async void Message_Click(object sender, RoutedEventArgs e)
    {
        if (_server is null) return;
        var selectedOnline = SelectedRows().Where(r => r.Online).ToList();
        var dialog = new SendMessageWindow(selectedOnline.Count) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result is null) return;

        var targets = dialog.ToAll ? _rows.Where(r => r.Online).ToList() : selectedOnline;
        _logger.LogInformation("Gửi tin nhắn tới {Count} máy.", targets.Count);
        await RunOnRowsAsync(targets, CommandTypes.MessageShow, CommandArgs.ToElement(dialog.Result));
    }

    private async void Wake_Click(object sender, RoutedEventArgs e)
    {
        var targets = SelectedRows().Where(r => r.CanWake).ToList();
        if (targets.Count == 0) return;
        WakeButton.IsEnabled = false;
        try
        {
            for (int i = 0; i < targets.Count; i += WakeBatchSize)
            {
                if (i > 0) await Task.Delay(WakeBatchDelay);
                var batch = targets.Skip(i).Take(WakeBatchSize).ToList();
                await WakeBatchAsync(batch, i / WakeBatchSize + 1);
            }
        }
        finally
        {
            UpdateCommandButtons();
        }
    }

    /// <summary>
    /// Bật một đợt máy. Cùng mạng với máy GV: phát tại chỗ. Mạng/VLAN khác: nhờ một máy HS đang bật ở mạng đó phát hộ
    /// (agent.wake, lệnh có ký); không có máy nào đang bật ở đó thì thử broadcast có hướng (router thường chặn).
    /// </summary>
    private async Task WakeBatchAsync(List<StudentRow> batch, int round)
    {
        var plan = WakePlanner.Plan(
            batch.Select(r => new WakeTarget(r.MachineName, r.MacAddresses, r.RemoteAddress)),
            _rows.Where(r => r.Online).Select(r => new WakeRelayCandidate(r.MachineName, r.RemoteAddress)),
            Ipv4Subnet.Local(), _settings.WakeSubnetPrefix);
        string now = DateTime.Now.ToString("HH:mm:ss");
        int sent = plan.Local.Count == 0 ? 0 : await WakeOnLan.SendAsync(plan.Local.SelectMany(t => t.Macs));
        foreach (var t in plan.Local) SetWakeResult(t.Machine, $"WOL: đã gửi gói đánh thức ({now})");
        foreach (var (target, broadcast) in plan.Directed)
        {
            sent += await WakeOnLan.SendAsync(target.Macs, [new System.Net.IPEndPoint(broadcast, WakeOnLan.DefaultPort)]);
            SetWakeResult(target.Machine, $"WOL: khác mạng, không có máy nào ở {broadcast} đang bật để phát hộ; đã thử broadcast có hướng ({now})");
        }
        var relayed = new List<object>();
        foreach (var (relay, list) in plan.ByRelay)
        {
            var args = CommandArgs.ToElement(new AgentWakeArgs(list.SelectMany(t => t.Macs).ToList()));
            var result = _server is null ? null : await _server.SendCommandAsync(relay, CommandTypes.AgentWake, args, TimeSpan.FromSeconds(15));
            foreach (var t in list)
                SetWakeResult(t.Machine, result is { Ok: true } ? $"WOL: nhờ {relay} phát hộ ({now})" : $"WOL: nhờ {relay} phát hộ LỖI {result?.Error}");
            relayed.Add(new { relay, machines = list.Select(t => t.Machine), ok = result?.Ok == true });
        }
        _audit.Append("wol.sent", new { machines = batch.Select(r => r.MachineName), packets = sent, relayed,
            directed = plan.Directed.Select(d => d.Target.Machine) });
        _logger.LogInformation("Bật máy đợt {N}: {Local} máy tại chỗ, {Relayed} máy nhờ phát hộ, {Directed} máy broadcast có hướng.", round,
            plan.Local.Count, plan.ByRelay.Sum(p => p.Value.Count), plan.Directed.Count);
    }

    private void SetWakeResult(string machine, string text)
    {
        if (_rowsByMachine.TryGetValue(machine, out var row)) row.LastResult = text;
    }

    // ───────────── Gửi tệp, đóng trình duyệt, gọi ngẫu nhiên, chuyển phòng ─────────────

    private bool _pushing;

    /// <summary>Máy đang chọn (trực tuyến), không chọn máy nào thì cả phòng.</summary>
    private List<StudentRow> SelectedOrAllOnline()
    {
        var selected = SelectedRows().Where(r => r.Online).ToList();
        return selected.Count > 0 ? selected : _rows.Where(r => r.Online).ToList();
    }

    private async void PushFiles_Click(object sender, RoutedEventArgs e)
    {
        if (_server is null || _pushing) return;
        var selectedOnline = SelectedRows().Where(r => r.Online).ToList();
        var dialog = new FilePushWindow(selectedOnline.Count) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result is null) return;
        var targets = dialog.ToAll || selectedOnline.Count == 0 ? _rows.Where(r => r.Online).ToList() : selectedOnline;
        if (targets.Count == 0) return;
        var args = dialog.Result;
        var paths = dialog.Paths.ToList();
        _audit.Append("files.push", new { machines = targets.Select(r => r.MachineName), folder = args.Folder, files = args.Files.Select(f => new { f.Name, f.Size, f.Sha256 }) });
        _pushing = true;
        UpdateCommandButtons();
        try
        {
            using var gate = new SemaphoreSlim(5);
            var results = await Task.WhenAll(targets.Select(async row =>
            {
                await gate.WaitAsync();
                try { return await PushFilesOneAsync(row, args, paths); }
                finally { gate.Release(); }
            }));
            _logger.LogInformation("Gửi {Files} file tới máy HS: {Ok}/{Total} máy nhận được.", args.Files.Count, results.Count(r => r), results.Length);
        }
        finally
        {
            _pushing = false;
            UpdateCommandButtons();
        }
    }

    private async Task<bool> PushFilesOneAsync(StudentRow row, QLPM.Core.Classroom.FilePushArgs args, IReadOnlyList<string> paths)
    {
        var server = _server;
        if (server is null) return false;
        var files = args.Files.Select(f => f with { TransferId = StreamIds.New() }).ToList();
        for (int i = 0; i < files.Count; i++)
        {
            if (files[i].Size == 0) continue;
            row.LastResult = $"Gửi file: {files[i].Name}…";
            if (!await server.SendFileAsync(row.MachineName, files[i].TransferId, paths[i]))
            {
                row.LastResult = "Gửi file: LỖI truyền file";
                return false;
            }
        }
        var result = await server.SendCommandAsync(row.MachineName, CommandTypes.FilesPush,
            CommandArgs.ToElement(args with { Files = files }), TimeSpan.FromSeconds(60));
        row.LastResult = result.Ok ? $"Đã gửi {files.Count} file {DateTime.Now:HH:mm}" : $"Gửi file: LỖI {result.Error}";
        if (!result.Ok) _logger.LogWarning("{Machine}: gửi file lỗi: {Error}", row.MachineName, result.Error);
        return result.Ok;
    }

    private async void CloseBrowser_Click(object sender, RoutedEventArgs e)
    {
        if (_server is null) return;
        var targets = SelectedOrAllOnline();
        if (targets.Count == 0) return;
        bool all = SelectedRows().All(r => !r.Online);
        if (!FluentMessageBox.Confirm(this, "Đóng trình duyệt",
                (all ? $"Đóng trình duyệt trên cả phòng ({targets.Count} máy)?" : $"Đóng trình duyệt trên {targets.Count} máy đang chọn?") +
                "\n\nTrình duyệt được xin đóng trước (tự lưu các tab), sau 3 giây vẫn mở thì buộc tắt.",
                "Đóng trình duyệt", enterConfirms: false)) return;
        _audit.Append("browser.close", new { machines = targets.Select(r => r.MachineName) });
        await RunOnRowsAsync(targets, CommandTypes.BrowserClose, CommandArgs.ToElement(new QLPM.Core.Classroom.BrowserCloseArgs()));
    }

    private readonly QLPM.Core.Classroom.SpotlightPicker _spotlightPicker = new();
    private SpotlightWindow? _spotlightWindow;

    private void Spotlight_Click(object sender, RoutedEventArgs e)
    {
        if (_server is null) return;
        if (_spotlightWindow is not null) { _spotlightWindow.Activate(); return; }
        _spotlightWindow = new SpotlightWindow(_spotlightPicker,
            () => _rows.Where(r => r.Online).Select(r => new SpotlightCandidate(r.MachineName, r.StudentName ?? r.UserName)).ToList(),
            async (machine, args) =>
            {
                if (_server is null) return "chưa mở phòng";
                var result = await _server.SendCommandAsync(machine, CommandTypes.Spotlight, CommandArgs.ToElement(args), TimeSpan.FromSeconds(10));
                if (_rowsByMachine.TryGetValue(machine, out var row)) row.LastResult = result.Ok ? $"⭐ Được gọi {DateTime.Now:HH:mm}" : $"Gọi: LỖI {result.Error}";
                _audit.Append("spotlight", new { machine, ok = result.Ok });
                return result.Ok ? null : result.Error;
            },
            async machine =>
            {
                if (!_rowsByMachine.TryGetValue(machine, out var row) || !row.Online) return;
                if (_presentation is { RelaySource: not null }) await StopPresentationAsync();
                await ProjectStudentAsync(row);
                SetPresentToggle();
            },
            machine => { if (_rowsByMachine.TryGetValue(machine, out var row)) OpenControl(row); }) { Owner = this };
        _spotlightWindow.Closed += (_, _) => _spotlightWindow = null;
        _spotlightWindow.Show();
    }

    private async void MoveRoom_Click(object sender, RoutedEventArgs e)
    {
        if (_server is null || _roster is null) return;
        var targets = SelectedRows().Where(r => r.Online).ToList();
        if (targets.Count == 0) return;
        var dialog = new RoomMoveWindow(targets.Select(r => r.MachineName).ToList(), _settings.RoomId) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result is not { } room) return;
        _audit.Append("room.move", new { machines = targets.Select(r => r.MachineName), from = _settings.RoomId, to = room });
        _logger.LogInformation("Chuyển {Count} máy sang phòng {Room}.", targets.Count, room);
        var results = await _server.SendCommandToManyAsync(targets.Select(r => r.MachineName), CommandTypes.HelperRoomMove,
            CommandArgs.ToElement(new RoomMoveArgs(room)));
        int moved = 0;
        foreach (var (machine, result) in results)
        {
            if (!_rowsByMachine.TryGetValue(machine, out var row)) continue;
            if (result.Ok)
            {
                // máy rời phòng: bỏ khỏi danh sách phòng này (sẽ hiện ở phòng mới)
                moved++;
                _roster?.Remove(machine);
                _rows.Remove(row);
                _rowsByMachine.Remove(machine);
            }
            else
            {
                row.LastResult = $"Chuyển phòng: LỖI {result.Error}";
                _logger.LogWarning("{Machine}: chuyển phòng lỗi: {Error}", machine, result.Error);
            }
        }
        _logger.LogInformation("Đã chuyển {Moved}/{Total} máy sang phòng {Room}.", moved, targets.Count, room);
        UpdateCommandButtons();
    }

    // ───────────── Học sinh, thiết bị, sổ sửa chữa, báo cáo ─────────────

    private InventoryStore? _inventory;
    private RepairBook? _repairs;
    private StudentList? _studentList;

    private void OpenRoomRecords(string room)
    {
        CloseRoomRecords();
        _inventory = new InventoryStore(InventoryStore.PathForRoom(room));
        _repairs = new RepairBook(RepairBook.PathForRoom(room));
        _studentList = new StudentList(StudentList.PathForRoom(room));
        _repairs.Changed += OnRecordsChanged;
        _studentList.Changed += OnRecordsChanged;
        ImportRoomStudents(room);
        AnnotateAll();
        RefreshClassesPage();
    }

    private void RefreshClassesPage()
    {
        if (_pages.TryGetValue("classes", out var open) && open.Page is QLPM.Console.Features.Classes.ClassesPage page) page.Refresh();
    }

    private void CloseRoomRecords()
    {
        foreach (var key in new[] { "devices", "repairs", "report" }) ClosePage(key); // trang của phòng cũ
        if (_repairs is not null) _repairs.Changed -= OnRecordsChanged;
        if (_studentList is not null) _studentList.Changed -= OnRecordsChanged;
        _inventory = null;
        _repairs = null;
        _studentList = null;
        RefreshClassesPage();
    }

    private void OnRecordsChanged() => Dispatcher.BeginInvoke(() => { AnnotateAll(); RefreshClassesPage(); });

    private void AnnotateAll()
    {
        foreach (var row in _rows) Annotate(row);
    }

    /// <summary>Tên học sinh (theo lớp đang dạy) và lỗi chưa sửa hiện trên ô máy.</summary>
    private void Annotate(StudentRow row)
    {
        row.StudentName = _studentList?.StudentAt(row.MachineName, _settings.ClassName)?.FullName;
        var open = _repairs?.OpenFor(row.MachineName) ?? [];
        row.RepairNote = open.Count == 0 ? null : string.Join("; ", open.Select(e => e.Issue));
    }

    // ───────────── Quản lý lớp học, thư viện đề thi ─────────────

    private void ClassesNav_Click(object sender, RoutedEventArgs e)
    {
        if (SelectPage("classes")) return;
        OpenPage("classes", "Quản lý lớp học", Wpf.Ui.Controls.SymbolRegular.PeopleCommunity24,
            new QLPM.Console.Features.Classes.ClassesPage(_classBook));
    }

    /// <summary>
    /// Trang Học sinh cũ đã bỏ: lần đầu mở mỗi phòng, lớp có trong danh sách HS của phòng mà sổ lớp chưa có thì chuyển thành lớp
    /// ở Quản lý lớp học (giữ họ tên, mã; chỗ ngồi vẫn khớp theo tên lớp).
    /// </summary>
    private void ImportRoomStudents(string room)
    {
        if (_studentList is null || _settings.RoomStudentsImported.Contains(room, StringComparer.OrdinalIgnoreCase)) return;
        try
        {
            var classes = QLPM.Core.Classroom.ClassSeating.FromRoom(_studentList.All, _classBook.Classes, room,
                QLPM.Core.Classroom.ClassBook.CurrentSchoolYear(DateTime.Now));
            if (classes.Any(c => c.Grade == QLPM.Core.Classroom.ClassSeating.OtherGrade)) _classBook.AddGrade(QLPM.Core.Classroom.ClassSeating.OtherGrade);
            foreach (var c in classes)
                if (_classBook.SaveClass(c) is { } error) _logger.LogWarning("Không chuyển được lớp {Class} của phòng {Room}: {Error}", c.Name, room, error);
                else _logger.LogInformation("Đã chuyển {Count} học sinh lớp {Class} (phòng {Room}) sang Quản lý lớp học", c.Students.Count, c.Name, room);
            SaveSetting(s => s.RoomStudentsImported.Add(room));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Không chuyển được danh sách học sinh phòng {Room}", room);
        }
    }
    private void ExamLibraryNav_Click(object sender, RoutedEventArgs e)
    {
        if (SelectPage("exams")) return;
        OpenPage("exams", "Thư viện đề thi", Wpf.Ui.Controls.SymbolRegular.Library24,
            new QLPM.Console.Features.Exams.ExamLibraryPage(_examLibrary, () => _classBook.Grades, UseExamForQuiz, _ai, OpenAiSettings));
    }

    /// <summary>"Dùng tổ chức thi": mở trang Thi với đề này.</summary>
    private void UseExamForQuiz(QLPM.Core.Classroom.ExamPaper paper)
    {
        if (!SelectPage("quiz")) Quiz_Click(this, new RoutedEventArgs());
        if (_pages.TryGetValue("quiz", out var open) && open.Page is QuizPage quiz) quiz.LoadExam(paper);
    }
    private void DevicesNav_Click(object sender, RoutedEventArgs e) => OpenDevices();

    private void OpenDevices()
    {
        if (_inventory is null) return;
        if (SelectPage("devices")) return;
        OpenPage("devices", "Thiết bị", Wpf.Ui.Controls.SymbolRegular.DesktopPulse24,
            new DevicesPage(_settings.RoomId, _inventory, CheckInventoryAsync, OpenRepairs,
                () => _repairs?.All ?? [], _ai));
    }

    /// <summary>Chạy agent.inventory trên các máy (null = mọi máy trực tuyến), lưu kết quả.</summary>
    private async Task<(int Ok, int Total)> CheckInventoryAsync(IReadOnlyList<string>? machines)
    {
        if (_server is null || _inventory is null) return (0, 0);
        var store = _inventory;
        var targets = (machines is null ? _rows : machines.Select(m => _rowsByMachine.GetValueOrDefault(m)).OfType<StudentRow>())
            .Where(r => r.Online).Select(r => r.MachineName).ToList();
        if (targets.Count == 0) return (0, 0);
        foreach (var m in targets) if (_rowsByMachine.TryGetValue(m, out var row)) row.LastResult = "Kiểm tra phần cứng/mạng…";
        var results = await _server.SendCommandToManyAsync(targets, CommandTypes.AgentInventory, null, TimeSpan.FromSeconds(30));
        int ok = 0;
        foreach (var (machine, result) in results)
        {
            var report = result.Ok ? CommandArgs.Read<InventoryReport>(result.Data) : null;
            if (report is not null)
            {
                ok++;
                // tên máy theo kết nối (không tin tên do máy HS tự báo)
                report = report with { Machine = machine, CheckedAt = DateTimeOffset.UtcNow };
                try { store.Put(report); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _logger.LogWarning("Không lưu được kết quả kiểm tra: {Error}", ex.Message); }
            }
            if (_rowsByMachine.TryGetValue(machine, out var row))
            {
                int warn = report is null ? 0 : InventoryHealth.Warnings(report).Count;
                row.LastResult = report is null ? $"Kiểm tra máy: LỖI {result.Error}" : warn == 0 ? "Kiểm tra máy: bình thường" : $"Kiểm tra máy: {warn} cảnh báo";
            }
        }
        _logger.LogInformation("Kiểm tra phần cứng/mạng: {Ok}/{Total} máy.", ok, targets.Count);
        return (ok, targets.Count);
    }

    private void RepairsNav_Click(object sender, RoutedEventArgs e) => OpenRepairs([]);

    private void OpenRepairs(IReadOnlyList<string> machines)
    {
        if (_repairs is null) return;
        if (!SelectPage("repairs"))
            OpenPage("repairs", "Sổ sửa chữa", Wpf.Ui.Controls.SymbolRegular.Wrench24, new RepairsPage(_repairs, _rows.Select(r => r.MachineName)));
        if (machines.Count > 0 && _pages.TryGetValue("repairs", out var open) && open.Page is RepairsPage page) page.StartNew(machines);
    }

    private void ReportNav_Click(object sender, RoutedEventArgs e)
    {
        if (_inventory is null) return;
        if (SelectPage("report")) return;
        OpenPage("report", "Báo cáo", Wpf.Ui.Controls.SymbolRegular.DataBarVertical24, new ReportPage(_settings.RoomId, BuildReport));
    }

    private QLPM.Reports.ReportData BuildReport(ReportOptions o) => new(
        _settings.RoomId, _settings.TeacherName, DateTimeOffset.Now, o.From, o.To,
        o.Machines ? _rows.Select(r => new QLPM.Reports.MachineReportRow(r.MachineName, r.Status, r.UserName, r.StudentName, r.RemoteAddress,
            r.MacText, r.AgentVersion, r.LastSeen)).ToList() : null,
        o.Inventory ? _inventory?.All : null,
        o.Repairs ? _repairs?.All : null,
        o.Students ? _studentList?.All : null,
        o.Assignments ? _assignments.All : null,
        o.Quizzes ? _quizzes.All : null,
        o.Audit ? AuditLog.ReadAll(_audit.FilePath) : null);

    private void Forget_Click(object sender, RoutedEventArgs e)
    {
        var rows = SelectedRows().Where(r => !r.Online).ToList();
        if (rows.Count == 0 || _roster is null) return;
        if (!FluentMessageBox.Confirm(this, "Xóa máy", $"Xóa {rows.Count} máy khỏi danh sách phòng?\n\nMáy sẽ hiện lại khi kết nối.", "Xóa",
                FluentMessageBox.Kind.Danger)) return;
        foreach (var r in rows)
        {
            _roster.Remove(r.MachineName);
            _rows.Remove(r);
            _rowsByMachine.Remove(r.MachineName);
        }
        UpdateCommandButtons();
    }

    // ───────────── Xuất cấu hình ─────────────

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_identity is null) return;
        string room = _settings.RoomId;

        var dialog = new SaveFileDialog { FileName = "student.json", Filter = "JSON (*.json)|*.json", Title = "Xuất cấu hình máy học sinh" };
        if (dialog.ShowDialog(this) != true) return;
        _settings.RoomId = room;
        ExportStudentConfig(dialog.FileName);
    }

    private void ExportStudentConfig(string path)
    {
        var config = new StudentConfig
        {
            RoomId = _settings.RoomId,
            TeacherFingerprint = _identity!.Fingerprint,
            TeacherHost = "",
            TeacherPort = _settings.TlsPort,
            DiscoveryPort = _settings.DiscoveryPort,
            // Máy HS ở Wi-Fi/VLAN khác không nhận được broadcast: cho nó IP hiện tại của máy này để hỏi thẳng.
            TeacherHints = QLPM.Core.Discovery.DiscoveryPlan.LocalTeacherHints() is { Count: > 0 } hints ? hints : null,
            DiscoveryNetworks = _settings.DiscoveryNetworks is { Count: > 0 } nets ? [.. nets] : null,
        };
        if (config.Validate() is { Count: > 0 } errors)
        {
            _logger.LogWarning("Cấu hình dò GV trong teacher.json có lỗi, bỏ qua dải mạng: {Errors}", string.Join(" ", errors));
            config.DiscoveryNetworks = null;
        }
        config.Save(path);
        _audit.Append("config.exported", new { room = config.RoomId, path });
        _logger.LogInformation("Đã xuất {Path}. Chép file này kèm bộ cài sang máy HS rồi chạy tools\\install-student.ps1.", path);
    }

    /// <summary>Nút Bắt đầu/Dừng và chấm trạng thái theo việc Console có đang mở cổng hay không.</summary>
    private void SetServerState(bool running)
    {
        string dot = running ? "SystemFillColorSuccessBrush" : "SystemFillColorNeutralBrush";
        SettingsDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, dot);
        RoomInfoText.Text = running ? $"Đang mở phòng {_settings.RoomId}" : "Chưa mở phòng";
        RoomTitle.Text = running ? $"Phòng máy · {_settings.RoomId}" : "Phòng máy";
    }

    private bool _themeReady;
    private bool _watchingTheme;
    private bool _accentHooked;

    /// <summary>Áp giao diện "light", "dark" hoặc "system" (theo Windows, tự đổi khi Windows đổi).</summary>
    /// <summary>
    /// Giao diện sáng: chữ trên nút màu nhấn (Primary) luôn trắng cho dễ đọc. Giao diện tối giữ mặc định của Fluent
    /// (màu nhấn sáng, chữ tối). Gọi lại mỗi khi theme đổi, kể cả khi Windows tự đổi.
    /// </summary>
    private static void FixAccentText(Wpf.Ui.Appearance.ApplicationTheme theme)
    {
        QLPM.Console.Common.TableTheme.Apply(theme);
        QLPM.Console.Common.AccentTheme.Apply(theme);
        var resources = Application.Current.Resources;
        foreach (var key in new[] { "AccentButtonForeground", "AccentButtonForegroundPointerOver", "AccentButtonForegroundPressed", "TextOnAccentFillColorPrimaryBrush",
                                   "ToggleButtonForegroundChecked", "ToggleButtonForegroundCheckedPointerOver", "ToggleButtonForegroundCheckedPressed" })
        {
            if (theme == Wpf.Ui.Appearance.ApplicationTheme.Light) resources[key] = System.Windows.Media.Brushes.White;
            else resources.Remove(key);
        }
    }

    private void ApplyTheme(string theme)
    {
        if (!_accentHooked)
        {
            Wpf.Ui.Appearance.ApplicationThemeManager.Changed += (t, _) => FixAccentText(t);
            _accentHooked = true;
        }
        if (_watchingTheme) { Wpf.Ui.Appearance.SystemThemeWatcher.UnWatch(this); _watchingTheme = false; }
        switch (theme)
        {
            case "dark":
                Wpf.Ui.Appearance.ApplicationThemeManager.Apply(Wpf.Ui.Appearance.ApplicationTheme.Dark, Wpf.Ui.Controls.WindowBackdropType.Mica, updateAccent: false);
                break;
            case "light":
                Wpf.Ui.Appearance.ApplicationThemeManager.Apply(Wpf.Ui.Appearance.ApplicationTheme.Light, Wpf.Ui.Controls.WindowBackdropType.Mica, updateAccent: false);
                break;
            default:
                Wpf.Ui.Appearance.ApplicationThemeManager.ApplySystemTheme(updateAccent: false);
                if (IsLoaded) WatchSystemTheme();
                else Loaded += (_, _) => { if (ThemeSystem.IsChecked == true && !_watchingTheme) WatchSystemTheme(); };
                break;
        }
        FixAccentText(Wpf.Ui.Appearance.ApplicationThemeManager.GetAppTheme());
    }

    private void WatchSystemTheme()
    {
        Wpf.Ui.Appearance.SystemThemeWatcher.Watch(this, Wpf.Ui.Controls.WindowBackdropType.Mica, updateAccents: false);
        _watchingTheme = true;
    }

    private void Theme_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string theme }) return;
        ApplyTheme(theme);
        if (!_themeReady) return;
        _settings.Theme = theme;
        _settings.Save(TeacherSettings.DefaultPath);
    }

    /// <summary>Số liệu buổi chiếu (khung/s, Mbps) ở dòng trạng thái dưới lưới máy, cập nhật mỗi giây.</summary>
    private void UpdatePresentStats()
    {
        if (_presentation is not { } p) { PresentStatsText.Text = ""; return; }
        var (fps, mbps) = p.SampleStats();
        PresentStatsText.Text = $"Đang chiếu {p.RelaySource ?? "màn hình GV"} · {p.ViewerCount} máy · {p.Options.Preset.Name} · {fps:0.#} khung/s · {mbps:0} Mbps" +
                                $" (giới hạn {Bandwidth.FormatBps(p.Options.BudgetBps)})";
    }

    /// <summary>Đưa lựa chọn chất lượng đang lưu lên trang Cài đặt.</summary>
    private void SyncQualitySettings()
    {
        QualityChoices.Build(PresentQualityGrid, "PresentQuality", StreamPresets.Present, _settings.PresentQuality, key =>
        {
            if (key == _settings.PresentQuality) return;
            _settings.PresentQuality = key;
            _settings.Save(TeacherSettings.DefaultPath);
            PresentQualityHint.Text = QualityChoices.PresentEstimate(PresentPreset, _rows.Count(r => r.Online), Bandwidth.DetectLinkSpeedBps());
        });
        PresentQualityHint.Text = QualityChoices.PresentEstimate(PresentPreset, _rows.Count(r => r.Online), Bandwidth.DetectLinkSpeedBps());
        QualityChoices.Build(ControlQualityGrid, "ControlQuality", StreamPresets.Control, _settings.ControlQuality, key => ControlQuality = key);
    }

    private void RequireAuth_Changed(object sender, RoutedEventArgs e)
    {
        if (_settings is null || !_themeReady) return;
        _settings.RequireMachineAuth = RequireAuthCheck.IsChecked == true;
        _settings.Save(TeacherSettings.DefaultPath);
        _audit.Append("settings.require-machine-auth", new { value = _settings.RequireMachineAuth });
        if (_server is not null)
            foreach (var info in _server.Students)
                if (_rowsByMachine.TryGetValue(info.MachineName, out var row)) row.Trust = TrustOf(info);
        UpdateCommandButtons();
        RefreshFilter();
    }

    private void PresentLock_Changed(object sender, RoutedEventArgs e)
    {
        if (_settings is null || !_themeReady) return; // đang nạp giao diện / thiết lập
        _settings.PresentLockInput = PresentLockCheck.IsChecked == true;
        _settings.Save(TeacherSettings.DefaultPath);
    }

    /// <summary>
    /// Chuột phải trên lưới màn hình hoặc danh sách: menu gồm đúng các nút trên thanh công cụ (cùng icon, tên, trạng thái bật/tắt).
    /// ListBox/DataGrid tự chọn máy dưới chuột trước khi menu mở.
    /// </summary>
    private void Machines_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { ContextMenu: { } menu }) return;
        if (IsUnder<System.Windows.Controls.Primitives.TextBoxBase>(e.OriginalSource)) return; // menu Cắt/Chép/Dán của ô nhập
        if (sender == RoomMap && RoomMap.IsEditing)
        {
            // Đang chỉnh sơ đồ: menu xoay / nhân bản / xóa thay cho menu lệnh
            if (!RoomMap.FillEditMenu(menu, e.OriginalSource)) e.Handled = true;
            return;
        }
        // Menu chỉ hiện khi bấm phải đúng vào một máy. Máy đó chưa nằm trong nhóm đang chọn thì chọn riêng máy đó;
        // đang nằm trong nhóm đang chọn thì giữ cả nhóm. Mở bằng bàn phím (phím Menu) thì dùng các máy đang chọn.
        bool keyboard = e.CursorLeft < 0 && e.CursorTop < 0;
        var target = MachineAt(e.OriginalSource);
        if (target is null && !(keyboard && SelectedRows().Count > 0))
        {
            e.Handled = true;
            return;
        }
        if (target is not null && !SelectedRows().Contains(target))
        {
            if (sender == TileList) { TileList.UnselectAll(); TileList.SelectedItem = target; }
            else if (sender == RoomMap) RoomMap.SelectOnly(target);
            else { StudentGrid.UnselectAll(); StudentGrid.SelectedItem = target; }
        }
        UpdateCommandButtons();
        menu.Items.Clear();
        foreach (UIElement child in ToolBarPanel.Children)
        {
            if (child is Border)
            {
                if (menu.Items.Count > 0 && menu.Items[^1] is not Separator) menu.Items.Add(new Separator());
                continue;
            }
            if (child is not ButtonBase { Visibility: Visibility.Visible, Content: StackPanel panel } button || panel.Children.Count < 2) continue;
            if (panel.Children[0] is not Border { Child: Wpf.Ui.Controls.SymbolIcon icon } || panel.Children[1] is not TextBlock label) continue;
            var item = new MenuItem
            {
                Header = label.Text.Replace(" ▾", ""),
                IsEnabled = button.IsEnabled,
                ToolTip = button.ToolTip,
                Icon = new Wpf.Ui.Controls.SymbolIcon(icon.Symbol) { Filled = true, FontSize = 20, Foreground = icon.Foreground },
            };
            if (button == PowerButton)
            {
                foreach (var sub in PowerButton.ContextMenu.Items)
                {
                    if (sub is not MenuItem source) { item.Items.Add(new Separator()); continue; }
                    var copy = new MenuItem { Header = source.Header, Tag = source.Tag };
                    copy.Click += PowerItem_Click;
                    item.Items.Add(copy);
                }
            }
            else
            {
                item.Click += (_, _) =>
                {
                    if (button is System.Windows.Controls.Primitives.ToggleButton toggle) toggle.IsChecked = toggle.IsChecked != true;
                    else button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
                };
            }
            menu.Items.Add(item);
        }
        if (menu.Items.Count > 0 && menu.Items[^1] is Separator) menu.Items.RemoveAt(menu.Items.Count - 1);
        if (_repairs is not null)
        {
            menu.Items.Add(new Separator());
            var machines = SelectedRows().Select(r => r.MachineName).ToList();
            var repair = new MenuItem
            {
                Header = "Ghi sổ sửa chữa…",
                Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Wrench24) { Filled = true, FontSize = 20, Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xEA, 0x58, 0x0C)) },
            };
            repair.Click += (_, _) => OpenRepairs(machines);
            menu.Items.Add(repair);
            var check = new MenuItem
            {
                Header = "Kiểm tra phần cứng / mạng",
                IsEnabled = _server is not null && SelectedRows().Any(r => r.Online),
                Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.DesktopPulse24) { Filled = true, FontSize = 20, Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x02, 0x84, 0xC7)) },
            };
            check.Click += async (_, _) => { OpenDevices(); await CheckInventoryAsync(machines); };
            menu.Items.Add(check);
        }
        if (menu.Items.Count == 0) e.Handled = true;
    }

    private void CopyFingerprint_Click(object sender, RoutedEventArgs e)
    {
        if (_identity is not null) Clipboard.SetText(_identity.Fingerprint);
    }

    private void AppendLog(LogEntry entry)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _log.Add(entry);
            while (_log.Count > MaxLog) _log.RemoveAt(0);
            if (MainTabs.SelectedItem == LogTab)
            {
                if (MatchesLogFilter(entry)) LogGrid.ScrollIntoView(entry);
                UpdateLogCount();
            }
            else if (entry.Level >= LogLevel.Warning)
            {
                _unseenWarnings++;
                UpdateLogBadge();
            }
        });
    }

    // ───────────── Trang Nhật ký hoạt động: lọc theo thời gian, mức, từ khóa ─────────────

    private readonly System.ComponentModel.ICollectionView _logView;
    private DateTimeOffset? _logFrom, _logTo;
    private bool _logWarnOnly;
    private string _logSearch = "";
    private int _unseenWarnings;

    private bool MatchesLogFilter(LogEntry l)
    {
        if (_logWarnOnly && l.Level < LogLevel.Warning) return false;
        if (_logFrom is { } from && l.Time < from) return false;
        if (_logTo is { } to && l.Time > to) return false;
        return _logSearch.Length == 0 || l.Text.Contains(_logSearch, StringComparison.CurrentCultureIgnoreCase);
    }

    private void LogFilter_Changed(object sender, RoutedEventArgs e) => ApplyLogFilter();

    private void ApplyLogFilter()
    {
        // các ô lọc phát sự kiện ngay trong InitializeComponent, lúc chưa đủ control
        if (_logView is null || LogRangeBox is null || LogLevelBox is null || LogSearchBox is null || LogCustomPanel is null
            || LogFromDate is null || LogToDate is null || LogFromTime is null || LogToTime is null || LogCountText is null) return;
        string range = (LogRangeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "all";
        LogCustomPanel.Visibility = range == "custom" ? Visibility.Visible : Visibility.Collapsed;
        if (range == "custom" && LogFromDate.SelectedDate is null && LogToDate.SelectedDate is null)
        {
            LogFromDate.SelectedDate = DateTime.Today; // gọi lại hàm này
            LogToDate.SelectedDate = DateTime.Today;
            return;
        }
        var now = DateTimeOffset.Now;
        (_logFrom, _logTo) = range switch
        {
            "15m" => ((DateTimeOffset?)now.AddMinutes(-15), (DateTimeOffset?)null),
            "1h" => (now.AddHours(-1), null),
            "today" => (new DateTimeOffset(DateTime.Today), null),
            "7d" => (new DateTimeOffset(DateTime.Today.AddDays(-6)), null),
            "custom" => (CustomTime(LogFromDate, LogFromTime, end: false), CustomTime(LogToDate, LogToTime, end: true)),
            _ => (null, null),
        };
        _logWarnOnly = (LogLevelBox.SelectedItem as ComboBoxItem)?.Tag as string == "warn";
        _logSearch = LogSearchBox.Text.Trim();
        _logView.Refresh();
        UpdateLogCount();
    }

    /// <summary>Ngày chọn + giờ:phút gõ tay; giờ sai thì lấy đầu ngày (Từ) hoặc cuối ngày (Đến).</summary>
    private static DateTimeOffset? CustomTime(DatePicker date, TextBox time, bool end)
    {
        if (date.SelectedDate is not { } day) return null;
        var t = TimeSpan.TryParseExact(time.Text.Trim(), [@"h\:mm", @"hh\:mm"], CultureInfo.InvariantCulture, out var ts) && ts < TimeSpan.FromDays(1)
            ? ts : end ? new TimeSpan(23, 59, 0) : TimeSpan.Zero;
        var at = day.Date + t;
        return new DateTimeOffset(end ? at.AddSeconds(59.999) : at);
    }

    private void UpdateLogCount()
    {
        int shown = _logView.Cast<object>().Count();
        LogCountText.Text = shown == _log.Count ? $"{_log.Count} dòng" : $"Đang hiện {shown} / {_log.Count} dòng";
    }

    private void UpdateLogBadge()
    {
        LogBadge.Visibility = _unseenWarnings > 0 ? Visibility.Visible : Visibility.Collapsed;
        LogBadgeText.Text = _unseenWarnings > 99 ? "99+" : _unseenWarnings.ToString();
        LogBadge.ToolTip = $"{_unseenWarnings} cảnh báo mới";
    }

    private void LogCopy_Click(object sender, RoutedEventArgs e)
    {
        var lines = _logView.Cast<LogEntry>().Select(l => $"{l.Time.ToLocalTime():dd/MM/yyyy HH:mm:ss}  {l.LevelText,-9}  {l.Text}");
        Clipboard.SetText(string.Join(Environment.NewLine, lines));
    }

    private void LogFolder_Click(object sender, RoutedEventArgs e)
    {
        string dir = Path.GetDirectoryName(LogPath)!;
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }

    private bool _exitConfirmed;

    private async void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        // Hỏi trước khi thoát (Windows đang tắt/đăng xuất thì không hỏi). e.Cancel phải đặt trước lệnh await đầu tiên.
        if (!_exitConfirmed)
        {
            int online = _rows.Count(r => r.Online);
            string detail = _server is null ? "Phòng máy chưa mở."
                : online > 0 ? $"Phòng {_settings.RoomId} sẽ đóng, {online} máy học sinh đang kết nối sẽ mất kết nối (ca thi, chiếu màn hình, điều khiển đang chạy đều dừng)."
                : $"Phòng {_settings.RoomId} sẽ đóng.";
            if (!FluentMessageBox.Confirm(this, "Thoát QLPM", "Thoát QLPM Giáo viên?\n\n" + detail, "Thoát", FluentMessageBox.Kind.Danger,
                    image: MessageBoxImage.Warning))
            {
                e.Cancel = true;
                return;
            }
            _exitConfirmed = true;
        }
        _ticker.Stop();
        _quizFlush.Stop();
        _quizzes.Flush();
        if (_server is not null)
        {
            await StopPresentationAsync();
            var server = _server;
            _server = null;
            await server.DisposeAsync();
        }
        _identity?.Dispose();
        _loggerFactory.Dispose();
    }
}
