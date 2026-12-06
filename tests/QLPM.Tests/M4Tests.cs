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
