using QLPM.Core.Classroom;
using QLPM.Core.Protocol;
using Xunit;

namespace QLPM.Tests;

public sealed class AssignmentTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "qlpm-m4-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static AssignmentFile F(string name, long size = 10) => new(StreamIds.New(), name, size, new string('A', 64));

    [Theory]
    [InlineData("bai-lam.docx", true)]
    [InlineData("Bài làm (1).pptx", true)]
    [InlineData("..", false)]
    [InlineData("a\\b.txt", false)]
    [InlineData("a/b.txt", false)]
    [InlineData("CON.txt", false)]
    [InlineData("com1", false)]
    [InlineData("x.txt.", false)]
    [InlineData("", false)]
    public void Safe_File_Names(string name, bool ok) => Assert.Equal(ok, AssignmentLimits.IsSafeName(name));

    [Fact]
    public void Folder_Names_Are_Sanitized()
    {
        Assert.Equal("Bài 1_ Văn bản", AssignmentLimits.SafeFolderName("Bài 1: Văn bản", "x"));
        Assert.Equal("x", AssignmentLimits.SafeFolderName("  ...  ", "x"));
        Assert.Equal("x", AssignmentLimits.SafeFolderName("CON", "x"));
    }

    [Fact]
    public void Args_Validation()
    {
        var ok = new AssignmentArgs(StreamIds.New(), "Bài 1", null, [F("a.txt")]);
        Assert.Null(ok.Validate());
        Assert.Null((ok with { Files = [] }).Validate()); // giao bài không kèm file
        Assert.Equal("bad-title", (ok with { Title = "" }).Validate());
        Assert.Equal("bad-file-name", (ok with { Files = [F("a.txt"), F("A.TXT")] }).Validate());
        Assert.Equal("too-many-files", (ok with { Files = Enumerable.Range(0, 21).Select(i => F($"f{i}.txt")).ToList() }).Validate());
        Assert.Equal("too-large", (ok with { Files = [F("big.iso", AssignmentLimits.MaxGiveBytes + 1)] }).Validate());
        Assert.Equal("bad-max-submit", (ok with { MaxSubmitMB = 500 }).Validate());
    }

    [Fact]
    public void Receipt_Is_Order_Independent_And_Content_Bound()
    {
        string id = StreamIds.New();
        var a = new AssignmentFile(StreamIds.New(), "a.txt", 1, new string('1', 64));
        var b = new AssignmentFile(StreamIds.New(), "b.txt", 1, new string('2', 64));
        Assert.Equal(Receipt.Compute(id, [a, b]), Receipt.Compute(id, [b, a]));
        Assert.NotEqual(Receipt.Compute(id, [a, b]), Receipt.Compute(id, [a, b with { Sha256 = new string('3', 64) }]));
        Assert.NotEqual(Receipt.Compute(id, [a]), Receipt.Compute(StreamIds.New(), [a]));
    }

    [Fact]
    public void Quiz_Text_Parser()
    {
        var r = QuizText.Parse("""
            Câu 1: Thủ đô của Việt Nam?
            A. Huế
            *B. Hà Nội
            C. Đà Nẵng

            2) Chọn các số chẵn (2 điểm)
            *a) 2
            b) 3
            *c) 4
            Question 3. Không đáp án
            A. x
            B. y
            """, requireAnswers: true);
        Assert.Equal(2, r.Questions.Count);
        Assert.Single(r.Errors); // câu 3 thiếu đáp án
        Assert.Equal("Thủ đô của Việt Nam?", r.Questions[0].Question.Text);
        Assert.Equal(["Huế", "Hà Nội", "Đà Nẵng"], r.Questions[0].Question.Choices);
        Assert.Equal([1], r.Questions[0].Correct);
        Assert.False(r.Questions[0].Question.Multiple);
        Assert.True(r.Questions[1].Question.Multiple);
        Assert.Equal(2, r.Questions[1].Question.Points);
        Assert.Equal("Chọn các số chẵn", r.Questions[1].Question.Text);

        var poll = QuizText.Parse("Hôm nay học vui không?\nA. Có\nB. Không", requireAnswers: false);
        Assert.Empty(poll.Errors);
        Assert.Single(poll.Questions);
        Assert.Equal("bad-choices", new QuizStartArgs(StreamIds.New(), "x", [new QuizQuestion("q1", "?", ["a"])]).Validate());
    }

    [Fact]
    public void Quiz_Scoring_And_Sanitizing()
    {
        var key = new List<QuizKeyQuestion>
        {
            new(new QuizQuestion("q1", "?", ["a", "b"]), [1]),
            new(new QuizQuestion("q2", "?", ["a", "b", "c"], Multiple: true, Points: 2), [0, 2]),
        };
        var questions = key.Select(k => k.Question).ToList();
        var dirty = new Dictionary<string, List<int>> { ["q1"] = [0, 1], ["q2"] = [2, 0, 0, 9], ["zz"] = [0] };
        var clean = QuizScoring.Sanitize(questions, dirty);
        Assert.False(clean.ContainsKey("q1"));     // chọn 2 ở câu 1 đáp án: bỏ
        Assert.Equal([0, 2], clean["q2"]);
        Assert.False(clean.ContainsKey("zz"));
        Assert.Equal((2, 3, 1), QuizScoring.Score(key, clean));
        Assert.Equal((3, 3, 2), QuizScoring.Score(key, new Dictionary<string, List<int>> { ["q1"] = [1], ["q2"] = [0, 2] }));
    }

    [Fact]
    public void Lesson_Zip_Slip_Is_Blocked()
    {
        string zipPath = Path.Combine(_dir, "evil.zip");
        Directory.CreateDirectory(_dir);
        using (var zip = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
        {
            zip.CreateEntry("index.html");
            zip.CreateEntry("../../evil.txt");
        }
        var ex = Assert.Throws<InvalidDataException>(() => LessonPackage.Extract(zipPath, "evil.zip", "index.html", Path.Combine(_dir, "out")));
        Assert.Equal("bad-entry-name", ex.Message);
        Assert.False(File.Exists(Path.Combine(_dir, "evil.txt")));

        Assert.True(LessonPackage.IsSafeRelativePath("a/b/index.html"));
        Assert.False(LessonPackage.IsSafeRelativePath("../index.html"));
        Assert.False(LessonPackage.IsSafeRelativePath("C:/x.html"));
        var pkg = new AssignmentFile(StreamIds.New(), "game.exe", 1, new string('A', 64));
        Assert.Equal("bad-package", new LessonArgs(StreamIds.New(), "x", pkg).Validate());
    }

    [Fact]
    public void Submissions_Are_Filed_By_Class()
    {
        var book = new AssignmentBook(Path.Combine(_dir, "state"), Path.Combine(_dir, "nop"));
        var args = new AssignmentArgs(StreamIds.New(), "BaiTap01", null, []);
        var record = book.Add(args, ["PC01"], " 10A1 ");
        Assert.Equal("10A1", record.ClassName);
        Assert.Equal(Path.Combine(_dir, "nop", "10A1", "BaiTap01 (" + args.Id[..6] + ")"), book.FolderOf(record));
        string temp = Path.Combine(_dir, "t-lop");
        File.WriteAllText(temp, "x");
        var (error, sub) = book.Accept("PC01", new SubmitMessage(args.Id, StreamIds.New(), "An", [F("a.txt", 1)]), [temp]);
        Assert.Null(error);
        Assert.StartsWith(Path.Combine(_dir, "nop", "10A1"), sub!.Folder);
        Assert.Equal("10A1", new AssignmentBook(Path.Combine(_dir, "state"), Path.Combine(_dir, "nop")).Get(args.Id)!.ClassName);
        Assert.Equal(Path.Combine(_dir, "nop", "Khong lop (" + args.Id[..6] + ")").Replace("Khong lop", "BaiTap01"), book.FolderOf(args));
    }

    [Fact]
    public void Book_Persists_And_Rejects_Bad_Submissions()
    {
        var book = new AssignmentBook(Path.Combine(_dir, "state"), Path.Combine(_dir, "nop"));
        var args = new AssignmentArgs(StreamIds.New(), "Bài 2", null, [], MaxSubmitMB: 1);
        book.Add(args, ["PC01"]);

        string temp = Path.Combine(_dir, "t1");
        File.WriteAllText(temp, "x");
        var msg = new SubmitMessage(args.Id, StreamIds.New(), "Trần B", [F("bai.txt", 1)]);
        var (error, record) = book.Accept("PC01", msg, [temp]);
        Assert.Null(error);
        Assert.True(File.Exists(Path.Combine(record!.Folder, "bai.txt")));

        Assert.Equal("unknown-assignment", book.Accept("PC01", msg with { AssignmentId = StreamIds.New() }, []).Error);
        Assert.Equal("too-large", book.Accept("PC01", msg with { Files = [F("big.bin", (1 << 20) + 1)] }, []).Error);
        Assert.Equal("bad-file-name", book.Accept("PC01", msg with { Files = [F("..\\..\\evil.exe")] }, []).Error);

        var reopened = new AssignmentBook(Path.Combine(_dir, "state"), Path.Combine(_dir, "nop"));
        Assert.Single(reopened.Get(args.Id)!.Submissions);
    }
}
