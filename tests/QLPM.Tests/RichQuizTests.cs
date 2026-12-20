using QLPM.Core.Classroom;

namespace QLPM.Tests;

/// <summary>Thi đủ dạng câu trên máy HS: chuyển đề, kiểm tra lệnh, chấm Đúng/Sai và trả lời ngắn, công thức.</summary>
public class RichQuizTests
{
    private static ExamPaper Paper(string tfScoring = TrueFalseScoring.Ladder) => new()
    {
        Title = "Đề",
        TrueFalseScoring = tfScoring,
        Questions =
        [
            new() { Kind = ExamQuestionKinds.Choice, Part = "PHẦN I", Text = "Tính $\\frac{1}{2}+\\frac{1}{2}$", Choices = ["0", "1", "2", "3"], Correct = [1], Points = 0.25 },
            new() { Kind = ExamQuestionKinds.TrueFalse, Part = "PHẦN II", Text = "Mạng:", Choices = ["a", "b", "c", "d"], Correct = [0, 2], Points = 1 },
            new() { Kind = ExamQuestionKinds.ShortAnswer, Part = "PHẦN III", Text = "1 KB = ? byte", Answer = "1024; 1 024", Points = 0.5 },
        ],
    };

    [Fact]
    public void ToQuiz_Keeps_Kinds_And_Validates()
    {
        var (key, warnings) = ExamLibrary.ToQuiz(Paper());
        Assert.Empty(warnings);
        Assert.Equal(3, key.Count);
        Assert.Equal(QuizKinds.TrueFalse, key[1].Question.Kind);
        Assert.Equal(QuizKinds.Short, key[2].Question.Kind);
        Assert.Empty(key[2].Question.Choices);
        Assert.All(key, k => Assert.True(k.Question.NeedsRichQuiz));
        var args = new QuizStartArgs("abc123", "Đề", key.Select(k => k.Question).ToList());
        Assert.Null(args.Validate());
    }

    [Fact]
    public void ToQuiz_Legacy_Splits_True_False_And_Drops_Short()
    {
        var (key, warnings) = ExamLibrary.ToQuiz(Paper(), legacy: true);
        Assert.Equal(1 + 4, key.Count);
        Assert.Equal(2, warnings.Count);
        Assert.All(key, k => Assert.Null(k.Question.Kind));
    }

    [Fact]
    public void Scores_True_False_Ladder_And_Short_Answer()
    {
        var (key, _) = ExamLibrary.ToQuiz(Paper());
        var answers = new Dictionary<string, List<int>>
        {
            ["q1"] = [1],
            // ý a Đúng (đúng), b Đúng (sai), c Đúng (đúng), d Sai (đúng) → 3/4 ý → 0,5 điểm theo bậc thang
            ["q2"] = [QuizKinds.TrueFalseAnswer(0, true), QuizKinds.TrueFalseAnswer(1, true), QuizKinds.TrueFalseAnswer(2, true), QuizKinds.TrueFalseAnswer(3, false)],
        };
        var texts = new Dictionary<string, string> { ["q3"] = "  1  024 " };
        var (score, max, correct) = QuizScoring.Score(key, answers, texts);
        Assert.Equal(0.25 + 0.5 + 0.5, score, 3);
        Assert.Equal(1.75, max, 3);
        Assert.Equal(2, correct);

        var (even, _, _) = QuizScoring.Score(ExamLibrary.ToQuiz(Paper(TrueFalseScoring.Even)).Key, answers, texts);
        Assert.Equal(0.25 + 0.75 + 0.5, even, 3);
    }

    [Theory]
    [InlineData("HTTPS", "https", true)]
    [InlineData("2,5", "2.5", true)]
    [InlineData("Hà Nội", "  hà   nội ", true)]
    [InlineData("1024", "1023", false)]
    [InlineData("a;b", "B", true)]
    [InlineData("1024", "", false)]
    public void Short_Answer_Matching(string accepted, string given, bool expected) => Assert.Equal(expected, QuizScoring.ShortMatches(accepted, given));

    [Fact]
    public void Sanitize_Keeps_One_Choice_Per_Statement_And_Short_Texts_Only()
    {
        var (key, _) = ExamLibrary.ToQuiz(Paper());
        var questions = key.Select(k => k.Question).ToList();
        var clean = QuizScoring.Sanitize(questions, new() { ["q2"] = [0, 1, 5, 99], ["q3"] = [0] });
        Assert.Equal([0, 5], clean["q2"]);
        Assert.False(clean.ContainsKey("q3"));
        var texts = QuizScoring.SanitizeTexts(questions, new() { ["q1"] = "x", ["q3"] = new string('9', 500) });
        Assert.Single(texts);
        Assert.Equal(QuizKinds.MaxShortAnswer, texts["q3"].Length);
        Assert.Equal("ĐS–S", QuizScoring.AnswerText(questions[1], new Dictionary<string, List<int>> { ["q2"] = [0, 3, 7] }, null));
    }

    [Fact]
    public void Validate_Rejects_Bad_Images_And_Kinds()
    {
        var q = new QuizQuestion("q1", "x", ["a", "b"], Image: Convert.ToBase64String("not an image at all"u8.ToArray()));
        Assert.Equal("bad-image", new QuizStartArgs("abc123", "t", [q]).Validate());
        Assert.Equal("bad-kind", new QuizStartArgs("abc123", "t", [new QuizQuestion("q1", "x", ["a", "b"], Kind: "weird")]).Validate());
        Assert.Equal("bad-choices", new QuizStartArgs("abc123", "t", [new QuizQuestion("q1", "x", ["a", "b"], Kind: QuizKinds.Short)]).Validate());
        Assert.Equal("bad-kind", new QuizStartArgs("abc123", "t", [new QuizQuestion("q1", "x", ["a", "b"], Kind: QuizKinds.TrueFalse)], QuizModes.Poll).Validate());
    }

    [Fact]
    public void Images_Are_Shrunk_Or_Dropped_To_Fit_One_Command()
    {
        var p = Paper();
        byte[] png = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, .. new byte[1_500_000]];
        foreach (var q in p.Questions) q.Image = png;
        var (key, warnings) = ExamLibrary.ToQuiz(p, shrinkImage: (_, max) => png[..Math.Min(png.Length, max)]);
        Assert.Empty(warnings);
        Assert.Null(new QuizStartArgs("abc123", "t", key.Select(k => k.Question).ToList()).Validate());
        var (dropped, w2) = ExamLibrary.ToQuiz(p);
        Assert.All(dropped, k => Assert.Null(k.Question.Image));
        Assert.Single(w2);
    }

    [Fact]
    public void Math_Split_And_Check()
    {
        var s = ExamMath.Split(@"Giá \$5, tính $x^2$ và $$\int_0^1 x\,dx$$ xong");
        Assert.Equal(["Giá $5, tính ", "x^2", " và ", @"\int_0^1 x\,dx", " xong"], s.Select(x => x.Text));
        Assert.True(s[3].IsDisplay);
        Assert.False(ExamMath.HasMath("giá 5$ thôi"));
        Assert.NotNull(ExamMath.Check(@"$\input{/etc/passwd}$"));
        Assert.NotNull(ExamMath.Check("$" + new string('x', ExamMath.MaxFormulaLength + 1) + "$"));
        Assert.Null(ExamMath.Check(@"$\frac{a}{b}$"));
        Assert.NotNull(ExamText.CheckQuestion(new ExamQuestion { Kind = ExamQuestionKinds.Choice, Text = @"$\write18{x}$", Choices = ["a", "b"], Correct = [0] }));
    }

    [Fact]
    public void Book_Scores_Short_Answers_From_Messages()
    {
        using var dir = new TempDir();
        var book = new QuizBook(dir.File("q"));
        var (key, _) = ExamLibrary.ToQuiz(Paper());
        var args = new QuizStartArgs("abc123", "Đề", key.Select(k => k.Question).ToList());
        book.Start(args, key, ["PC01"]);
        var ack = book.Accept("PC01", new QuizAnswerMessage("abc123", "HS", new() { ["q1"] = [1] }, true, new() { ["q3"] = "1024" }));
        Assert.NotNull(ack);
        Assert.Equal(0.75, ack!.Score!.Value, 3);
        Assert.Equal(2, book.Get("abc123")!.Results["PC01"].AnsweredCount);
        Assert.Contains("1024", QuizBook.ToCsv(book.Get("abc123")!));
    }
}
