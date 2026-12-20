using QLPM.Core.Classroom;

namespace QLPM.Tests;

/// <summary>Phần lõi của trình soạn đề: chuỗi đáp án, cách chấm câu Đúng/Sai, mức độ, dòng tổng, thùng rác.</summary>
public class ExamEditorTests : IDisposable
{
    private readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    private static List<ExamQuestion> Paper() =>
    [
        new() { Kind = ExamQuestionKinds.Choice, Text = "c1", Choices = ["a", "b", "c", "d"], Points = 0.25 },
        new() { Kind = ExamQuestionKinds.Choice, Text = "c2", Choices = ["a", "b", "c", "d"], Points = 0.25 },
        new() { Kind = ExamQuestionKinds.TrueFalse, Text = "c3", Choices = ["a", "b", "c", "d"], Points = 1 },
        new() { Kind = ExamQuestionKinds.ShortAnswer, Text = "c4", Points = 0.5 },
    ];

    [Fact]
    public void Answer_String_Numbered()
    {
        var qs = Paper();
        var (applied, errors) = ExamText.ApplyAnswerString(qs, "1B 2C 3ĐSĐS 4.2048");
        Assert.Equal(4, applied);
        Assert.Empty(errors);
        Assert.Equal([1], qs[0].Correct);
        Assert.Equal([2], qs[1].Correct);
        Assert.Equal([0, 2], qs[2].Correct);
        Assert.Equal("2048", qs[3].Answer);
    }

    [Fact]
    public void Answer_String_Compact_Letters_Fill_Choice_Questions()
    {
        var qs = Paper();
        var (applied, _) = ExamText.ApplyAnswerString(qs, "DA");
        Assert.Equal(2, applied);
        Assert.Equal([3], qs[0].Correct);
        Assert.Equal([0], qs[1].Correct);
        Assert.Empty(qs[2].Correct);
    }

    [Fact]
    public void Answer_String_Reports_Bad_Parts()
    {
        var qs = Paper();
        var (applied, errors) = ExamText.ApplyAnswerString(qs, "Câu 1: B; Câu 9: A");
        Assert.Equal(1, applied);
        Assert.NotEmpty(errors);
        Assert.Equal(0, ExamText.ApplyAnswerString(Paper(), "   ").Applied);
    }

    [Theory]
    [InlineData(TrueFalseScoring.Ladder, 0, 0)]
    [InlineData(TrueFalseScoring.Ladder, 1, 0.1)]
    [InlineData(TrueFalseScoring.Ladder, 2, 0.25)]
    [InlineData(TrueFalseScoring.Ladder, 3, 0.5)]
    [InlineData(TrueFalseScoring.Ladder, 4, 1)]
    [InlineData(TrueFalseScoring.Even, 1, 0.25)]
    [InlineData(TrueFalseScoring.Even, 3, 0.75)]
    public void True_False_Scoring(string mode, int right, double expected) =>
        Assert.Equal(expected, TrueFalseScoring.Score(mode, right, 4, 1), 3);

    [Fact]
    public void True_False_Ladder_Falls_Back_To_Even_When_Not_Four_Statements() =>
        Assert.Equal(0.67, TrueFalseScoring.Score(TrueFalseScoring.Ladder, 2, 3, 1), 2);

    [Theory]
    [InlineData("Nhận biết", "NB")]
    [InlineData("thông hiểu", "TH")]
    [InlineData("vd", "VD")]
    [InlineData("Vận dụng cao", "VDC")]
    [InlineData("", null)]
    public void Levels_Normalize(string input, string? expected) => Assert.Equal(expected, ExamQuestion.NormalizeLevel(input));

    [Fact]
    public void Summary_Shows_Counts_And_Scale()
    {
        string s = ExamPaper.Summary(Paper());
        Assert.Contains("4 câu", s);
        Assert.Contains("thang 10", s);
        Assert.Equal(5, ExamPaper.ToScale10(1, 2));
    }

    [Fact]
    public void Trash_Restore_And_Purge()
    {
        var lib = new ExamLibrary(_dir.File("de"));
        var a = new ExamPaper { Title = "Đề A", Subject = "Tin học", Questions = [new() { Kind = ExamQuestionKinds.Choice, Text = "x", Choices = ["1", "2"], Correct = [0] }] };
        var b = a.Clone();
        b.Id = Guid.NewGuid().ToString("N");
        b.Title = "Đề B";
        Assert.Null(lib.Save(a));
        Assert.Null(lib.Save(b));
        lib.Delete(a);
        lib.Delete(b);
        Assert.Empty(lib.LoadAll());
        var trash = lib.LoadTrash();
        Assert.Equal(2, trash.Count);
        lib.Restore(trash.First(t => t.Paper.Title == "Đề A").Paper);
        Assert.Equal(["Đề A"], lib.LoadAll().Select(p => p.Title));
        lib.Purge(lib.LoadTrash().Single().Paper);
        Assert.Empty(lib.LoadTrash());
        Assert.Single(lib.LoadAll());
    }
}
