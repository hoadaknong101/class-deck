using System.Text.Json;
using ClosedXML.Excel;
using QLPM.Core.Classroom;
using QLPM.Core.Protocol;

namespace QLPM.Tests;

/// <summary>Chấm và trả bài (specs/001-giao-bai, đợt D). Tên trong file này đều là tên giả.</summary>
public sealed class AssignmentGradingTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 12, 23, 1, 0, 0, TimeSpan.Zero));
    private readonly AssignmentBook _book;

    public AssignmentGradingTests() => _book = Open();

    public void Dispose() => _dir.Dispose();

    private AssignmentBook Open() => new(_dir.File("state"), _dir.File("nop"), _time);

    private string Give(string className = "10A1", bool roster = true, params string[] machines)
    {
        if (machines.Length == 0) machines = ["PC01", "PC02"];
        string id = StreamIds.New();
        _book.Add(new AssignmentArgs(id, "Bài 3", null, []), machines, className, "PHONG-1", classId: className,
            roster: roster ? AssignmentRoster.Snapshot(new[] { "Lê An", "Trần Bình", "Phạm Chi", "Võ Dũng" }.Select(n => new ClassStudent { FullName = n })) : null);
        foreach (var m in machines) _book.SetDelivery(id, m, DeliveryStates.Delivered);
        return id;
    }

    private SubmissionRecord Submit(string id, string machine, params int[] nos) => Send(id, machine, nos.Select(n => new Submitter(_book.Get(id)!.Roster[n - 1].FullName, n)).ToArray());

    private SubmissionRecord Send(string id, string machine, params Submitter[] people)
    {
        string path = Temp("x");
        _time.Now += TimeSpan.FromSeconds(2);
        var (error, record) = _book.Accept(machine, new SubmitMessage(id, StreamIds.New(), AssignmentRoster.Join(people),
            [new AssignmentFile(StreamIds.New(), "bai.txt", 1, new string('A', 64))], Submitters: [.. people]), [path]);
        Assert.Null(error);
        return record!;
    }

    private string Temp(string text)
    {
        string path = _dir.File("t-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(path, text);
        return path;
    }

    private GradeTarget Target(string id, string key) => AssignmentGrading.Targets(_book.Get(id)!, _time.Now).Single(t => t.Key == key);
    private string State(string id, string key) => AssignmentGrading.StateOf(Target(id, key));

    // ───────────── Điểm ─────────────

    [Theory]
    [InlineData("8,5", 8.5)]
    [InlineData("8.5", 8.5)]
    [InlineData(" 10 ", 10)]
    [InlineData("0", 0)]
    [InlineData("7,25", 7.25)]
    public void Reads_Scores(string text, double expected)
    {
        Assert.True(AssignmentGrading.TryParseScore(text, out var score));
        Assert.Equal((decimal)expected, score);
    }

    [Theory]
    [InlineData("10,01")]
    [InlineData("-1")]
    [InlineData("8,555")]
    [InlineData("abc")]
    [InlineData("1.000,5")]
    public void Refuses_Bad_Scores(string text) => Assert.False(AssignmentGrading.TryParseScore(text, out _));

    [Fact]
    public void Grade_Is_Checked_And_Kept_On_Disk()
    {
        string id = Give();
        Assert.True(AssignmentGrading.TryParseScore("", out var none));
        Assert.Null(none);
        Assert.Equal("bad-score", _book.SetGrade(id, "hs:1", 11, null));
        Assert.Equal("bad-comment", _book.SetGrade(id, "hs:1", 5, new string('a', 2001)));
        Assert.Equal("unknown-target", _book.SetGrade(id, "hs:9", 5, null));
        Assert.Empty(_book.Get(id)!.Grades);

        Assert.Null(_book.SetGrade(id, "hs:4", 0, null)); // em chưa nộp vẫn chấm được
        Assert.Equal("not-submitted", AssignmentStatus.StudentRows(_book.Get(id)!, _time.Now)[3].Code);
        Assert.Null(_book.SetGrade(id, "hs:1", null, " Làm tốt ")); // nhận xét không điểm
        var saved = Open().Get(id)!;
        Assert.Equal((0m, (string?)null), (saved.Grade("hs:4")!.Score, saved.Grade("hs:4")!.SubmissionId));
        Assert.Equal((null, "Làm tốt", 1), (saved.Grade("hs:1")!.Score, saved.Grade("hs:1")!.Comment, saved.Grade("hs:1")!.Revision));

        int changes = 0;
        _book.Changed += _ => changes++;
        _book.SetGrade(id, "hs:1", null, "Làm tốt");
        Assert.Equal((0, 1), (changes, _book.Get(id)!.Grade("hs:1")!.Revision)); // giá trị cũ thì không ghi lại
        _book.SetGrade(id, "hs:1", null, "");
        Assert.Null(_book.Get(id)!.Grade("hs:1")); // xóa hết thì về chưa chấm
    }

    [Fact]
    public void Shared_Work_Gets_Shared_Grade_Until_Split()
    {
        string id = Give();
        var s = Submit(id, "PC01", 1, 2);
        _book.SetGrade(id, "hs:1", 8, "Tốt");
        Assert.True(_book.Get(id)!.Grade("hs:1")!.SameResult(_book.Get(id)!.Grade("hs:2")));
        Assert.Equal(s.SubmissionId, _book.Get(id)!.Grade("hs:2")!.SubmissionId);

        Assert.Null(_book.SplitGrade(id, "hs:1", true));
        _book.SetGrade(id, "hs:2", 6, "Cần cố");
        Assert.Equal((8m, 6m), (_book.Get(id)!.Grade("hs:1")!.Score, _book.Get(id)!.Grade("hs:2")!.Score));
        Assert.Equal(1, _book.Get(id)!.Grade("hs:1")!.Revision); // tách riêng không tính là sửa điểm
        Assert.Null(_book.SplitGrade(id, "hs:2", false)); // gộp lại theo em đang chọn
        Assert.Equal((6m, 6m), (_book.Get(id)!.Grade("hs:1")!.Score, _book.Get(id)!.Grade("hs:2")!.Score));
        Assert.Equal("no-partner", _book.SplitGrade(id, "hs:3", true));

        // Bình nộp riêng sau đó: không còn là bạn nộp chung
        Submit(id, "PC02", 2);
        _book.SetGrade(id, "hs:1", 9, null);
        Assert.Equal(6m, _book.Get(id)!.Grade("hs:2")!.Score);
    }

    [Fact]
    public void New_Work_After_Grading_Is_Flagged_And_Score_Kept()
    {
        string id = Give();
        Submit(id, "PC01", 1);
        _book.SetGrade(id, "hs:1", 7, null);
        Assert.False(Target(id, "hs:1").HasNewerWork);
        Submit(id, "PC01", 1);
        Assert.True(Target(id, "hs:1").HasNewerWork);
        Assert.Equal(7m, Target(id, "hs:1").Grade!.Score);
        Assert.Null(_book.KeepGrade(id, "hs:1"));
        Assert.False(Target(id, "hs:1").HasNewerWork);
        Assert.Equal(1, Target(id, "hs:1").Grade!.Revision);
    }

    [Fact]
    public void Outside_Work_Keeps_Its_Grade_When_Assigned()
    {
        string id = Give();
        var s = Send(id, "PC01", new Submitter("Em lạ"));
        string key = AssignmentGrading.SubmissionKey(s.SubmissionId);
        Assert.Null(_book.SetGrade(id, key, 5, null));
        Send(id, "PC01", new Submitter("Em lạ")); // nộp lại: vẫn khóa cũ, điểm còn
        Assert.True(Target(id, key).HasNewerWork);
        Assert.Null(_book.AssignSubmitters(id, s.SubmissionId, [3]));
        Assert.Equal(5m, _book.Get(id)!.Grade("hs:3")!.Score);
        Assert.Null(_book.Get(id)!.Grade(key));
    }

    [Fact]
    public void No_Class_List_Grades_By_Machine_And_Old_Records_Open()
    {
        string id = Give(roster: false);
        Assert.Null(_book.SetGrade(id, "may:PC01", 9, null));
        Assert.Equal("graded", State(id, "may:PC01"));
        string path = Path.Combine(_dir.File("state"), id + ".json"), json = File.ReadAllText(path);
        using var doc = JsonDocument.Parse(json);
        var older = doc.RootElement.EnumerateObject().Where(p => p.Name != "grades").ToDictionary(p => p.Name, p => p.Value);
        File.WriteAllText(path, JsonSerializer.Serialize(older));
        Assert.Empty(Open().Get(id)!.Grades);
        Assert.Empty(Open().BrokenFiles);
    }

    // ───────────── File đã chữa ─────────────

    [Fact]
    public void Marked_Files_Are_Copied_And_Limited()
    {
        string id = Give();
        string source = Temp("bản chữa");
        Assert.Null(_book.AddGradedFiles(id, "hs:1", [(source, "chua.docx")]));
        Assert.Null(_book.AddGradedFiles(id, "hs:2", [(Temp("của em khác"), "chua.docx")])); // hai em cùng tên file
        File.WriteAllText(source, "GV sửa tiếp");
        var file = Assert.Single(_book.Get(id)!.Grade("hs:1")!.Files);
        Assert.Equal("bản chữa", File.ReadAllText(_book.GradedPath(id, file)));
        Assert.Equal(QLPM.Core.Admin.DeployArgs.HashFile(_book.GradedPath(id, file)), file.Sha256);
        Assert.Equal("graded", State(id, "hs:1"));

        Assert.Equal("bad-file-name", _book.AddGradedFiles(id, "hs:1", [(source, "moi.txt"), (source, "CHUA.docx")]));
        Assert.Equal("too-many-files", _book.AddGradedFiles(id, "hs:1", [.. Enumerable.Range(1, 5).Select(i => (source, $"f{i}.txt"))]));
        string big = _dir.File("to.bin");
        using (var f = File.Create(big)) f.SetLength(51L << 20);
        Assert.Equal("too-large", _book.AddGradedFiles(id, "hs:1", [(big, "to.bin")]));
        Assert.Single(_book.Get(id)!.Grade("hs:1")!.Files);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(_dir.File("state"), "graded", id)).Length); // không để lại file thừa

        Assert.Null(_book.RemoveGradedFile(id, "hs:1", file.TransferId));
        Assert.False(File.Exists(_book.GradedPath(id, file)));
        Assert.Equal("ungraded", State(id, "hs:1"));

        Assert.Null(_book.Delete(id));
        Assert.Single(Directory.GetFiles(Path.Combine(_dir.File("state"), "deleted", "graded", id)));
        Assert.Contains("hs:2", File.ReadAllText(Path.Combine(_dir.File("state"), "deleted", id + ".json")));
    }

    // ───────────── Trả về máy nào ─────────────

    private ReturnPlan Plan(string id, string key, Dictionary<string, ReturnMachine>? online = null, string room = "PHONG-1") =>
        AssignmentReturns.Plan(_book.Get(id)!, _book.All, online ?? new() { ["PC01"] = new(true), ["PC02"] = new(true) }, room, _time.Now).Single(p => p.Target.Key == key);

    [Fact]
    public void Direct_Return_Needs_Every_Condition()
    {
        string id = Give();
        Submit(id, "PC01", 1);
        _book.SetGrade(id, "hs:1", 8, null);
        _book.SetGrade(id, "hs:4", 2, null);
        Assert.Equal(("PC01", null), (Plan(id, "hs:1").Machine, Plan(id, "hs:1").Reason));
        Assert.Equal((null, "no-submission"), (Plan(id, "hs:4").Machine, Plan(id, "hs:4").Reason));
        Assert.Equal("other-room", Plan(id, "hs:1", room: "PHONG-2").Reason);
        Assert.Equal("offline", Plan(id, "hs:1", new() { ["PC02"] = new(true) }).Reason);
        Assert.Equal("old-version", Plan(id, "hs:1", new() { ["PC01"] = new(false) }).Reason);
        Assert.Equal("in-exam", Plan(id, "hs:1", new() { ["PC01"] = new(true, InExam: true) }).Reason);

        var submitted = _book.Get(id)!.Submissions[0].ReceivedAt;
        _time.Now = submitted + TimeSpan.FromMinutes(60);
        Assert.Null(Plan(id, "hs:1").Reason);
        _time.Now += TimeSpan.FromSeconds(1);
        Assert.Equal("too-old", Plan(id, "hs:1").Reason);

        _time.Now = submitted + TimeSpan.FromMinutes(5);
        Give("10A1", machines: "PC01"); // cùng lớp giao thêm bài: vẫn là các em đó
        Assert.Null(Plan(id, "hs:1").Reason);
        Give("11B2", machines: "PC01");
        Assert.Equal("other-class", Plan(id, "hs:1").Reason);
    }

    [Fact]
    public void Third_Student_On_A_Machine_Pushes_Out_The_First()
    {
        string id = Give();
        Submit(id, "PC01", 1);
        Submit(id, "PC01", 2);
        Submit(id, "PC01", 3);
        foreach (int no in new[] { 1, 2, 3 }) _book.SetGrade(id, "hs:" + no, 8, null);
        Assert.Equal("seat-changed", Plan(id, "hs:1").Reason);
        Assert.Null(Plan(id, "hs:2").Reason);
        Assert.Null(Plan(id, "hs:3").Reason);
    }

    [Fact]
    public void Session_Holds_Each_Name_Once()
    {
        var session = new ReturnSession("bai", [new(1, "An"), new(2, "Bình"), new(3, "Chi"), new(4, "Dũng")]);
        Assert.Null(session.Pick("PC01", [1, 2]));
        Assert.Equal("taken", session.Pick("PC02", [2, 3]));
        Assert.Empty(session.Mine("PC02")); // bị từ chối thì không giữ một phần
        Assert.Null(session.Pick("pc01", [2])); // đổi lựa chọn của chính máy đó
        Assert.Null(session.Pick("PC02", [1, 3]));
        Assert.Equal([2], session.Taken("PC02"));
        Assert.Equal("too-many", session.Pick("PC03", [1, 2, 3]));
        Assert.Equal("not-in-roster", session.Pick("PC03", [9]));
        Assert.Equal("not-in-roster", session.Pick("PC03", [4, 4]));
        Assert.Null(session.Pick("PC02", []));
        Assert.Equal([2], session.Holders.Keys);

        // Nhiều máy cùng chọn một tên cùng lúc: đúng một máy được
        int won = 0;
        Parallel.For(0, 40, i => { if (session.Pick("M" + i, [4]) is null) Interlocked.Increment(ref won); });
        Assert.Equal(1, won);
    }

    // ───────────── Thông điệp, Excel ─────────────

    [Fact]
    public void Result_Message_Limits_Every_Field()
    {
        static AssignmentFile F(string name = "a.txt", long size = 1) => new(StreamIds.New(), name, size, new string('A', 64));
        static string? Check(params ResultItem[] items) => new AssignmentResultMessage(StreamIds.New(), "bai", "Bài", null, [.. items]).Validate();
        Assert.Null(Check(new ResultItem(["An"], 8.5m, "Tốt", [F()]), new ResultItem(["Bình"], null, null, [])));
        ResultItem ok = new(["An"], 1, null, []);
        Assert.Equal("bad-args", Check());
        Assert.Equal("bad-args", Check(ok, ok, ok));
        Assert.Equal("bad-args", Check(ok with { Names = ["A", "B", "C"] }));
        Assert.Equal("bad-args", Check(ok with { Score = 10.5m }));
        Assert.Equal("bad-args", Check(ok with { Comment = new string('a', 2001) }));
        Assert.Equal("bad-args", Check(ok with { Files = [.. Enumerable.Range(0, 6).Select(i => F($"{i}.txt"))] }));
        Assert.Equal("bad-args", Check(ok with { Files = [F(size: 51L << 20)] }));
        Assert.Equal("bad-args", Check(ok with { Files = [F("../a.txt")] }));
        foreach (Message m in new Message[] { new AssignmentResultMessage("d", "b", "Bài", null, [ok]), new AssignmentResultAckMessage("d", true), new ReturnPickMessage("b", [1]), new ReturnStateMessage("b", [1], [2], "taken") })
            Assert.IsType(m.GetType(), JsonSerializer.Deserialize<Message>(JsonSerializer.Serialize(m, QlpmJson.Options), QlpmJson.Options));
    }

    [Fact]
    public void Grade_Sheet_Has_Every_Student()
    {
        string id = Give();
        Submit(id, "PC01", 1);
        _book.SetGrade(id, "hs:1", 8.5m, "=1+1");
        string path = _dir.File("diem.xlsx");
        QLPM.Reports.GradeExcel.Write(path, _book.Get(id)!, _time.Now);
        using var wb = new XLWorkbook(path);
        var ws = wb.Worksheet("Bảng điểm");
        Assert.Equal(5, ws.RowsUsed().Count());
        Assert.Equal(XLDataType.Number, ws.Cell(2, 6).DataType);
        Assert.Equal(8.5, ws.Cell(2, 6).GetDouble());
        Assert.False(ws.Cell(2, 7).HasFormula);
        Assert.Equal("=1+1", ws.Cell(2, 7).GetString());
        Assert.Equal(("Võ Dũng", "Chưa nộp", "Chưa chấm"), (ws.Cell(5, 2).GetString(), ws.Cell(5, 4).GetString(), ws.Cell(5, 8).GetString()));
    }
}
