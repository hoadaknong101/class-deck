using QLPM.Core.Agent;
using Microsoft.Extensions.Logging;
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
    private readonly ToolStripMenuItem _returnItem;
    private readonly MonitoringBanner _banner = new();
    private readonly BlankScreen _blank = new();
    private readonly BlankScreen _presentation = new();
    private int _framePending; // 1 = đã có khung đang chờ vẽ: bỏ khung mới để không dồn ứ
    private readonly MonitoringBanner _controlBanner = new("🖱  Giáo viên đang điều khiển máy của bạn", Color.FromArgb(200, 110, 0), topCenter: true);
    private readonly Control _ui = new();
    private readonly StudentHomeWindow _home;
    /// <summary>Phòng chờ ca thi đang mở, theo mã bài.</summary>
    private readonly Dictionary<string, QuizLobbyWindow> _lobbies = new(StringComparer.Ordinal);
    private readonly ILogger _log;
    private ExamLockdownHost? _exam;

    public AgentTray(AgentClient client, string room, ILogger? log = null)
    {
        _log = log ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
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
        _returnItem = new ToolStripMenuItem("Xem kết quả bài…", null, (_, _) => ShowReturnPick()) { Visible = false };
        menu.Items.Add(_returnItem);
        menu.Items.Add(new ToolStripMenuItem("📂 Thư mục bài tập", null, (_, _) =>
            FolderOpener.Open(_client.Assignments.FirstOrDefault()?.Folder ?? QLPM.Core.QlpmPaths.ClassFilesDir)));

        _icon = new NotifyIcon
        {
            Icon = AppIcon.Tray(),
            Text = "QLPM — phòng " + room,
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => _home.ShowHome();

        client.StateChanged += s => OnUi(() => { UpdateStatus(s); _home.UpdateState(s); if (s != AgentState.Connected) _returnPick?.OnDisconnected(); });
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
        client.PresentationPicture += OnPresentationPicture;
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
            WpfHost.Show(NoticeWindow.ForAssignment(a, client, OpenSubmit));
        });
        client.AssignmentUpdated += (before, after) => OnUi(() =>
        {
            _home.RefreshAssignments();
            _submitWindow?.OnAssignmentUpdated(after);
            string title = after.Args.Title;
            string? text = after.Closed && !before.Closed ? $"Bài \"{title}\" đã đóng nhận bài."
                : before.Args.Due != after.Args.Due ? after.Args.Due is { } due ? $"Bài \"{title}\": hạn nộp mới {StudentHomeWindow.DueText(due)}." : $"Bài \"{title}\": không còn hạn nộp."
                : before.Closed && !after.Closed ? $"Bài \"{title}\" nhận bài trở lại." : null;
            if (text is not null) _icon.ShowBalloonTip(8000, "QLPM", text, ToolTipIcon.Info);
        });
        // Kết quả bài đã chấm. Cửa sổ mới thay cửa sổ cũ: máy chỉ hiện kết quả của lần gửi cuối
        client.ResultReceived += r => OnUi(() => ShowResult(r));
        client.ReturnOpened += args => OnUi(() =>
        {
            _returnOffer = args;
            _returnItem.Visible = true;
            _returnPick?.Close();
            if (_result?.AssignmentId != args.AssignmentId) ShowReturnPick(); // đang xem kết quả bài này thì không che
        });
        client.ReturnStateChanged += state => OnUi(() =>
        {
            if (state.AssignmentId != _returnOffer?.AssignmentId) return;
            _returnState = state;
            _returnPick?.OnState(state);
            // GV gỡ tên khỏi máy này: đóng kết quả đang xem và quay về danh sách tên
            if (state.Error is null && state.Mine is not { Count: > 0 } && _result is { } open && open.AssignmentId == state.AssignmentId && _resultByName) open.Close();
        });
        client.ReturnClosed += id => OnUi(() =>
        {
            if (_returnOffer?.AssignmentId != id) return;
            (_returnOffer, _returnState) = (null, null);
            _returnItem.Visible = false;
            _returnPick?.Close();
        });
        // Ca thi: phòng chờ chọn tên. Đóng khi GV bắt đầu (cửa sổ làm bài hiện ngay sau) hoặc hủy / thu ca.
        client.QuizLobbyOpened += l => OnUi(() =>
        {
            if (_lobbies.TryGetValue(l.Args.Id, out var open)) { open.OnUpdated(); WpfHost.Show(open); return; }
            var window = new QuizLobbyWindow(_client, l);
            _lobbies[l.Args.Id] = window;
            window.Closed += (_, _) => _lobbies.Remove(l.Args.Id);
            WpfHost.Show(window);
        });
        client.QuizLobbyUpdated += l => OnUi(() => { if (_lobbies.TryGetValue(l.Args.Id, out var w)) w.OnUpdated(); });
        client.QuizLobbyClosed += id => OnUi(() => { if (_lobbies.TryGetValue(id, out var w)) w.CloseLobby(); });
        // điểm / bài chữa GV gửi: mỗi bài thi một cửa sổ, bản mới thay bản cũ
        client.QuizReviewReceived += r => OnUi(() =>
        {
            foreach (var old in System.Windows.Application.Current.Windows.OfType<QuizReviewWindow>().Where(w => w.QuizId == r.QuizId).ToList()) old.Close();
            WpfHost.Show(new QuizReviewWindow(r));
        });
        client.QuizStarted += q => OnUi(() =>
        {
            if (_lobbies.TryGetValue(q.Args.Id, out var lobby)) lobby.CloseLobby();
            var window = new QuizWindow(_client, q);
            WpfHost.Show(window);
            if (q.Args.Lockdown is null) return;
            // Thi nghiêm ngặt: khóa đến khi nộp bài / GV thu bài (cửa sổ thi tự đóng sau khi nộp).
            _exam?.Dispose();
            var exam = new ExamLockdownHost(_client, q, window, _log);
            _exam = exam;
            window.Closed += (_, _) => { exam.Dispose(); if (_exam == exam) _exam = null; };
            try { exam.Start(); }
            catch (Exception ex)
            {
                _log.LogError(ex, "Không bật được chế độ thi nghiêm ngặt.");
                _client.ReportExamEvent(new QLPM.Core.Classroom.ExamEventMessage(q.Args.Id, QLPM.Core.Classroom.ExamEventKinds.LockdownFailed,
                    ex.GetType().Name, 1, DateTimeOffset.UtcNow));
            }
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
        if (_submitWindow is not null)
        {
            if (assignment is not null) _submitWindow.SwitchTo(assignment);
            WpfHost.Show(_submitWindow);
            return;
        }
        _submitWindow = new SubmitWindow(_client, assignment);
        _submitWindow.Closed += (_, _) => _submitWindow = null;
        WpfHost.Show(_submitWindow);
    }

    // ───────────── Kết quả bài đã chấm ─────────────

    private ResultWindow? _result;
    private bool _resultByName;
    private ReturnPickWindow? _returnPick;
    private QLPM.Core.Classroom.ReturnOpenArgs? _returnOffer;
    private QLPM.Core.Classroom.ReturnStateMessage? _returnState;

    private void ShowResult(ReceivedResult r)
    {
        var old = _result;
        _result = null;
        old?.Close();
        bool byName = _resultByName = _returnOffer?.AssignmentId == r.Message.AssignmentId;
        var window = new ResultWindow(r);
        window.Refused += () => { if (byName) _client.PickReturn(r.Message.AssignmentId, []); };
        window.Closed += (_, _) =>
        {
            _client.ClearResults(r.Message.DeliveryId);
            if (_result != window) return; // đã có kết quả khác thay
            _result = null;
            if (_returnOffer?.AssignmentId == r.Message.AssignmentId) ShowReturnPick(); // em khác ngồi vào máy này thì chọn tiếp
        };
        _result = window;
        if (_returnPick is { } pick) { pick.Reset(); pick.Hide(); }
        WpfHost.Show(window);
    }

    private void ShowReturnPick()
    {
        if (_returnOffer is not { } offer) return;
        if (_returnPick is null)
        {
            var window = new ReturnPickWindow(offer, nos => _client.PickReturn(offer.AssignmentId, nos));
            window.Closed += (_, _) => { if (_returnPick == window) _returnPick = null; };
            _returnPick = window;
            if (_returnState is { } state) window.OnState(state with { Error = null });
        }
        WpfHost.Show(_returnPick);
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

    /// <summary>Ảnh H.264 đã giải nén (BGRA): dựng Bitmap rồi vẽ, cùng cơ chế bỏ khung khi UI chưa kịp.</summary>
    private void OnPresentationPicture(QLPM.Core.Media.H264Decoder.DecodedFrame frame)
    {
        if (frame.Width <= 0 || frame.Height <= 0 || frame.Bgra.Length < frame.Width * frame.Height * 4) return;
        if (Interlocked.Exchange(ref _framePending, 1) == 1) return;
        Bitmap bitmap;
        try
        {
            bitmap = new Bitmap(frame.Width, frame.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            var data = bitmap.LockBits(new Rectangle(0, 0, frame.Width, frame.Height), System.Drawing.Imaging.ImageLockMode.WriteOnly,
                System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            try
            {
                int row = frame.Width * 4;
                for (int y = 0; y < frame.Height; y++)
                    System.Runtime.InteropServices.Marshal.Copy(frame.Bgra, y * row, data.Scan0 + y * data.Stride, row);
            }
            finally { bitmap.UnlockBits(data); }
        }
        catch (Exception ex) when (ex is ArgumentException or System.Runtime.InteropServices.ExternalException)
        {
            Volatile.Write(ref _framePending, 0);
            return;
        }
        OnUi(() =>
        {
            Volatile.Write(ref _framePending, 0);
            if (_presentation.Active) _presentation.SetImage(bitmap);
            else bitmap.Dispose();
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
        _client.StudentName = "Nguyễn Văn An";
        var files = new List<QLPM.Core.Classroom.AssignmentFile> { new("t1", "De bai - Tinh tong day so.docx", 1000, ""), new("t2", "Mau trinh bay.pptx", 1000, "") };
        var a = new ReceivedAssignment(new QLPM.Core.Classroom.AssignmentArgs("demo1", "Bài 3 - Lập trình tính tổng dãy số",
            "Viết chương trình nhập n, tính tổng 1 + 2 + ... + n. Lưu bài làm vào thư mục bài tập rồi bấm Nộp bài.", files,
            DateTimeOffset.Now.AddMinutes(40), Roster: [new(1, "Trần Thị Bình"), new(2, "Nguyễn Văn An"), new(3, "Lê Hoàng Phúc")]), @"C:\QLPM\Bài tập\Bài 3",DateTimeOffset.Now.AddMinutes(-5));
        var old = new ReceivedAssignment(new QLPM.Core.Classroom.AssignmentArgs("demo0", "Bài 2 - Trang trình bày nhóm", "Làm slide giới thiệu trường.",
            [], DateTimeOffset.Now.AddDays(-2)), @"C:\QLPM\Bài tập\Bài 2",DateTimeOffset.Now.AddDays(-3));
        _home.ShowHome();
        _home.ShowDemo([a, old with { LastReceipt = "5CA8-E7FF-ED35" }]);
        var msg = new MessageArgs("Các em mở file đề trong thư mục Bài tập, làm xong nhớ bấm Nộp bài nhé.", "https://vi.wikipedia.org/wiki/Thuật_toán");
        _home.AddMessage(msg);
        WpfHost.Show(NoticeWindow.ForMessage(msg));
        WpfHost.Show(NoticeWindow.ForAssignment(a, _client, x => WpfHost.Show(new SubmitWindow(_client, x, [x]))));
        WpfHost.Show(new SubmitWindow(_client, a, [a]));
        var quiz = new QLPM.Core.Classroom.QuizStartArgs("q1", "Kiểm tra 15 phút - Tin học 10", [
            new("c1", "Thủ đô của Việt Nam là?", ["Huế", "Hà Nội", "Đà Nẵng"]),
            new("c2", "Kết quả của 2 + 3 là bao nhiêu?", ["4", "6", "5", "23"]),
            new("c3", "Chọn các hệ điều hành", ["Windows", "Linux", "Excel"], Multiple: true, Points: 2)], QLPM.Core.Classroom.QuizModes.Exam, 15);
        WpfHost.Show(new QuizWindow(_client, new QuizSession(quiz, DateTimeOffset.UtcNow.AddMinutes(-3))));
        ShowResult(new ReceivedResult(new QLPM.Core.Classroom.AssignmentResultMessage("d1", "demo0", "Bài 2 - Trang trình bày nhóm", "10A1", [
            new(["Nguyễn Văn An", "Trần Thị Bình"], 8.5m, "Bố cục rõ, chữ hơi nhỏ. Lần sau các em ghi nguồn ảnh nhé.", [new("t3", "Slide đã chữa.pptx", 1000, "")])]),
            [[@"C:\QLPM\Slide đã chữa.pptx"]]));
        WpfHost.Show(new ReturnPickWindow(new QLPM.Core.Classroom.ReturnOpenArgs("demo0", "Bài 2 - Trang trình bày nhóm", "10A1",
            [new(1, "Trần Thị Bình"), new(2, "Nguyễn Văn An"), new(3, "Lê Hoàng Phúc")]), _ => true));
        var pushArgs = new QLPM.Core.Classroom.FilePushArgs(files, "Buổi học", "Các em mở file mẫu rồi làm theo.");
        string desk = @"C:\QLPM\Tệp từ giáo viên\Buổi học";
        WpfHost.Show(NoticeWindow.ForFiles(new PushedFiles(pushArgs, desk, [Path.Combine(desk, files[0].Name), Path.Combine(desk, files[1].Name)])));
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
            _exam?.Dispose();
            _controlBanner.Dispose();
            _home.CloseForReal();
            _ui.Dispose();
        }
        base.Dispose(disposing);
    }
}
