using System.Collections.Concurrent;
using System.Text.Json;
using QLPM.Core.Agent;
using QLPM.Core.Audit;
using QLPM.Core.Classroom;
using QLPM.Core.Config;
using QLPM.Core.Protocol;
using QLPM.Core.Security;
using QLPM.Core.Teacher;

namespace QLPM.Tests;

/// <summary>Sổ bài, trạng thái từng máy và việc gửi bài (specs/001-giao-bai, đợt A).</summary>
public sealed class AssignmentFlowTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 12, 23, 1, 0, 0, TimeSpan.Zero));
    private DateTimeOffset Now => _time.Now;

    public void Dispose() => _dir.Dispose();

    private AssignmentBook Open() => new(_dir.File("state"), _dir.File("nop"), _time);

    private static AssignmentArgs Args(DateTimeOffset? due = null, List<AssignmentFile>? files = null) => new(StreamIds.New(), "Bài 3", null, files ?? [], due);

    private static SubmitMessage Submit(string id, bool collected = false, int files = 1) => new(id, StreamIds.New(), "Trần Bình",
        Enumerable.Range(1, files).Select(i => new AssignmentFile(StreamIds.New(), $"bai{i}.txt", 1, new string('A', 64))).ToList(), collected);

    private string Temp()
    {
        string path = _dir.File("t-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(path, "x");
        return path;
    }

    private (string? Error, SubmissionRecord? Record) Accept(AssignmentBook book, string id, string machine = "PC01", bool collected = false) =>
        book.Accept(machine, Submit(id, collected), [Temp()]);

    // ───────────── Đợt B: tương thích hai phiên bản, thu lỗi ─────────────

    // Kiểu của bản 0.2.0, chép lại để thử hai chiều
    private sealed record OldCollectArgs(string AssignmentId);
    private sealed record OldSubmit(string AssignmentId, string SubmissionId, string StudentName, List<AssignmentFile> Files, bool Collected = false);
    private sealed record OldReceived(AssignmentArgs Args, string Folder, DateTimeOffset ReceivedAt);

    private static TTo Convert<TTo>(object value) => JsonSerializer.Deserialize<TTo>(JsonSerializer.Serialize(value, value.GetType(), QlpmJson.Options), QlpmJson.Options)!;

    [Fact]
    public void Version_0_2_0_And_New_Types_Read_Each_Other()
    {
        Assert.False(Convert<CollectArgs>(new OldCollectArgs("a")).Report);
        Assert.Equal("a", Convert<OldCollectArgs>(new CollectArgs("a", true)).AssignmentId);
        var submit = Convert<SubmitMessage>(new OldSubmit("a", "b", "An", [], true));
        Assert.Equal((0, (int?)null, true), (submit.Skipped, submit.WorkFiles, submit.Collected));
        Assert.Equal("An", Convert<OldSubmit>(new SubmitMessage("a", "b", "An", [], true, 2, 3)).StudentName);
        var received = Convert<ReceivedAssignment>(new OldReceived(new AssignmentArgs("a", "Bài", null, []), "x", Now));
        Assert.Equal((null, null, false), (received.LastReceipt, received.LastSubmittedAt, received.Closed));
        Assert.Equal("x", Convert<OldReceived>(received with { LastReceipt = "AAAA" }).Folder);
        Assert.IsType<CollectReportMessage>(JsonSerializer.Deserialize<Message>("""{"t":"collect-report","assignmentId":"a","error":"no-folder"}""", QlpmJson.Options));
    }

    [Fact]
    public void Collect_Failure_Needs_A_Pending_Request_And_Unknown_Code_Is_Hidden()
    {
        var book = Open();
        string id = book.Add(Args(), ["PC01", "PC02"], roomId: "PHONG-1").Args.Id;
        var dispatcher = new AssignmentDispatcher(book, () => null, new QLPM.Core.Audit.AuditLog(_dir.File("audit-thu.jsonl")), Log.Null);
        dispatcher.OnCollectFailed("PC01", new CollectReportMessage(id, "no-folder"), rejected: false);
        Assert.Null(book.Get(id)!.Recipient("PC01")!.CollectError); // không ai yêu cầu thu
        book.MarkCollect(id, ["PC01", "PC02"]);
        dispatcher.OnCollectFailed("PC02", new CollectReportMessage(id, AssignmentStatus.TeacherIo), rejected: false); // máy HS không được đổ lỗi cho máy GV
        Assert.Equal("io-error", book.Get(id)!.Recipient("PC02")!.CollectError);
        book.MarkCollect(id, ["PC02"]);
        dispatcher.OnCollectFailed("PC01", new CollectReportMessage(id, "<chữ lạ từ máy HS>"), rejected: false);
        dispatcher.OnCollectFailed("PC02", new CollectReportMessage(id, "empty-folder"), rejected: false);
        dispatcher.OnCollectFailed("PC99", new CollectReportMessage(id, "empty-folder"), rejected: false);
        dispatcher.OnCollectFailed("PC01", new CollectReportMessage("khong-co", "io-error"), rejected: false);
        Assert.Equal("io-error", book.Get(id)!.Recipient("PC01")!.CollectError);
        Assert.Equal("Lỗi thu: chưa có file nào trong thư mục bài", AssignmentStatus.Rows(book.Get(id)!, Now).Single(r => r.Machine == "PC02").Text);
    }

    [Fact]
    public void Collected_Row_Tells_When_Nothing_Was_Done()
    {
        var book = Open();
        string id = book.Add(Args(), ["PC01", "PC02"], roomId: "PHONG-1").Args.Id;
        book.MarkCollect(id, ["PC01"]);
        Assert.Null(book.Accept("PC01", Submit(id, collected: true) with { Skipped = -5, WorkFiles = 0 }, [Temp()]).Error);
        Assert.Equal("GV thu · chưa có file mới hoặc bị sửa", AssignmentStatus.Rows(book.Get(id)!, Now).Single(r => r.Machine == "PC01").Text);
        Assert.Null(book.Accept("PC01", Submit(id, collected: true) with { Skipped = 2, WorkFiles = int.MaxValue }, [Temp()]).Error);
        var last = book.Get(id)!.Submissions[^1];
        Assert.Equal((2, (int?)100_000), (last.Skipped, last.WorkFiles));
        Assert.EndsWith("bỏ 2 file không đọc được", AssignmentStatus.Rows(book.Get(id)!, Now).Single(r => r.Machine == "PC01").Text);
    }

    // ───────────── Dữ liệu cũ, bản sao, đồng thời ─────────────

    [Fact]
    public void Opens_Records_Of_Version_0_2_0()
    {
        string id = StreamIds.New();
        Directory.CreateDirectory(_dir.File("state"));
        File.WriteAllText(Path.Combine(_dir.File("state"), id + ".json"), $$"""
            {"args":{"id":"{{id}}","title":"Bài cũ","instructions":null,"files":[],"due":null,"maxSubmitMB":50},
             "givenAt":"2026-12-20T01:00:00+00:00","className":"10A1","machines":["PC01","PC02"],
             "submissions":[{"submissionId":"{{StreamIds.New()}}","machine":"PC02","studentName":"An","receivedAt":"2026-12-20T01:30:00+00:00",
               "folder":"x","files":["a.txt"],"totalBytes":1,"receipt":"AAAA-BBBB-CCCC","collected":false}]}
            """);
        var record = Open().Get(id)!;
        Assert.Equal(DeliveryStates.Unknown, record.Recipient("PC01")!.Delivery);
        Assert.Equal(DeliveryStates.Delivered, record.Recipient("pc02")!.Delivery);
        Assert.Single(record.Submissions);
        Assert.Null(record.RoomId);
        Assert.Equal("Chưa nộp", AssignmentStatus.Rows(record, Now)[0].Text);
        Assert.True(AssignmentStatus.NeedsSubmission(record, "PC01")); // vẫn thu, nhắc được
        Assert.True(AssignmentBook.InRoom(record, "PHONG-1"));
    }

    [Fact]
    public void Broken_Record_Is_Reported_And_Kept()
    {
        Directory.CreateDirectory(_dir.File("state"));
        string path = Path.Combine(_dir.File("state"), "hong.json");
        File.WriteAllText(path, "{ không phải json");
        var book = Open();
        Assert.Equal(path, Assert.Single(book.BrokenFiles));
        Assert.Empty(book.All);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Returned_Records_Are_Copies()
    {
        var book = Open();
        var args = Args();
        var added = book.Add(args, ["PC01"]);
        added.Machines.Add("PC99");
        added.Recipients[0].Delivery = DeliveryStates.Failed;
        book.Get(args.Id)!.Submissions.Add(null!);
        var record = book.Get(args.Id)!;
        Assert.Equal(["PC01"], record.Machines);
        Assert.Equal(DeliveryStates.Pending, record.Recipients[0].Delivery);
        Assert.Empty(record.Submissions);
    }

    /// <summary>Trên code cũ (Get trả bản gốc) vòng đọc này ném InvalidOperationException.</summary>
    [Fact]
    public async Task Reading_While_40_Machines_Submit_Is_Safe()
    {
        var book = new AssignmentBook(_dir.File("state"), _dir.File("nop"));
        var args = Args();
        var machines = Enumerable.Range(1, 40).Select(i => $"PC{i:00}").ToList();
        book.Add(args, machines);
        using var done = new CancellationTokenSource();
        var reader = Task.Run(() =>
        {
            while (!done.IsCancellationRequested)
            {
                var record = book.Get(args.Id)!;
                foreach (var s in record.Submissions) Assert.NotNull(s);
                foreach (var r in record.Recipients) Assert.NotNull(r.Machine);
                Assert.Equal(40, AssignmentStatus.Rows(record, DateTimeOffset.UtcNow).Count);
            }
        });
        var errors = new ConcurrentBag<string>();
        await Task.WhenAll(machines.Select(m => Task.Run(() =>
        {
            for (int i = 0; i < 5; i++)
                if (book.Accept(m, Submit(args.Id, files: 3), [Temp(), Temp(), Temp()]).Error is { } e) errors.Add(e);
        })));
        done.Cancel();
        await reader;
        Assert.Empty(errors);
        var final = new AssignmentBook(_dir.File("state"), _dir.File("nop")).Get(args.Id)!;
        Assert.Equal(200, final.Submissions.Count);
        Assert.Equal(200, final.Submissions.Select(s => s.Folder).Distinct().Count());
        Assert.All(final.Submissions, s => Assert.Equal(3, Directory.GetFiles(s.Folder).Length));
    }

    // ───────────── Đóng, hạn ─────────────

    [Fact]
    public void Auto_Close_Counts_From_Due_Plus_30_Seconds()
    {
        var book = Open();
        var args = Args(Now.AddMinutes(40));
        book.Add(args, ["PC01"], closeAtDue: true);
        _time.Now = args.Due!.Value.AddSeconds(30);
        Assert.False(book.Get(args.Id)!.IsClosed(Now));
        Assert.Null(Accept(book, args.Id).Error);
        _time.Now = args.Due.Value.AddSeconds(31);
        Assert.True(Open().Get(args.Id)!.IsClosed(Now)); // đọc lại từ đĩa: không cần Console mở lúc đó
        Assert.Equal("assignment-closed", Accept(book, args.Id).Error);
        Assert.Equal("assignment-closed", book.SetDue(args.Id, Now.AddMinutes(5)));
        Assert.Null(book.Reopen(args.Id));
        Assert.False(book.Get(args.Id)!.IsClosed(Now));
        Assert.False(book.Get(args.Id)!.CloseAtDue);
        Assert.Null(Accept(book, args.Id).Error);
    }

    [Fact]
    public void Set_Due_Recomputes_Late_And_Rejects_Past()
    {
        var book = Open();
        var args = Args(Now.AddMinutes(10));
        book.Add(args, ["PC01"], closeAtDue: false);
        _time.Now = Now.AddMinutes(17);
        Accept(book, args.Id);
        Assert.Equal("Nộp muộn 7 phút", Assert.Single(AssignmentStatus.Rows(book.Get(args.Id)!, Now)).Text);
        Assert.Equal("bad-due", book.SetDue(args.Id, Now));
        Assert.Null(book.SetDue(args.Id, Now.AddMinutes(1)));
        Assert.Equal("Đã nộp", Assert.Single(AssignmentStatus.Rows(book.Get(args.Id)!, Now)).Text);
        Assert.Null(book.SetDue(args.Id, null));
        Assert.Null(Open().Get(args.Id)!.Args.Due);
        Assert.Null(book.Close(args.Id));
        Assert.Equal("assignment-closed", book.SetDue(args.Id, Now.AddMinutes(1)));
        Assert.Equal("unknown-assignment", book.Close(StreamIds.New()));
    }

    // ───────────── Nhận bài ─────────────

    [Fact]
    public void Closed_Assignment_Only_Takes_Recently_Requested_Collection()
    {
        var book = Open();
        var args = Args();
        book.Add(args, ["PC01"]);
        Accept(book, args.Id);
        book.Close(args.Id);
        Assert.Equal("assignment-closed", Accept(book, args.Id).Error);
        Assert.Equal("assignment-closed", Accept(book, args.Id, collected: true).Error); // chưa ai yêu cầu thu
        book.MarkCollect(args.Id, ["PC01"]);
        _time.Now = Now.AddMinutes(9);
        Assert.Equal("assignment-closed", Accept(book, args.Id).Error);
        Assert.Null(Accept(book, args.Id, collected: true).Error);
        Assert.Equal(2, book.Get(args.Id)!.Submissions.Count); // lần nộp trước còn nguyên
        _time.Now = Now.AddMinutes(2);
        Assert.Equal("assignment-closed", Accept(book, args.Id, collected: true).Error);
    }

    [Fact]
    public void Failed_Save_Leaves_Nothing_Behind()
    {
        var book = Open();
        var args = Args();
        book.Add(args, ["PC01"]);
        Assert.ThrowsAny<IOException>(() => book.Accept("PC01", Submit(args.Id, files: 2), [Temp(), _dir.File("khong-co")]));
        Assert.Empty(Directory.GetFileSystemEntries(_dir.File("nop")));
        Assert.Null(book.Folders.Problem); // file tạm mất, không phải thư mục hỏng
        Assert.Empty(book.Get(args.Id)!.Submissions);
    }

    [Fact]
    public void Submission_Proves_The_Machine_Has_The_Assignment()
    {
        var book = Open();
        var args = Args();
        book.Add(args, ["PC01"]);
        book.SetDelivery(args.Id, "PC01", DeliveryStates.Failed, "timeout");
        Assert.Null(Accept(book, args.Id).Error);
        Assert.Null(Accept(book, args.Id, "PC07").Error); // máy không có trong bài vẫn nộp được, như trước
        var record = Open().Get(args.Id)!;
        Assert.Equal(DeliveryStates.Delivered, record.Recipient("PC01")!.Delivery);
        Assert.Null(record.Recipient("PC01")!.Error);
        Assert.Equal(["PC01", "PC07"], record.Machines);
    }

    // ───────────── File kèm, máy nhận, xóa ─────────────

    [Fact]
    public void Attached_Files_Are_Copied()
    {
        var book = Open();
        string source = _dir.File("de.txt");
        File.WriteAllText(source, "bản lúc giao");
        string id = StreamIds.New();
        var saved = book.SaveFiles(id, [(source, "de.txt")]);
        var args = new AssignmentArgs(id, "Bài", null, [new AssignmentFile(StreamIds.New(), "de.txt", 1, new string('A', 64))]);
        var record = book.Add(args, ["PC01"]);
        File.WriteAllText(source, "đã sửa");
        Assert.Equal(saved, book.FilePaths(record));
        Assert.Equal("bản lúc giao", File.ReadAllText(saved[0]));
        File.Delete(saved[0]);
        Assert.Null(book.FilePaths(record));
        string other = StreamIds.New();
        Assert.ThrowsAny<IOException>(() => book.SaveFiles(other, [(source, "a.txt"), (_dir.File("mat"), "b.txt")]));
        Assert.False(Directory.Exists(Path.Combine(_dir.File("state"), "files", other)));
        Assert.Throws<ArgumentException>(() => book.SaveFiles(other, [(source, "..")]));
    }

    [Fact]
    public void Recipients_Can_Be_Added_And_Delivered_Is_Never_Downgraded()
    {
        var book = Open();
        var args = Args();
        book.Add(args, ["PC01", "pc01"]);
        book.AddRecipients(args.Id, ["pc01", "PC02"]);
        Assert.Equal(["PC01", "PC02"], book.Get(args.Id)!.Machines);
        book.SetDelivery(args.Id, "PC01", DeliveryStates.Delivered);
        book.SetDelivery(args.Id, "PC01", DeliveryStates.Failed, "timeout");
        book.SetDelivery(args.Id, "PC02", DeliveryStates.Failed, "offline");
        var record = Open().Get(args.Id)!;
        Assert.Equal(DeliveryStates.Delivered, record.Recipient("PC01")!.Delivery);
        Assert.Equal("Lỗi giao: máy không kết nối", AssignmentStatus.Rows(record, Now)[1].Text);
    }

    [Fact]
    public void Delete_Keeps_Submissions_And_Moves_The_Record()
    {
        var book = Open();
        string source = Temp(), id = StreamIds.New();
        book.SaveFiles(id, [(source, "a.txt")]);
        var record = book.Add(Args() with { Id = id }, ["PC01"]);
        var submission = Accept(book, id).Record!;
        book.MarkCollect(id, ["PC01"]);
        _time.Now = Now.AddSeconds(1);
        book.MarkCollect(id, ["PC01"]);
        Assert.Equal("collecting", book.Delete(id));
        book.SetCollectError(id, "PC01", "offline");
        var changed = new List<string>();
        book.Changed += changed.Add;
        Assert.Null(book.Delete(id));
        Assert.Equal([id], changed);
        Assert.Null(book.Get(id));
        Assert.True(File.Exists(Path.Combine(submission.Folder, "bai1.txt")));
        Assert.True(File.Exists(Path.Combine(_dir.File("state"), "deleted", id + ".json")));
        Assert.False(Directory.Exists(Path.Combine(_dir.File("state"), "files", id)));
        Assert.Empty(Open().All);
        Assert.Equal("unknown-assignment", Accept(book, id).Error);
        Assert.NotNull(record);
    }

    // ───────────── Trạng thái ─────────────

    private AssignmentRecord Record(string delivery = DeliveryStates.Delivered, DateTimeOffset? due = null, string? error = null) => new()
    {
        Args = Args(due) with { MaxSubmitMB = 20 }, GivenAt = Now.AddHours(-2), Machines = ["PC01"],
        Recipients = [new AssignmentRecipient { Machine = "PC01", Delivery = delivery, Error = error }],
    };

    private SubmissionRecord Sub(int minutesAgo, bool collected = false) =>
        new(StreamIds.New(), "PC01", "An", Now.AddMinutes(-minutesAgo), "x", ["a.txt"], 1, "AAAA-BBBB-CCCC", collected);

    private AssignmentRow Row(AssignmentRecord record, bool sending = false) =>
        Assert.Single(AssignmentStatus.Rows(record, Now, sending ? new HashSet<string> { "PC01" } : null));

    [Theory]
    [InlineData(DeliveryStates.Delivered, false, false, "Chưa nộp", AssignmentGroups.Received | AssignmentGroups.NotSubmitted)]
    [InlineData(DeliveryStates.Unknown, false, false, "Chưa nộp", AssignmentGroups.NotSubmitted)]
    [InlineData(DeliveryStates.Delivered, true, false, "Chưa nộp, quá hạn", AssignmentGroups.Received | AssignmentGroups.NotSubmitted)]
    [InlineData(DeliveryStates.Pending, true, false, "Chờ giao", AssignmentGroups.None)]
    [InlineData(DeliveryStates.Pending, false, true, "Đang gửi", AssignmentGroups.None)]
    [InlineData(DeliveryStates.Failed, false, true, "Đang gửi", AssignmentGroups.None)]
    [InlineData(DeliveryStates.Failed, true, false, "Lỗi giao: máy không trả lời", AssignmentGroups.Error)]
    public void Status_Without_Submission(string delivery, bool overdue, bool sending, string text, AssignmentGroups groups)
    {
        var row = Row(Record(delivery, overdue ? Now.AddMinutes(-1) : null, "timeout"), sending);
        Assert.Equal(text, row.Text);
        Assert.Equal(groups, row.Groups);
    }

    [Fact]
    public void Status_With_Submissions()
    {
        var record = Record(due: Now.AddMinutes(-30));
        record.Submissions.Add(Sub(40));
        Assert.Equal("Đã nộp", Row(record).Text);
        record.Submissions.Add(Sub(23));
        var late = Row(record, sending: true);
        Assert.Equal("Nộp muộn 7 phút (lần 2)", late.Text);
        Assert.Equal(AssignmentGroups.Received | AssignmentGroups.Submitted | AssignmentGroups.Late, late.Groups);
        record.Submissions.Add(Sub(10, collected: true));
        var collected = Row(record);
        Assert.Equal("GV thu (lần 3)", collected.Text); // không biết em làm xong lúc nào nên không tính muộn
        Assert.False(collected.Groups.HasFlag(AssignmentGroups.Late));
        Assert.Equal(new AssignmentCounts(1, 1, 1, 0, 0, 0), AssignmentStatus.Count(AssignmentStatus.Rows(record, Now)));
    }

    [Fact]
    public void Status_While_Collecting()
    {
        var record = Record();
        var r = record.Recipients[0];
        r.CollectRequestedAt = Now.AddMinutes(-5);
        Assert.Equal("Đang thu", Row(record).Text);
        Assert.True(Row(record).Groups.HasFlag(AssignmentGroups.NotSubmitted));
        r.CollectRequestedAt = Now.AddMinutes(-5).AddSeconds(-1);
        Assert.Equal("Lỗi thu: quá giờ", Row(record).Text);
        r.CollectError = "too-large";
        Assert.Equal("Lỗi thu: thư mục bài vượt 20 MB", Row(record).Text);
        Assert.Equal(AssignmentGroups.Received | AssignmentGroups.NotSubmitted | AssignmentGroups.Error, Row(record).Groups);

        record.Submissions.Add(Sub(6)); // nộp trước lần thu đang lỗi: vẫn là đã nộp
        Assert.Equal(AssignmentStatus.CollectFailed, Row(record).Code);
        Assert.Equal(AssignmentGroups.Received | AssignmentGroups.Submitted | AssignmentGroups.Error, Row(record).Groups);
        record.Submissions.Add(Sub(1)); // bài về sau yêu cầu thu
        Assert.Equal("Đã nộp (lần 2)", Row(record).Text);
    }

    [Theory]
    [InlineData(1, "1 phút")]
    [InlineData(7 * 60, "7 phút")]
    [InlineData(59 * 60 + 30, "1 giờ 00 phút")]
    [InlineData(65 * 60, "1 giờ 05 phút")]
    [InlineData(25 * 3600, "1 ngày")]
    [InlineData(50 * 3600, "2 ngày")]
    public void Late_Text(int seconds, string text) => Assert.Equal(text, AssignmentStatus.LateText(TimeSpan.FromSeconds(seconds)));

    [Theory]
    [InlineData("offline")] [InlineData("not-approved")] [InlineData("send-failed")] [InlineData("timeout")] [InlineData("missing-files")]
    [InlineData("file-incomplete")] [InlineData("hash-mismatch")] [InlineData("not-yet-valid")] [InlineData("expired")] [InlineData("unknown-assignment")]
    [InlineData("handler-error")] [InlineData("io-error")] [InlineData("too-large")] [InlineData("empty-folder")] [InlineData("no-folder")] [InlineData("unknown-command")]
    public void Known_Errors_Have_Vietnamese_Text(string code)
    {
        Assert.DoesNotContain("lỗi không rõ", AssignmentStatus.ErrorText(code, 50));
        Assert.Equal("lỗi không rõ (la-lung)", AssignmentStatus.ErrorText("la-lung", 50));
    }

    // ───────────── Báo hết giờ ─────────────

    [Fact]
    public async Task Due_Notice_Is_Taken_Once_Per_Due()
    {
        var book = Open();
        var args = Args(Now.AddMinutes(2));
        book.Add(args, ["PC01"], roomId: "PHONG-1");
        Assert.Empty(book.TakeDueNotices("PHONG-1"));
        _time.Now = args.Due!.Value;
        Assert.Empty(book.TakeDueNotices("PHONG-2"));
        var taken = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => book.TakeDueNotices("phong-1").Count)));
        Assert.Equal(1, taken.Sum());
        Assert.Empty(Open().TakeDueNotices("PHONG-1")); // đã ghi xuống đĩa
        book.SetDue(args.Id, Now.AddMinutes(2));
        _time.Now = Now.AddMinutes(2);
        Assert.Single(book.TakeDueNotices("PHONG-1")); // gia hạn thì hạn mới được báo

        var old = Args(Now.AddMinutes(1));
        book.Add(old, ["PC01"], roomId: "PHONG-1");
        var closed = Args(Now.AddMinutes(1));
        book.Add(closed, ["PC01"], roomId: "PHONG-1");
        book.Close(closed.Id);
        _time.Now = Now.AddMinutes(3).AddSeconds(1);
        Assert.Empty(book.TakeDueNotices("PHONG-1"));
        Assert.Equal(old.Due, book.Get(old.Id)!.DueNoticeFor);
    }

    [Fact]
    public void Due_Notice_Says_Whether_It_Is_Still_Open()
    {
        var record = Record(due: Now);
        Assert.Contains("bài sẽ bị đánh dấu nộp muộn", AssignmentDispatcher.DueNoticeText(record));
        record.CloseAtDue = true;
        Assert.Contains("Bài đóng nhận sau 30 giây", AssignmentDispatcher.DueNoticeText(record));
        string longest = AssignmentDispatcher.DueNoticeText(new AssignmentRecord { Args = record.Args with { Title = new string('a', AssignmentLimits.MaxTitle) } });
        Assert.Null(new MessageArgs(longest).Validate());
    }

    // ───────────── Điều phối, không có máy kết nối ─────────────

    [Fact]
    public async Task Dispatcher_Records_Failures_Per_Machine()
    {
        var book = Open();
        using var identity = TeacherIdentity.CreateEphemeral("gv");
        var audit = new AuditLog(_dir.File("audit.jsonl"));
        var dispatcher = new AssignmentDispatcher(book, () => null, audit, Log.Null);
        var args = Args(Now.AddMinutes(1));
        book.Add(args, ["PC01", "PC02"], roomId: "P");
        book.SetDelivery(args.Id, "PC01", DeliveryStates.Delivered);
        Assert.Equal((0, 1), await dispatcher.GiveAsync(args.Id, ["PC01", "PC02"], resend: false)); // PC01 đã nhận: không gửi lại
        Assert.False(dispatcher.IsGiving);
        Assert.Empty(dispatcher.SendingMachines(args.Id));
        Assert.Equal((0, 2), await dispatcher.GiveAsync(args.Id, ["PC01", "PC02", "PC03"], resend: true));
        var record = book.Get(args.Id)!;
        Assert.Equal("offline", record.Recipient("PC03")!.Error);
        Assert.Equal(DeliveryStates.Delivered, record.Recipient("PC01")!.Delivery);

        await dispatcher.CollectAsync(args.Id, ["PC01"]);
        Assert.Equal("Lỗi thu: máy không kết nối", AssignmentStatus.Rows(book.Get(args.Id)!, Now)[0].Text);
        Assert.Equal(0, await dispatcher.RemindAsync(args.Id, ["PC01"], "Nộp bài nhé"));
        _time.Now = args.Due!.Value;
        await dispatcher.NotifyDueAsync("P", ["PC01", "PC02"]);
        string log = SharedFile.ReadAllText(audit.FilePath);
        foreach (var name in new[] { "assignment.give", "assignment.collect", "assignment.remind", "assignment.due-notice" }) Assert.Contains(name, log);
        Assert.Contains("\"resend\":true", log);
        var notice = AuditLog.ReadAll(audit.FilePath).Single(e => e.Action == "assignment.due-notice");
        Assert.DoesNotContain("PC02", System.Text.Json.JsonSerializer.Serialize(notice)); // máy chưa nhận bài không bị báo
    }

    [Fact]
    public async Task Dispatcher_Logs_Changes_And_Protects_Busy_Assignments()
    {
        var book = Open();
        var audit = new AuditLog(_dir.File("audit.jsonl"));
        var dispatcher = new AssignmentDispatcher(book, () => null, audit, Log.Null);
        var args = Args();
        book.Add(args, ["PC01"], roomId: "P");
        Assert.Null(dispatcher.Close(args.Id));
        Assert.Equal("assignment-closed", dispatcher.SetDue(args.Id, Now.AddMinutes(5)));
        Assert.Null(dispatcher.Reopen(args.Id));
        Assert.Null(dispatcher.SetDue(args.Id, Now.AddMinutes(5)));

        string? whileGiving = null;
        dispatcher.Changed += id => whileGiving ??= dispatcher.Delete(id);
        await dispatcher.GiveAsync(args.Id, ["PC01"], resend: false);
        Assert.Equal("giving", whileGiving);
        Assert.Null(dispatcher.Delete(args.Id));
        Assert.Equal(["assignment.close", "assignment.reopen", "assignment.due", "assignment.give", "assignment.delete"], AuditLog.ReadAll(audit.FilePath).Select(e => e.Action));
    }

    // ───────────── Danh sách và ô nhập ─────────────

    [Fact]
    public void State_And_Resend_Targets()
    {
        var record = Record(due: Now);
        Assert.Equal("Đang giao", AssignmentStatus.StateText(record, Now, giving: true));
        Assert.Equal("Đang nhận bài", AssignmentStatus.StateText(record, Now, false));
        Assert.Equal("Quá hạn", AssignmentStatus.StateText(record, Now.AddSeconds(1), false));
        record.ClosedAt = Now;
        Assert.Equal("Đã đóng", AssignmentStatus.StateText(record, Now.AddSeconds(1), false));

        var mixed = new AssignmentRecord
        {
            Args = record.Args,
            Recipients =
            [
                new() { Machine = "PC01", Delivery = DeliveryStates.Delivered }, new() { Machine = "PC02", Delivery = DeliveryStates.Failed },
                new() { Machine = "PC03" }, new() { Machine = "PC04", Delivery = DeliveryStates.Unknown }, new() { Machine = "PC05", Delivery = DeliveryStates.Failed },
            ],
        };
        Assert.Equal(["pc02", "PC03", "PC09"], AssignmentStatus.ResendTargets(mixed, ["PC01", "pc02", "PC03", "PC04", "PC09"]));
    }

    [Theory]
    [InlineData("1", 1, null)]
    [InlineData(" 1440 ", 1440, null)]
    [InlineData("0", 0, "bad-minutes")]
    [InlineData("1441", 0, "bad-minutes")]
    [InlineData("4o", 0, "bad-minutes")]
    public void Due_After_Minutes(string text, int minutes, string? error) =>
        Assert.Equal((error is null ? Now.AddMinutes(minutes) : (DateTimeOffset?)null, error), AssignmentDue.After(text, Now));

    [Theory]
    [InlineData("08:45", null)]
    [InlineData("8:45", null)]
    [InlineData("8h45", null)]
    [InlineData("08:00", "past-time")]
    [InlineData("25:00", "bad-time")]
    [InlineData("", "bad-time")]
    public void Due_At_Time_Today(string text, string? error)
    {
        var now = new DateTimeOffset(2026, 12, 23, 8, 0, 0, TimeSpan.FromHours(7));
        Assert.Equal((error is null ? new DateTimeOffset(2026, 12, 23, 8, 45, 0, now.Offset) : (DateTimeOffset?)null, error), AssignmentDue.At(text, now));
    }
}
