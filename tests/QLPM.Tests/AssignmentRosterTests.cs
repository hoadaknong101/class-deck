using System.Text;
using System.Text.Json;
using QLPM.Core.Classroom;
using QLPM.Core.Protocol;
using QLPM.Core.Teacher;

namespace QLPM.Tests;

/// <summary>Theo dõi theo học sinh (specs/001-giao-bai, đợt C). Tên trong file này đều là tên giả.</summary>
public sealed class AssignmentRosterTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 12, 23, 1, 0, 0, TimeSpan.Zero));
    private readonly AssignmentBook _book;

    public AssignmentRosterTests() => _book = Open();

    public void Dispose() => _dir.Dispose();

    private AssignmentBook Open() => new(_dir.File("state"), _dir.File("nop"), _time);

    // 2 và 5 trùng tên
    private static readonly string[] Names = ["Lê An", "Trần Bình", "Phạm Chi", "Võ Dũng", "Trần Bình"];
    private static List<AssignmentStudent> Roster() => AssignmentRoster.Snapshot(Names.Select(n => new ClassStudent { FullName = n, Code = "MA-HS-1", BirthDate = "01/02/2011" }));

    private string Give(DateTimeOffset? due = null, params string[] machines)
    {
        if (machines.Length == 0) machines = ["PC01", "PC02"];
        string id = StreamIds.New();
        _book.Add(new AssignmentArgs(id, "Bài 3", null, [], due), machines, "10A1", "PHONG-1", classId: "lop", roster: Roster());
        foreach (var m in machines) _book.SetDelivery(id, m, DeliveryStates.Delivered);
        return id;
    }

    private (string? Error, SubmissionRecord? Record) Submit(string id, string machine, bool collected = false, params Submitter[] people) =>
        Send(id, machine, people.Length == 0 ? null : [.. people], AssignmentRoster.Join(people), collected);

    private (string? Error, SubmissionRecord? Record) Send(string id, string machine, List<Submitter>? people, string studentName, bool collected = false)
    {
        string path = _dir.File("t-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(path, "x");
        _time.Now += TimeSpan.FromSeconds(2);
        if (collected) _book.MarkCollect(id, [machine]);
        return _book.Accept(machine, new SubmitMessage(id, StreamIds.New(), studentName, [new AssignmentFile(StreamIds.New(), "bai.txt", 1, new string('A', 64))], collected, Submitters: people), [path]);
    }

    private AssignmentStudentRow Row(string id, int no) => AssignmentStatus.StudentRows(_book.Get(id)!, _time.Now).Single(r => r.No == no);

    // ───────────── Danh sách ─────────────

    [Fact]
    public void Roster_Is_A_Snapshot_And_Students_Get_No_Codes()
    {
        var students = new List<ClassStudent> { new() { FullName = "Lê An", Code = "MA-HS-1", BirthDate = "01/02/2011" } };
        string id = StreamIds.New();
        _book.Add(new AssignmentArgs(id, "Bài", null, []), ["PC01"], "10A1", roster: AssignmentRoster.Snapshot(students));
        students[0].FullName = "Tên đã sửa";
        students.Add(new ClassStudent { FullName = "Em mới" });
        var record = Open().Get(id)!;
        Assert.Equal("Lê An", Assert.Single(record.Roster).FullName);

        var args = AssignmentDispatcher.ArgsFor(record, []);
        Assert.Null(args.Validate());
        Assert.True(args.ReportNames);
        string json = JsonSerializer.Serialize(args, QlpmJson.Options);
        Assert.Contains("\"roster\":[{\"no\":1,", json);
        foreach (string secret in new[] { "studentId", record.Roster[0].StudentId, "MA-HS-1", "2011" }) Assert.DoesNotContain(secret, json);
    }

    [Fact]
    public void Bad_Roster_Is_Refused()
    {
        string? Check(params RosterName[] roster) => new AssignmentArgs(StreamIds.New(), "Bài", null, [], Roster: [.. roster]).Validate();
        Assert.Null(Check(new RosterName(1, "An"), new RosterName(2, "An")));
        Assert.Equal("bad-roster", Check(new RosterName(1, "An"), new RosterName(1, "Bình")));
        Assert.Equal("bad-roster", Check(new RosterName(0, "An")));
        Assert.Equal("bad-roster", Check(new RosterName(1, "")));
        Assert.Equal("bad-roster", Check(new RosterName(1, new string('a', 81))));
        Assert.Equal("bad-roster", Check([.. Enumerable.Range(1, 201).Select(i => new RosterName(i, "An"))]));
        // Tên dài trong Quản lý lớp học được cắt trước khi gửi
        var longName = AssignmentRoster.ForStudents([new AssignmentStudent(1, "x", new string('a', 100))])!;
        Assert.Null(Check([.. longName]));
    }

    // ───────────── Người nộp ─────────────

    [Fact]
    public void Submitters_Are_One_Or_Two_Different_People()
    {
        static Submitter S(string name, int? no = null) => new(name, no);
        Assert.Null(AssignmentRoster.Validate([S("An")]));
        Assert.Null(AssignmentRoster.Validate([S("Trần Bình", 2), S("Trần Bình", 5)])); // trùng tên, khác số
        foreach (var bad in new List<Submitter>?[] { null, [], [S("A"), S("B"), S("C")], [S("An", 1), S("Khác", 1)], [S("lê  an"), S("Lê An")], [S(" ")], [S("An", 0)], [S(new string('a', 81))], [null!] })
            Assert.Equal("bad-submitters", AssignmentRoster.Validate(bad));

        string id = Give();
        Assert.Equal("bad-submitters", Send(id, "PC01", [S("A"), S("B"), S("C")], "A + B + C").Error);
        Assert.Empty(_book.Get(id)!.Submissions);
        // Máy HS của đợt B không có trường này vẫn nộp được
        Assert.Null(Send(id, "PC01", null, "Phạm Chi").Error);
        Assert.Equal(3, Row(id, 3).No);
        Assert.Equal("submitted", Row(id, 3).Code);
    }

    [Fact]
    public void Two_Long_Names_Keep_The_Folder_Name_Short()
    {
        string id = StreamIds.New();
        _book.Add(new AssignmentArgs(id, "Bài", null, []), ["PC01"]);
        string a = "A" + new string('a', 70), b = "B" + new string('b', 70);
        var record = Submit(id, "PC01", people: [new Submitter(a), new Submitter(b)]).Record!;
        Assert.Equal($"{a} + {b}", record.StudentName);
        Assert.Contains($"PC01 - {a[..28]} + {b[..28]} - ", Path.GetFileName(record.Folder));
        Assert.True(Directory.Exists(record.Folder));
    }

    [Fact]
    public void Names_Match_By_Number_Then_By_Unique_Name()
    {
        var roster = Roster();
        int?[] Match(params Submitter[] people) => AssignmentRoster.Match(roster, people).Select(p => p.No).ToArray();
        Assert.Equal([5], Match(new Submitter("Trần Bình", 5)));
        Assert.Equal([null], Match(new Submitter("Trần Bình"))); // hai em trùng tên: không đoán
        Assert.Equal([3], Match(new Submitter("phạm  chi".Normalize(NormalizationForm.FormD)))); // gõ Unicode tổ hợp
        Assert.Equal([3], Match(new Submitter("Phạm Chi", 1))); // số đúng nhưng tên của em khác: theo tên
        Assert.Equal([null], Match(new Submitter("Người lạ", 1)));
        Assert.Equal([1], Match(new Submitter("Lê An", 1), new Submitter("lê an"))); // khớp cùng một em thì giữ một
    }

    [Fact]
    public void Joined_Name_From_Old_Agent_Is_Not_Split()
    {
        string id = Give();
        Send(id, "PC01", null, "Lê An + Phạm Chi");
        var rows = AssignmentStatus.StudentRows(_book.Get(id)!, _time.Now);
        Assert.Equal(6, rows.Count);
        Assert.Equal((StudentRowKind.Outside, "Lê An + Phạm Chi"), (rows[^1].Kind, rows[^1].Name));
        Assert.Equal("not-submitted", Row(id, 1).Code);
    }

    // ───────────── Bảng theo học sinh ─────────────

    [Fact]
    public void Shared_Late_Submission_Marks_Both_Students()
    {
        string id = Give(_time.Now.AddMinutes(5));
        _time.Now += TimeSpan.FromMinutes(12);
        var s = Submit(id, "PC01", people: [new Submitter("Lê An", 1), new Submitter("Trần Bình", 2)]).Record!;
        foreach (int no in new[] { 1, 2 })
        {
            Assert.Equal("late", Row(id, no).Code);
            Assert.Equal(s.Receipt, Row(id, no).Last!.Receipt);
        }
        Assert.Equal("Trần Bình", Row(id, 1).With);
        Assert.Equal("overdue", Row(id, 5).Code); // trùng tên với em số 2 nhưng chưa nộp
        Assert.Equal("Lê An (muộn), Trần Bình (muộn)", AssignmentStatus.Rows(_book.Get(id)!, _time.Now).Single(r => r.Machine == "PC01").Students);
    }

    [Fact]
    public void Two_Students_On_One_Machine_Have_Their_Own_State()
    {
        string id = Give(_time.Now.AddMinutes(5));
        Assert.Null(_book.SetNames(id, "PC01", [new Submitter("Lê An", 1), new Submitter("Phạm Chi", 3)]));
        Submit(id, "PC01", people: [new Submitter("Lê An", 1)]);
        Assert.Equal(("submitted", "not-submitted"), (Row(id, 1).Code, Row(id, 3).Code));
        Assert.Equal("PC01", Row(id, 3).Machine); // đã chọn tên nên biết đang ngồi đâu
        Assert.Equal("Lê An, Phạm Chi (chưa nộp)", AssignmentStatus.Rows(_book.Get(id)!, _time.Now).Single(r => r.Machine == "PC01").Students);
        Assert.True(AssignmentStatus.NeedsSubmission(_book.Get(id)!, "PC01")); // vẫn được thu, nhắc, báo hết giờ
        _time.Now += TimeSpan.FromMinutes(12);
        Submit(id, "PC01", people: [new Submitter("Phạm Chi", 3)]);
        Assert.Equal(("submitted", "late"), (Row(id, 1).Code, Row(id, 3).Code));
        Assert.False(AssignmentStatus.NeedsSubmission(_book.Get(id)!, "PC01"));
    }

    [Fact]
    public void Latest_Submission_Wins_Across_Machines()
    {
        string id = Give();
        var shared = Submit(id, "PC01", people: [new Submitter("Lê An", 1), new Submitter("Võ Dũng", 4)]).Record!;
        var alone = Submit(id, "PC02", people: [new Submitter("Võ Dũng", 4)]).Record!;
        Assert.Equal(shared.SubmissionId, Row(id, 1).Last!.SubmissionId);
        Assert.Equal((alone.SubmissionId, "PC02", 2, null), (Row(id, 4).Last!.SubmissionId, Row(id, 4).Machine, Row(id, 4).Attempts, Row(id, 4).With));
        Assert.Equal((2, 5), AssignmentStatus.Progress(_book.Get(id)!));
        Assert.Equal(5, AssignmentStatus.StudentRows(_book.Get(id)!, _time.Now).Count);
    }

    [Fact]
    public void Unmatched_Work_Stays_Visible_Until_Assigned()
    {
        string id = Give();
        Submit(id, "PC01", people: [new Submitter("Em lạ")]);
        var collected = Send(id, "PC02", null, "PC02\\hocsinh", collected: true).Record!;
        var rows = AssignmentStatus.StudentRows(_book.Get(id)!, _time.Now);
        Assert.Equal([StudentRowKind.Outside, StudentRowKind.Unknown], rows.Skip(5).Select(r => r.Kind));
        Assert.Equal("Em lạ", rows[5].Name);

        Assert.Equal("bad-submitters", _book.AssignSubmitters(id, collected.SubmissionId, [9]));
        Assert.Equal("bad-submitters", _book.AssignSubmitters(id, collected.SubmissionId, [1, 2, 3]));
        Assert.Equal("unknown-submission", _book.AssignSubmitters(id, "khong-co", [1]));
        Assert.Null(_book.AssignSubmitters(id, collected.SubmissionId, [2, 3]));
        Assert.Equal("collected", Row(id, 2).Code);
        Assert.Equal("collected", Row(id, 3).Code);
        Assert.Equal(collected.Folder, Row(id, 3).Last!.Folder); // không đổi tên thư mục đã lưu
        Assert.True(Directory.Exists(collected.Folder));
        Assert.Equal(6, AssignmentStatus.StudentRows(Open().Get(id)!, _time.Now).Count);
    }

    // ───────────── Tên đã chọn trên máy ─────────────

    [Fact]
    public void Collected_Work_Belongs_To_Whoever_Has_Not_Submitted()
    {
        string id = Give();
        _book.SetNames(id, "PC01", [new Submitter("Lê An", 1), new Submitter("Trần Bình", 2)]);
        Submit(id, "PC01", people: [new Submitter("Lê An", 1)]);
        var first = Submit(id, "PC01", collected: true, people: [new Submitter("Lê An", 1), new Submitter("Trần Bình", 2)]).Record!;
        Assert.Equal([2], first.Submitters!.Select(p => p.No));
        var second = Send(id, "PC01", null, "hocsinh", collected: true).Record!; // cả hai đã nộp: đứng tên cả hai
        Assert.Equal([1, 2], second.Submitters!.Select(p => p.No));
    }

    [Fact]
    public void Names_Are_Checked_Before_They_Are_Kept()
    {
        string id = Give(machines: ["PC01", "PC02"]);
        var one = new[] { new Submitter("Lê An", 1) };
        Assert.Equal("unknown-assignment", _book.SetNames("khong-co", "PC01", one));
        Assert.Equal("unknown-machine", _book.SetNames(id, "PC09", one));
        Assert.Equal("bad-submitters", _book.SetNames(id, "PC01", [new Submitter("A"), new Submitter("B"), new Submitter("C")]));
        Assert.Equal("bad-submitters", _book.SetNames(id, "PC01", null));
        int changes = 0;
        _book.Changed += _ => changes++;
        Assert.Null(_book.SetNames(id, "PC01", one));
        Assert.Null(_book.SetNames(id, "PC01", one)); // gửi lại sau khi kết nối lại: không ghi đĩa lần nữa
        Assert.Equal(1, changes);
        Assert.Equal("Lê An", Assert.Single(Open().Get(id)!.Recipient("PC01")!.Names).Name);
    }

    [Fact]
    public void Class_Report_Lists_Students_Who_Did_Not_Submit()
    {
        string id = Give();
        Submit(id, "PC01", people: [new Submitter("Phạm Chi", 3)]);
        Submit(id, "PC02", people: [new Submitter("Em lạ")]);
        string path = _dir.File("bao-cao.xlsx");
        QLPM.Reports.ReportWorkbook.Write(path, new("PHONG-1", null, _time.Now, null, null, null, null, null, null, _book.All, null, null));
        using var wb = new ClosedXML.Excel.XLWorkbook(path);
        var rows = wb.Worksheet("Bài nộp").RowsUsed().Skip(1).Select(r => (Name: r.Cell(6).GetString(), State: r.Cell(7).GetString())).ToList();
        Assert.Equal(6, rows.Count);
        Assert.Contains(("Lê An", "Chưa nộp"), rows);
        Assert.Contains(("Phạm Chi", "Đã nộp"), rows);
        Assert.Contains(("Em lạ (ngoài danh sách)", "Đã nộp"), rows);
    }
}
