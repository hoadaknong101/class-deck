using DocumentFormat.OpenXml.Packaging;
using QLPM.Core.Classroom;
using QLPM.Reports;

namespace QLPM.Tests;

/// <summary>Dạng câu thêm: nhiều đáp án đúng, điền khuyết, sắp xếp, nối cột, phân loại – soạn văn bản, thi, chấm, Word/Excel.</summary>
public class NewKindsTests
{
    private const string Text = """
        Câu 1: Thiết bị nào là thiết bị vào?
        Dạng: nhiều đáp án
        *A. Bàn phím
        B. Loa
        C. Máy in
        D. Màn hình

        Câu 2: Thủ đô Việt Nam là [[Hà Nội]], 1 KB = [[1024;1 024]] byte.

        Câu 3: Sắp xếp các bước khởi động máy tính
        Dạng: sắp xếp
        - Bật nguồn
        - Kiểm tra phần cứng
        - Nạp hệ điều hành

        Câu 4: Nối thiết bị với chức năng
        Dạng: nối cột
        - Bàn phím = Nhập dữ liệu
        - Màn hình = Hiển thị
        - = Lưu điện

        Câu 5: Phân loại
        Dạng: phân loại
        Nhóm: Phần cứng | Phần mềm
        - Chuột = Phần cứng
        - Word = Phần mềm
        - RAM = Phần cứng
        """;

    private static List<ExamQuestion> Parse()
    {
        var r = ExamText.Parse(Text);
        Assert.Empty(r.Errors);
        return r.Questions;
    }

    [Fact]
    public void Text_Format_Round_Trips()
    {
        var q = Parse();
        Assert.Equal([ExamQuestionKinds.Multi, ExamQuestionKinds.Fill, ExamQuestionKinds.Order, ExamQuestionKinds.Match, ExamQuestionKinds.Group], q.Select(x => x.Kind));
        Assert.Equal(["Hà Nội", "1024;1 024"], ExamText.Blanks(q[1].Text));
        Assert.Equal(3, q[2].Choices.Count);
        Assert.Equal(["Nhập dữ liệu", "Hiển thị", "Lưu điện"], q[3].Options);
        Assert.Equal([0, 1], q[3].Correct);
        Assert.Equal([0, 1, 0], q[4].Correct);
        Assert.Equal(0.5, q[2].Points);
        var again = ExamText.Parse(ExamText.Format(q));
        Assert.Empty(again.Errors);
        Assert.Equal(q.Select(x => x.Kind + string.Join("|", x.Choices) + string.Join("|", x.Options) + string.Join(",", x.Correct)),
                     again.Questions.Select(x => x.Kind + string.Join("|", x.Choices) + string.Join("|", x.Options) + string.Join(",", x.Correct)));
    }

    [Fact]
    public void Checks_Catch_Incomplete_Questions()
    {
        Assert.NotNull(ExamText.CheckQuestion(new ExamQuestion { Kind = ExamQuestionKinds.Fill, Text = "không có chỗ trống" }));
        Assert.NotNull(ExamText.CheckQuestion(new ExamQuestion { Kind = ExamQuestionKinds.Match, Text = "x", Choices = ["a", "b"], Options = ["1", "2"], Correct = [0] }));
        Assert.NotNull(ExamText.CheckQuestion(new ExamQuestion { Kind = ExamQuestionKinds.Order, Text = "x", Choices = ["a", "a"] }));
        Assert.Null(ExamText.CheckQuestion(new ExamQuestion { Kind = ExamQuestionKinds.Group, Text = "x", Choices = ["a", "b"], Options = ["1", "2"], Correct = [1, 0] }));
    }

    [Fact]
    public void Quiz_Hides_Answers_And_Scores_Each_Kind()
    {
        var paper = new ExamPaper { Title = "Đề", Questions = Parse() };
        var (key, warnings) = ExamLibrary.ToQuiz(paper);
        Assert.Empty(warnings);
        var questions = key.Select(k => k.Question).ToList();
        Assert.Null(new QuizStartArgs("abc123", "Đề", questions).Validate());
        Assert.True(questions[0].Multiple);
        Assert.DoesNotContain("Hà Nội", questions[1].Text);
        Assert.Equal(2, questions[1].BlankCount);
        Assert.NotEqual(paper.Questions[2].Choices, questions[2].Choices); // đã xáo
        Assert.Equal(3, questions[3].Options!.Count);

        // HS làm: câu 1 đúng, câu 2 đúng 1/2 chỗ, câu 3 đúng thứ tự, câu 4 đúng 1/2, câu 5 đúng hết
        var order = key[2].Correct;
        var matchKey = key[3].Correct;
        var answers = new Dictionary<string, List<int>>
        {
            ["q1"] = [0], ["q3"] = [.. order], ["q4"] = [matchKey[0], (matchKey[1] + 1) % 3], ["q5"] = [0, 1, 0],
        };
        var texts = new Dictionary<string, string> { ["q2"] = " hà nội \n1000" };
        var clean = QuizScoring.Sanitize(questions, answers);
        var cleanTexts = QuizScoring.SanitizeTexts(questions, texts);
        var (score, max, correct) = QuizScoring.Score(key, clean, cleanTexts);
        Assert.Equal(0.25 + 0.25 + 0.5 + 0.25 + 0.5, score, 3);
        Assert.Equal(0.25 + 0.5 * 4, max, 3);
        Assert.Equal(3, correct);
        Assert.Equal(5, QuizScoring.Answered(clean, cleanTexts));

        // thứ tự không phải hoán vị và chỉ số ngoài phạm vi bị bỏ
        var bad = QuizScoring.Sanitize(questions, new() { ["q3"] = [0, 0, 1], ["q4"] = [9, -1] });
        Assert.False(bad.ContainsKey("q3"));
        Assert.False(bad.ContainsKey("q4"));
        Assert.Contains("→", QuizScoring.AnswerText(questions[2], clean, null));
    }

    [Fact]
    public void Legacy_Machines_Skip_New_Kinds()
    {
        var (key, warnings) = ExamLibrary.ToQuiz(new ExamPaper { Title = "Đề", Questions = Parse() }, legacy: true);
        Assert.Single(key);
        Assert.Single(warnings);
    }

    [Fact]
    public void Word_And_Excel_Round_Trip()
    {
        using var dir = new TempDir();
        var paper = new ExamPaper { Title = "Dạng mới", Subject = "Tin học", Questions = Parse() };
        string docx = dir.File("de.docx"), xlsx = dir.File("de.xlsx"), plain = dir.File("hs.docx");
        ExamWord.Export(docx, paper, markAnswers: true, keyTable: true);
        ExamWord.Export(plain, paper, markAnswers: false);
        using (var d = WordprocessingDocument.Open(plain, false))
        {
            string t = d.MainDocumentPart!.Document.Body!.InnerText;
            Assert.DoesNotContain("[[", t);
            Assert.Contains("Thứ tự đúng", t);
        }
        var word = ExamWord.Import(docx);
        Assert.NotNull(word.Paper);
        Assert.Equal(paper.Questions.Select(q => q.Kind), word.Paper!.Questions.Select(q => q.Kind));
        Assert.Equal([0, 1, 0], word.Paper.Questions[4].Correct);

        ExamExcel.Export(xlsx, paper);
        var excel = ExamExcel.Import(xlsx);
        Assert.NotNull(excel.Paper);
        Assert.Equal(paper.Questions.Select(q => q.Kind), excel.Paper!.Questions.Select(q => q.Kind));
        Assert.Equal(paper.Questions[3].Options, excel.Paper.Questions[3].Options);
    }

    [Fact]
    public void Printed_Exam_Does_Not_Give_Away_Match_And_Order_Answers()
    {
        var match = new ExamQuestion { Kind = ExamQuestionKinds.Match, Text = "Nối", Choices = ["1", "2", "3"], Options = ["một", "hai", "ba"], Correct = [0, 1, 2] };
        var order = new ExamQuestion { Kind = ExamQuestionKinds.Order, Text = "Sắp xếp", Choices = ["x", "y", "z"] };
        for (int n = 1; n <= 40; n++)
        {
            var right = ExamPrint.Options(match, n);
            Assert.Equal([0, 1, 2], right.Order());
            Assert.NotEqual("1a 2b 3c", ExamWord.KeyText(match, n));
            // bảng đáp án chỉ đúng dòng đã in
            foreach (var pair in ExamWord.KeyText(match, n).Split(' '))
                Assert.Equal(match.Correct[pair[0] - '1'], right[pair[1] - 'a']);
            Assert.NotEqual([0, 1, 2], ExamPrint.Items(order, n));
        }
    }

    [Fact]
    public void Printed_Match_And_Group_Draw_Formulas()
    {
        const string formula = "\\frac{41}{43}"; // chỉ đề này dùng, để không ảnh hưởng test xuất Word chạy song song
        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        var old = ExamWord.MathRenderer;
        ExamWord.MathRenderer = latex => latex == formula ? png : old?.Invoke(latex);
        try
        {
            using var dir = new TempDir();
            string f = "$" + formula + "$";
            var paper = new ExamPaper
            {
                Title = "Công thức",
                Questions =
                [
                    new() { Kind = ExamQuestionKinds.Match, Text = "Nối", Choices = [f, "2"], Options = ["một", f], Correct = [0, 1] },
                    new() { Kind = ExamQuestionKinds.Group, Text = "Xếp", Choices = ["x", "y"], Options = [f, "khác"], Correct = [0, 1] },
                ],
            };
            string path = dir.File("de.docx");
            ExamWord.Export(path, paper, markAnswers: false);
            using var d = WordprocessingDocument.Open(path, false);
            var body = d.MainDocumentPart!.Document!.Body!;
            Assert.DoesNotContain("frac", body.InnerText);
            Assert.Equal(3, body.Descendants<DocumentFormat.OpenXml.Wordprocessing.Drawing>().Count());

            // bản đáp án: hai vế nối cột, dòng tên nhóm và nhóm của từng mục
            string keyPath = dir.File("dap-an.docx");
            ExamWord.Export(keyPath, paper, markAnswers: true);
            using var k = WordprocessingDocument.Open(keyPath, false);
            var keyBody = k.MainDocumentPart!.Document!.Body!;
            Assert.DoesNotContain("frac", keyBody.InnerText);
            Assert.Equal(4, keyBody.Descendants<DocumentFormat.OpenXml.Wordprocessing.Drawing>().Count());
        }
        finally { ExamWord.MathRenderer = old; }
    }

    [Fact]
    public void Random_And_Codes_Handle_New_Kinds()
    {
        var paper = new ExamPaper { Title = "Đề", Subject = "Tin", Questions = Parse() };
        var pool = ExamVariants.Pool([paper], new ExamVariants.Filter(null, null, null));
        var r = ExamVariants.Random(pool, [new(ExamQuestionKinds.Match, null, 1), new(ExamQuestionKinds.Fill, null, 1)], new ExamPaper { Title = "N" }, 1);
        Assert.Equal(2, r.Paper.Questions.Count);
        Assert.Empty(r.Paper.Validate());
        var codes = ExamVariants.Make(paper, 2);
        Assert.All(codes, c => Assert.Empty(c.Paper.Validate()));
    }
}
