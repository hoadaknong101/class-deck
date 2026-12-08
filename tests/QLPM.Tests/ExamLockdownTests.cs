using QLPM.Core.Agent;
using QLPM.Core.Classroom;
using QLPM.Core.Protocol;

namespace QLPM.Tests;

/// <summary>Máy HS giả cho ExamGuard: danh sách tiến trình, cửa sổ trên cùng, môi trường.</summary>
internal sealed class FakeExamPlatform : IExamPlatform
{
    public List<ExamProcess> Running { get; } = [];
    public HashSet<string> Elevated { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Closed { get; } = [];
    public string? Foreground { get; set; }
    public int Refocused { get; private set; }
    public int ClipboardCleared { get; private set; }
    public ExamEnvironment Env { get; set; } = new(null, false, 1, true);

    public IReadOnlyList<ExamProcess> Processes() => [.. Running];

    public bool TryClose(ExamProcess process)
    {
        if (Elevated.Contains(process.Name)) return false;
        Running.Remove(process);
        Closed.Add(process.Name);
        return true;
    }

    public string? ForegroundOutsider() => Foreground;
    public void Refocus() { Refocused++; Foreground = null; }
    public void ClearClipboard() => ClipboardCleared++;
    public ExamEnvironment Environment() => Env;
    public bool Secure { get; set; }
    public bool OnSecureDesktop() => Secure;
}

public class ExamLockdownTests
{
    private readonly FakeExamPlatform _platform = new();
    private readonly List<ExamEventMessage> _events = [];
    private readonly FakeTime _time = new(DateTimeOffset.Parse("2026-12-08T08:00:00Z"));

    private ExamGuard Guard(ExamLockdown? lockdown = null) =>
        new("quiz1", lockdown ?? new ExamLockdown(), _platform, _events.Add, Log.Null, _time) { RepeatWindow = TimeSpan.FromSeconds(15) };

    private IEnumerable<ExamEventMessage> Of(string kind) => _events.Where(e => e.Kind == kind);

    [Fact]
    public void Closes_Blocked_Apps_But_Never_Windows_Or_Allowed_Ones()
    {
        _platform.Running.AddRange([new(10, "chrome"), new(11, "explorer"), new(12, "Zalo"), new(13, "notepad"), new(14, "msedge")]);
        var guard = Guard(new ExamLockdown(AllowedApps: ["msedge.exe"], ExtraBlockedApps: ["Notepad.EXE"]));
        guard.Start(keysBlocked: true, screensCovered: 0);
        Assert.Equal(["chrome", "Zalo", "notepad"], _platform.Closed);
        Assert.Contains(_platform.Running, p => p.Name == "explorer");
        Assert.Contains(_platform.Running, p => p.Name == "msedge"); // GV cho phép
        Assert.Equal(3, Of(ExamEventKinds.AppClosed).Count());
        Assert.Equal(1, _platform.ClipboardCleared);
        Assert.Single(Of(ExamEventKinds.LockdownOn));
    }

    [Fact]
    public void Reopened_App_Is_Closed_Again_And_Repeats_Are_Grouped()
    {
        var guard = Guard();
        guard.Start(true, 0);
        for (int i = 0; i < 5; i++)
        {
            _platform.Running.Add(new(100 + i, "chrome")); // HS mở lại liên tục
            guard.Tick();
            _time.Now += TimeSpan.FromSeconds(1);
        }
        Assert.Equal(5, _platform.Closed.Count);
        Assert.Single(Of(ExamEventKinds.AppClosed)); // lần đầu gửi ngay, các lần sau gộp
        _time.Now += TimeSpan.FromSeconds(15);
        guard.Tick();
        var grouped = Of(ExamEventKinds.AppClosed).ToList();
        Assert.Equal(2, grouped.Count);
        Assert.Equal(4, grouped[1].Count);
    }

    [Fact]
    public void Elevated_App_That_Cannot_Be_Closed_Is_Reported_Once()
    {
        _platform.Running.Add(new(7, "taskmgr"));
        _platform.Elevated.Add("taskmgr");
        var guard = Guard();
        guard.Start(true, 0);
        for (int i = 0; i < 10; i++) { guard.Tick(); _time.Now += TimeSpan.FromSeconds(20); }
        Assert.Single(Of(ExamEventKinds.AppNotClosed));
        Assert.Empty(_platform.Closed);
    }

    [Fact]
    public void Leaving_The_Exam_Window_Is_Reported_And_Pulled_Back()
    {
        var guard = Guard();
        _platform.Foreground = "explorer"; // cửa sổ thi chưa kịp lên trên cùng lúc mở: không tính vi phạm
        guard.Start(true, 0);
        Assert.Equal(1, _platform.Refocused);
        Assert.Empty(Of(ExamEventKinds.FocusLost));
        _time.Now += TimeSpan.FromSeconds(5);
        _platform.Foreground = "notepad";
        guard.Tick();
        Assert.Equal(2, _platform.Refocused);
        var ev = Assert.Single(Of(ExamEventKinds.FocusLost));
        Assert.Equal("notepad", ev.Detail);
        Assert.Equal("quiz1", ev.QuizId);
        Assert.True(ExamEventKinds.IsViolation(ev.Kind));
        Assert.Equal(2, _platform.ClipboardCleared); // xóa lúc vào thi và khi quay lại (chặn dán từ ngoài)
        Assert.Equal(1, guard.FocusLostCount);
    }

    [Fact]
    public void Key_Spam_Is_Grouped_And_Flushed_On_Stop()
    {
        var guard = Guard();
        guard.Start(true, 0);
        for (int i = 0; i < 30; i++) guard.KeyBlocked("Win");
        Assert.Single(Of(ExamEventKinds.KeyBlocked));
        guard.Stop();
        var keys = Of(ExamEventKinds.KeyBlocked).ToList();
        Assert.Equal(2, keys.Count);
        Assert.Equal(29, keys[1].Count);
        Assert.Equal(ExamEventKinds.LockdownOff, _events[^1].Kind);
        guard.Tick(); // đã dừng: không làm gì nữa
        guard.Stop();
        Assert.Single(Of(ExamEventKinds.LockdownOff));
    }

    [Fact]
    public void Start_Reports_Environment_Risks()
    {
        _platform.Env = new ExamEnvironment("VMware", RemoteSession: true, Screens: 2, HelperRunning: false);
        Guard().Start(keysBlocked: false, screensCovered: 1);
        Assert.Equal("VMware", Assert.Single(Of(ExamEventKinds.VirtualMachine)).Detail);
        Assert.Single(Of(ExamEventKinds.RemoteSession));
        Assert.Single(Of(ExamEventKinds.HelperMissing));
        Assert.Single(Of(ExamEventKinds.LockdownFailed));
        Assert.Contains("KHÔNG chặn được phím", Assert.Single(Of(ExamEventKinds.LockdownOn)).Detail);
        Assert.Contains("che 1/1 màn hình phụ", Assert.Single(Of(ExamEventKinds.LockdownOn)).Detail);
    }

    [Theory]
    [InlineData("VMware, Inc.", "VMware Virtual Platform", "VMware")]
    [InlineData("innotek GmbH", "VirtualBox", "VirtualBox")]
    [InlineData("Microsoft Corporation", "Virtual Machine", "Hyper-V")]
    [InlineData("QEMU", "Standard PC (Q35 + ICH9, 2009)", "QEMU")]
    [InlineData("Dell Inc.", "OptiPlex 7090", null)]
    [InlineData("Microsoft Corporation", "Surface Laptop 5", null)]
    [InlineData(null, null, null)]
    public void Detects_Virtual_Machines(string? manufacturer, string? model, string? expected) =>
        Assert.Equal(expected, ExamChecks.VirtualMachineName(manufacturer, model));

    [Fact]
    public void Lockdown_Validation()
    {
        var questions = new List<QuizQuestion> { new("q1", "?", ["a", "b"]) };
        Assert.Null(new QuizStartArgs("abcdef12", "Thi", questions, Lockdown: new ExamLockdown()).Validate());
        Assert.Equal("bad-lockdown", new QuizStartArgs("abcdef12", "Thi", questions, QuizModes.Poll, Lockdown: new ExamLockdown()).Validate());
        Assert.Equal("protected-app:explorer.exe", new ExamLockdown(ExtraBlockedApps: ["explorer.exe"]).Validate());
        Assert.Equal("protected-app:QLPM.Agent", new ExamLockdown(ExtraBlockedApps: ["QLPM.Agent"]).Validate());
        Assert.StartsWith("bad-app:", new ExamLockdown(ExtraBlockedApps: ["..\\evil"]).Validate());
        Assert.Empty(new ExamLockdown(CloseApps: false).BlockedApps());
        Assert.DoesNotContain("msedgewebview2", new ExamLockdown().BlockedApps());
    }

    [Fact]
    public void QuizBook_Records_Events_Only_For_Participants_And_Counts_Violations()
    {
        using var dir = new TempDir();
        var book = new QuizBook(dir.File("q"), _time);
        var args = new QuizStartArgs(StreamIds.New(), "Thi", [new("q1", "?", ["a", "b"])], Lockdown: new ExamLockdown());
        book.Start(args, [new QuizKeyQuestion(args.Questions[0], [0])], ["PC01", "PC02"]);

        Assert.NotNull(book.AddEvent("PC01", new ExamEventMessage(args.Id, ExamEventKinds.FocusLost, "chrome", 3, _time.Now)));
        Assert.NotNull(book.AddEvent("PC01", new ExamEventMessage(args.Id, ExamEventKinds.KeyBlocked, "Win", 9, _time.Now))); // không tính vi phạm
        Assert.Null(book.AddEvent("PC99", new ExamEventMessage(args.Id, ExamEventKinds.FocusLost, null, 1, _time.Now))); // không dự thi
        Assert.Null(book.AddEvent("PC01", new ExamEventMessage("other123", ExamEventKinds.FocusLost, null, 1, _time.Now)));
        Assert.Null(book.AddEvent("PC01", new ExamEventMessage(args.Id, ExamEventKinds.FocusLost, null, 0, _time.Now))); // sai dạng
        book.AddLocalEvent(args.Id, "PC02", ExamEventKinds.Disconnected);
        // Đồng hồ máy HS lệch 1 giờ: lấy giờ máy GV
        var skewed = book.AddEvent("PC02", new ExamEventMessage(args.Id, ExamEventKinds.AppClosed, "zalo", 1, _time.Now.AddHours(1)))!;
        Assert.Equal(_time.Now, skewed.At);

        var record = book.Get(args.Id)!;
        Assert.Equal(3, record.Violations("PC01"));
        Assert.Equal(2, record.Violations("pc02"));
        string csv = QuizBook.ToCsv(record);
        Assert.Contains("Vi phạm,Chi tiết vi phạm", csv);
        Assert.Contains("Rời cửa sổ thi: chrome ×3", csv);

        // Lưu và đọc lại được
        var reloaded = new QuizBook(dir.File("q"), _time).Get(args.Id)!;
        Assert.Equal(4, reloaded.Events.Count);
    }

    [Fact]
    public void One_Machine_Cannot_Flood_Out_Others()
    {
        using var dir = new TempDir();
        var book = new QuizBook(dir.File("q"), _time);
        var args = new QuizStartArgs(StreamIds.New(), "Thi", [new("q1", "?", ["a", "b"])], Lockdown: new ExamLockdown());
        book.Start(args, [new QuizKeyQuestion(args.Questions[0], [0])], ["PC01", "PC02"]);
        for (int i = 0; i < QuizBook.MaxEventsPerMachine + 20; i++)
            book.AddEvent("PC01", new ExamEventMessage(args.Id, ExamEventKinds.KeyBlocked, "Win" + i, 1, _time.Now));
        Assert.NotNull(book.AddEvent("PC02", new ExamEventMessage(args.Id, ExamEventKinds.FocusLost, "chrome", 1, _time.Now)));
        Assert.Equal(QuizBook.MaxEventsPerMachine, book.Get(args.Id)!.Events.Count(e => e.Machine == "PC01"));
    }
}
