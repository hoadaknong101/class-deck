using QLPM.Core.Agent;
using QLPM.Core.Protocol;

namespace QLPM.Agent;

/// <summary>
/// Icon khay hệ thống của học sinh: trạng thái kết nối, nút giơ tay, chỉ báo "GV đang xem màn hình",
/// cửa sổ tin nhắn. Không có mục "Thoát": học sinh không tắt Agent từ đây.
/// </summary>
internal sealed class AgentTray : ApplicationContext
{
    private readonly AgentClient _client;
    private readonly string _room;
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _handItem;
    private readonly MonitoringBanner _banner = new();
    private readonly BlankScreen _blank = new();
    private readonly BlankScreen _presentation = new();
    private int _framePending; // 1 = đã có khung đang chờ vẽ: bỏ khung mới để không dồn ứ
    private readonly MonitoringBanner _controlBanner = new("🖱  Giáo viên đang điều khiển máy của bạn", Color.FromArgb(200, 110, 0), topCenter: true);
    private readonly Control _ui = new();
    private readonly StudentHomeWindow _home;

    public AgentTray(AgentClient client, string room)
    {
        _client = client;
        _room = room;
        _ui.CreateControl(); // để Invoke về luồng UI
        _blank.KeepAbove = _banner; // chỉ báo "GV đang xem" vẫn hiện trên lớp khóa

        _home = new StudentHomeWindow(client, room, OpenSubmit);
        _statusItem = new ToolStripMenuItem("Đang tìm giáo viên…") { Enabled = false };
        _handItem = new ToolStripMenuItem("✋ Giơ tay", null, async (_, _) => await _client.SetHandRaisedAsync(!_client.HandRaised));
        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem("🏠 Mở QLPM", null, (_, _) => _home.ShowHome()) { Font = new Font(menu.Font, FontStyle.Bold) });
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_handItem);
        menu.Items.Add(new ToolStripMenuItem("📤 Nộp bài…", null, (_, _) => OpenSubmit(null)));
        menu.Items.Add(new ToolStripMenuItem("📂 Thư mục bài tập", null, (_, _) =>
            FolderOpener.Open(_client.Assignments.FirstOrDefault()?.Folder ?? "")));

        _icon = new NotifyIcon
        {
            Icon = AppIcon.Tray(),
            Text = "QLPM — phòng " + room,
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => _home.ShowHome();

        client.StateChanged += s => OnUi(() => { UpdateStatus(s); _home.UpdateState(s); });
        client.HandChanged += raised => OnUi(() => { UpdateHand(raised); _home.UpdateHand(raised); });
        client.MonitoringChanged += on => OnUi(() => { UpdateMonitoring(on); _home.UpdateMonitoring(on); });
        client.MessageReceived += m => OnUi(() =>
        {
            _home.AddMessage(m);
            WpfHost.Show(NoticeWindow.ForMessage(m));
        });
        client.BlankChanged += args => OnUi(() =>
        {
            if (args is null) _blank.Hide();
            else _blank.Show("🔒\n" + args.DisplayText);
        });
        client.PresentationChanged += args => OnUi(() =>
        {
            if (args is null) _presentation.Hide();
            else _presentation.Show("Đang chờ hình từ máy giáo viên…", args.LockInput);
        });
        client.PresentationFrame += OnPresentationFrame;
        client.ControlChanged += args => OnUi(() =>
        {
            if (args is null) { _controlBanner.Hide(); return; }
            string text = args.Projected ? "📽  Màn hình của bạn đang được chiếu cho cả lớp"
                : args.ViewOnly ? "🔍  Giáo viên đang xem chi tiết màn hình của bạn"
                : "🖱  Giáo viên đang điều khiển máy của bạn";
            if (args.Projected && !args.ViewOnly) text += " · GV đang điều khiển";
            _controlBanner.ShowBanner(text);
            _icon.ShowBalloonTip(5000, "QLPM", args.Projected ? "Màn hình của bạn đang được chiếu cho cả lớp xem."
                : args.ViewOnly ? "Giáo viên đang xem chi tiết màn hình của bạn." : "Giáo viên đang điều khiển chuột và bàn phím máy của bạn.", ToolTipIcon.Info);
        });
        client.AssignmentReceived += a => OnUi(() =>
        {
            _home.RefreshAssignments();
            WpfHost.Show(NoticeWindow.ForAssignment(a, OpenSubmit));
        });
        client.QuizStarted += q => OnUi(() =>
        {
            WpfHost.Show(new QuizWindow(_client, q));
        });
        client.LessonOpened += l => OnUi(() =>
        {
            foreach (var old in _lessons.Where(f => f.LessonId == l.Args.Id).ToList()) old.Close();
            var form = new LessonForm(_client, l);
            _lessons.Add(form);
            form.FormClosed += (_, _) => _lessons.Remove(form);
            form.Show();
            NativeShow.Force(form, NativeShow.SW_SHOW);
        });
        client.LessonClosed += id => OnUi(() =>
        {
            foreach (var f in _lessons.Where(f => f.LessonId == id).ToList()) f.Close();
        });
        client.SubmitCompleted += o => OnUi(() =>
        {
            _home.OnSubmitted(o);
            if (!o.Collected) return; // tự nộp: kết quả đã hiện trong cửa sổ nộp bài
            if (o.Ok) _icon.ShowBalloonTip(10000, "Giáo viên đã thu bài", $"Bài \"{o.Assignment.Args.Title}\" đã được thu. Mã kiểm tra: {o.Receipt}", ToolTipIcon.Info);
            else _icon.ShowBalloonTip(10000, "Thu bài lỗi", SubmitErrors.Text(o.Error, o.Assignment.Args.MaxSubmitMB), ToolTipIcon.Warning);
        });
        client.FilesReceived += f => OnUi(() => WpfHost.Show(NoticeWindow.ForFiles(f)));
        client.SpotlightReceived += a => OnUi(() => WpfHost.Show(NoticeWindow.ForSpotlight(a)));
        client.RoomMoved += room => OnUi(() =>
        {
            _icon.ShowBalloonTip(3000, "QLPM", $"Máy đã được chuyển sang phòng {room}. Đang khởi động lại…", ToolTipIcon.Info);
            RestartRequested = true;
            ExitThread();
        });
        UpdateStatus(client.State);
    }

    /// <summary>Đổi phòng xong: Program chạy lại Agent sau khi thoát (đọc lại student.json).</summary>
    public bool RestartRequested { get; private set; }

    private SubmitWindow? _submitWindow;
    private readonly List<LessonForm> _lessons = [];

    private void OpenSubmit(ReceivedAssignment? assignment)
    {
        if (_submitWindow is not null) { WpfHost.Show(_submitWindow); return; }
        _submitWindow = new SubmitWindow(_client, assignment);
        _submitWindow.Closed += (_, _) => _submitWindow = null;
        WpfHost.Show(_submitWindow);
    }

    private void OnPresentationFrame(QLPM.Core.Protocol.ThumbnailMessage frame)
    {
        if (frame.Jpeg is not { Length: > 0 } || Interlocked.Exchange(ref _framePending, 1) == 1) return;
        Image image;
        try
        {
            image = Image.FromStream(new MemoryStream(Convert.FromBase64String(frame.Jpeg)));
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or System.Runtime.InteropServices.ExternalException)
        {
            Volatile.Write(ref _framePending, 0);
            return;
        }
        OnUi(() =>
        {
            Volatile.Write(ref _framePending, 0);
            if (_presentation.Active) _presentation.SetImage(image);
            else image.Dispose();
        });
    }

    private void UpdateStatus(AgentState state)
    {
        _statusItem.Text = state switch
        {
            AgentState.Connected => $"Đã kết nối giáo viên (phòng {_room})",
            AgentState.Connecting => "Đang kết nối…",
            AgentState.Searching => "Đang tìm giáo viên…",
            _ => "Mất kết nối, đang thử lại…",
        };
        _icon.Text = Truncate("QLPM — " + _statusItem.Text, 63);
    }

    private void UpdateHand(bool raised)
    {
        _handItem.Text = raised ? "Hạ tay" : "✋ Giơ tay";
        if (raised) _icon.ShowBalloonTip(3000, "QLPM", "Đã giơ tay. Giáo viên sẽ thấy trên màn hình của họ.", ToolTipIcon.Info);
    }

    private void UpdateMonitoring(bool on)
    {
        if (on)
        {
            _banner.ShowBanner();
            _icon.ShowBalloonTip(5000, "QLPM", "Giáo viên có thể quan sát màn hình của bạn.", ToolTipIcon.Info);
        }
        else
        {
            _banner.Hide();
        }
    }

    private void OnUi(Action action)
    {
        if (_ui.IsDisposed) return;
        if (_ui.InvokeRequired) _ui.BeginInvoke(action);
        else action();
    }

    public void ExitThreadSafe() => OnUi(ExitThread);

#if DEBUG
    /// <summary>Chỉ bản Debug (--demo-ui): mở mọi cửa sổ học sinh với dữ liệu mẫu để xem giao diện mà không cần máy GV.</summary>
    public void DemoUi() => OnUi(() =>
    {
        var files = new List<QLPM.Core.Classroom.AssignmentFile> { new("t1", "de-bai.docx", 1000, ""), new("t2", "mau.xlsx", 1000, "") };
        var a = new ReceivedAssignment(new QLPM.Core.Classroom.AssignmentArgs("demo1", "Bài 07/12 00h59", "Làm bài 1, 2 trong file đề rồi nộp file Word.", files,
            DateTimeOffset.Now.AddMinutes(45)), Path.Combine(Path.GetTempPath(), "qlpm-demo"), DateTimeOffset.Now);
        _home.ShowHome();
        _home.AddMessage(new MessageArgs("Các em mở file đề trong thư mục Bài tập nhé.", "https://example.com"));
        WpfHost.Show(NoticeWindow.ForMessage(new MessageArgs("Các em mở file đề trong thư mục Bài tập nhé.", "https://example.com")));
        WpfHost.Show(NoticeWindow.ForAssignment(a, x => WpfHost.Show(new SubmitWindow(_client, x, [x]))));
        WpfHost.Show(new SubmitWindow(_client, a, [a]));
        var quiz = new QLPM.Core.Classroom.QuizStartArgs("q1", "Kiểm tra 07/12", [
            new("c1", "Thủ đô của Việt Nam là?", ["Huế", "Hà Nội", "Đà Nẵng"]),
            new("c2", "Chọn các số nguyên tố", ["2", "3", "4"], Multiple: true, Points: 2)], QLPM.Core.Classroom.QuizModes.Poll);
        WpfHost.Show(new QuizWindow(_client, new QuizSession(quiz, DateTimeOffset.UtcNow)));
        var pushArgs = new QLPM.Core.Classroom.FilePushArgs(files, "Tệp từ giáo viên", "Các em mở file mẫu rồi làm theo.");
        string desk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Tệp từ giáo viên");
        WpfHost.Show(NoticeWindow.ForFiles(new PushedFiles(pushArgs, desk, [Path.Combine(desk, "de-bai.docx"), Path.Combine(desk, "mau.xlsx")])));
        WpfHost.Show(NoticeWindow.ForSpotlight(new QLPM.Core.Classroom.SpotlightArgs("Em hãy trả lời câu 2 nhé.")));
    });
#endif

    /// <summary>Mở cửa sổ chính của học sinh (tham số --show, hoặc nhấp đúp icon khay).</summary>
    public void ShowHome() => OnUi(_home.ShowHome);

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _icon.Visible = false;
            _icon.Dispose();
            _banner.Dispose();
            _blank.Dispose();
            _presentation.Dispose();
            _controlBanner.Dispose();
            _home.CloseForReal();
            _ui.Dispose();
        }
        base.Dispose(disposing);
    }
}
