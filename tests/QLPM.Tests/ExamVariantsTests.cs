using DocumentFormat.OpenXml.Packaging;
using QLPM.Core.Classroom;
using QLPM.Reports;

namespace QLPM.Tests;

/// <summary>Trộn mã đề, đề ngẫu nhiên từ thư viện, đọc đề AI trả về.</summary>
public class ExamVariantsTests
{
    private static ExamPaper Paper()
    {
        var p = new ExamPaper { Title = "Đề gốc", Subject = "Tin học", Grade = "10" };
        for (int i = 0; i < 8; i++)
            p.Questions.Add(new ExamQuestion
            {
                Kind = ExamQuestionKinds.Choice, Part = "PHẦN I", Text = $"Câu TN {i}", Choices = [$"đúng {i}", "sai 1", "sai 2", "sai 3"], Correct = [0],
                Level = ExamQuestion.Levels[i % 4].Code, Topic = i < 4 ? "Mạng" : "Python",
            });
        p.Questions[7].Shuffle = false;
        p.Questions.Add(new ExamQuestion { Kind = ExamQuestionKinds.TrueFalse, Part = "PHẦN II", Text = "Đ/S", Choices = ["a", "b", "c", "d"], Correct = [1], Points = 1, Level = "TH" });
        p.Questions.Add(new ExamQuestion { Kind = ExamQuestionKinds.ShortAnswer, Part = "PHẦN III", Text = "TLN", Answer = "42", Level = "VD" });
        return p;
    }

    [Fact]
    public void Codes_Keep_Answers_Parts_And_Are_Repeatable()
    {
        var paper = Paper();
        var a = ExamVariants.Make(paper, 4, 101);
        var b = ExamVariants.Make(paper, 4, 101);
        Assert.Equal(["101", "102", "103", "104"], a.Select(v => v.Code));
        // cố định qua các lần mở chương trình (in lại hôm sau vẫn khớp bảng đáp án đã phát)
        var fixedPaper = new ExamPaper { Id = "0123456789ab", Title = "Đề", Questions = Enumerable.Range(0, 8).Select(i => new ExamQuestion { Text = i.ToString() }).ToList() };
        Assert.Equal("24657031", string.Concat(ExamVariants.Make(fixedPaper, 1, 101)[0].Paper.Questions.Select(q => q.Text)));

        Assert.Equal(a.Select(v => string.Join("|", v.Paper.Questions.Select(q => q.Text + ExamVariants.Key(q)))),
                     b.Select(v => string.Join("|", v.Paper.Questions.Select(q => q.Text + ExamVariants.Key(q)))));
        Assert.True(a.Select(v => string.Join("|", v.Paper.Questions.Select(q => q.Text))).Distinct().Count() > 1);
        foreach (var v in a)
        {
            // phần giữ nguyên thứ tự, câu chỉ đổi chỗ trong phần
            Assert.Equal(paper.Questions.Select(q => q.Part), v.Paper.Questions.Select(q => q.Part));
            foreach (var q in v.Paper.Questions.Where(q => q.Kind == ExamQuestionKinds.Choice))
                Assert.StartsWith("đúng", q.Choices[q.Correct.Single()]);
            var fixedQ = v.Paper.Questions.Single(q => q.Text == "Câu TN 7");
            Assert.Equal("đúng 7", fixedQ.Choices[0]);
        }
        Assert.Equal("Câu TN 0", paper.Questions[0].Text); // đề gốc không đổi
        Assert.Equal("đúng 0", paper.Questions[0].Choices[0]);
    }

    [Fact]
    public void Word_Codes_And_Key_Table()
    {
        using var dir = new TempDir();
        var variants = ExamVariants.Make(Paper(), 3, 201);
        string path = dir.File("ma.docx"), keys = dir.File("keys.docx");
        ExamWord.Export(path, variants[0].Paper, markAnswers: false, code: "201");
        ExamWord.ExportKeyTable(keys, "Đề gốc", variants.Select(v => (v.Code, v.Paper)).ToList());
        using (var doc = WordprocessingDocument.Open(path, false)) Assert.Contains("Mã đề: 201", doc.MainDocumentPart!.Document.Body!.InnerText);
        using var k = WordprocessingDocument.Open(keys, false);
        string text = k.MainDocumentPart!.Document.Body!.InnerText;
        Assert.Contains("Mã 203", text);
        Assert.Contains("42", text);
    }

    [Fact]
    public void Random_Picks_By_Kind_Level_And_Reports_Shortage()
    {
        var other = Paper();
        other.Questions[0].Text = "Câu khác";
        var pool = ExamVariants.Pool([Paper(), Paper(), other], new ExamVariants.Filter("tin học", "", null));
        Assert.Equal(11, pool.Count); // câu trùng chỉ tính một lần
        Assert.Equal(3, ExamVariants.Available(pool, ExamQuestionKinds.Choice, "NB"));
        var result = ExamVariants.Random(pool,
            [new(ExamQuestionKinds.Choice, "NB", 2), new(ExamQuestionKinds.Choice, null, 3), new(ExamQuestionKinds.TrueFalse, null, 2)],
            new ExamPaper { Title = "Ngẫu nhiên", Subject = "Tin học" }, seed: 7);
        Assert.Equal(6, result.Paper.Questions.Count);
        Assert.Single(result.Shortages);
        Assert.Equal(5, result.Paper.Count(ExamQuestionKinds.Choice));
        Assert.Equal(6, result.Paper.Questions.Select(q => q.Text).Distinct().Count());
        Assert.True(result.Paper.Questions.Take(5).All(q => q.Kind == ExamQuestionKinds.Choice));
        Assert.StartsWith("PHẦN II", result.Paper.Questions[5].Part);
        Assert.Empty(result.Paper.Validate());

        var topics = ExamVariants.Pool([Paper()], new ExamVariants.Filter(null, null, ["Python"]));
        Assert.Equal(4, topics.Count);
        Assert.Empty(ExamVariants.Pool([Paper()], new ExamVariants.Filter("Toán", null, null)));
    }

    [Fact]
    public void Ai_Reply_Is_Parsed_Without_Fences_Or_Preamble()
    {
        string reply = """
            Dưới đây là đề đã chép:
            ```text
            PHẦN I. Trắc nghiệm

            Câu 1: Tính $\frac{1}{2} + \frac{1}{2}$
            A. 0
            *B. 1
            C. 2
            D. 3

            PHẦN III. Trả lời ngắn

            Câu 2: 2 + 2 = ?
            Trả lời: 4
            ```
            """;
        var (questions, errors) = ExamAi.ParseReply(reply);
        Assert.Empty(errors);
        Assert.Equal(2, questions.Count);
        Assert.Equal([1], questions[0].Correct);
        Assert.Contains("$\\frac{1}{2}", questions[0].Text);
        Assert.Equal("4", questions[1].Answer);
        Assert.Contains("LaTeX", ExamAi.Prompt);
    }
}
