using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using QLPM.Core.Classroom;
using QLPM.Reports;

namespace QLPM.Tests;

/// <summary>Thư viện đề: soạn văn bản 3 dạng câu, nhập/xuất Word và Excel, lưu/nhân bản/xóa, chuyển sang bài thi.</summary>
public class ExamLibraryTests : IDisposable
{
    private readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    private const string Sample = """
        PHẦN I. Câu trắc nghiệm nhiều phương án lựa chọn
        Câu 1. Hàm nào tính tổng?
        A. SUM        *B. MAX        C. AVERAGE        D. COUNT
        Câu 2: Chọn các số chẵn (0,5 điểm)
        *A. 2
        B. 3
        *C. 4
        Lời giải: 2 và 4 chia hết cho 2.

        PHẦN II. Câu trắc nghiệm đúng sai
        Câu 3. Về mạng máy tính:
        *a) Internet là mạng toàn cầu.
        b) Wi-Fi luôn cần dây cáp.
        *c) Mật khẩu mạnh có chữ, số, ký hiệu.
        d) Mọi tin trên mạng đều đúng.

        PHẦN III. Câu trắc nghiệm trả lời ngắn
        Câu 4. 1 KB bằng bao nhiêu byte?
        Trả lời: 1024; 1 024
        """;

    [Fact]
    public void Text_Parses_Three_Kinds_And_Round_Trips()
    {
        var r = ExamText.Parse(Sample);
        Assert.Empty(r.Errors);
        Assert.Equal(4, r.Questions.Count);
        var q1 = r.Questions[0];
        Assert.Equal(ExamQuestionKinds.Choice, q1.Kind);
        Assert.Equal(["SUM", "MAX", "AVERAGE", "COUNT"], q1.Choices);
        Assert.Equal([1], q1.Correct);
        Assert.Equal(0.25, q1.Points);
        Assert.StartsWith("PHẦN I.", q1.Part);
        Assert.Equal([0, 2], r.Questions[1].Correct);
        Assert.Equal(0.5, r.Questions[1].Points);
        Assert.Equal("2 và 4 chia hết cho 2.", r.Questions[1].Explanation);
        var q3 = r.Questions[2];
        Assert.Equal(ExamQuestionKinds.TrueFalse, q3.Kind);
        Assert.Equal([0, 2], q3.Correct);
        Assert.Equal(1, q3.Points);
        Assert.Equal("a Đ – b S – c Đ – d S", ExamText.AnswerText(q3));
        Assert.Equal(ExamQuestionKinds.ShortAnswer, r.Questions[3].Kind);
        Assert.Equal("1024; 1 024", r.Questions[3].Answer);
        Assert.Equal([2, 4, 11, 18], r.Lines);

        var again = ExamText.Parse(ExamText.Format(r.Questions));
        Assert.Empty(again.Errors);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(r.Questions), System.Text.Json.JsonSerializer.Serialize(again.Questions));
    }

    [Fact]
    public void Text_Reports_Missing_Answers_And_Bad_Order()
    {
        var r = ExamText.Parse("Câu 1. Hỏi?\nA. x\nC. y\n\nCâu 2. Hỏi tiếp?\nA. x\nB. y\n");
        Assert.Contains(r.Errors, e => e.Contains("không đúng thứ tự"));
        Assert.Contains(r.Errors, e => e.Contains("chưa đánh dấu đáp án"));
        Assert.Equal(2, ExamText.Parse("Câu 1. Hỏi?\nA. x\nB. y\n", requireAnswers: false).Questions[0].Choices.Count);
        Assert.Equal([1, 3], ExamText.ParseTrueFalseKey("S-Đ-S-Đ", 4));
        Assert.Equal([0, 2], ExamText.ParseTrueFalseKey("ĐSĐS", 4));
        Assert.Null(ExamText.ParseTrueFalseKey("ĐSĐ", 4));
        Assert.Equal([0, 2], ExamText.ParseChoiceKey("A,C", 4));
        Assert.Null(ExamText.ParseChoiceKey("E", 4));
    }

    [Fact]
    public void Library_Saves_Renames_Duplicates_And_Trashes()
    {
        var lib = new ExamLibrary(_dir.File("de"));
        var paper = new ExamPaper { Title = "Đề 15': Tin/8", Subject = "Tin học", Grade = "8", Questions = ExamText.Parse(Sample).Questions };
        Assert.Null(lib.Save(paper));
        Assert.Equal("Đề 15' Tin 8.qlpmexam", Path.GetFileName(paper.FilePath));
        paper.Title = "Đề giữa kỳ";
        Assert.Null(lib.Save(paper));
        Assert.Single(lib.LoadAll());
        Assert.Equal("Đề giữa kỳ.qlpmexam", Path.GetFileName(lib.LoadAll()[0].FilePath));

        var copy = lib.Duplicate(paper);
        Assert.Equal("Đề giữa kỳ (bản sao)", copy.Title);
        Assert.NotEqual(paper.Id, copy.Id);
        Assert.Null(lib.Save(copy));
        Assert.Equal("Đề giữa kỳ (bản sao 2)", lib.Duplicate(paper).Title);

        lib.Delete(copy);
        Assert.Single(lib.LoadAll());
        Assert.True(File.Exists(Path.Combine(lib.Folder, ExamLibrary.TrashFolder, "Đề giữa kỳ (bản sao).qlpmexam")));

        var (pkg, error) = ExamLibrary.ReadPackage(paper.FilePath!);
        Assert.Null(error);
        Assert.NotEqual(paper.Id, pkg!.Id);
        Assert.Equal(4, pkg.Questions.Count);
        Assert.NotNull(ExamLibrary.ReadPackage(_dir.File("khong-co.qlpmexam")).Error);
        Assert.Contains("chưa có câu hỏi", lib.Save(new ExamPaper { Title = "Trống" }));
    }

    [Fact]
    public void ToQuiz_Splits_TrueFalse_And_Drops_Short_Answers()
    {
        var paper = new ExamPaper { Title = "T", Questions = ExamText.Parse(Sample).Questions };
        var (key, warnings) = ExamLibrary.ToQuiz(paper, legacy: true); // máy HS bản cũ
        Assert.Equal(2 + 4, key.Count);
        Assert.Equal(["Đúng", "Sai"], key[2].Question.Choices);
        Assert.Equal([0], key[2].Correct);
        Assert.Equal([1], key[3].Correct);
        Assert.Equal(0.25, key[2].Question.Points);
        Assert.True(key[1].Question.Multiple);
        Assert.Equal(2, warnings.Count);
        Assert.Null(new QuizStartArgs("abc123", "T", key.Select(k => k.Question).ToList()).Validate());

        // "Dùng tổ chức thi" điền văn bản vào trang Thi: đọc lại phải ra đúng câu, đáp án và điểm
        var back = QuizText.Parse(QuizText.Format(key), requireAnswers: true);
        Assert.Empty(back.Errors);
        Assert.Equal(key.Select(k => (k.Question.Text, string.Join("|", k.Question.Choices), string.Join(",", k.Correct), k.Question.Points)),
                     back.Questions.Select(k => (k.Question.Text, string.Join("|", k.Question.Choices), string.Join(",", k.Correct), k.Question.Points)));
    }

    [Fact]
    public void Excel_Template_Round_Trips_And_Reads_Headers_By_Name()
    {
        string path = _dir.File("mau.xlsx");
        ExamExcel.Export(path, null);
        var r = ExamExcel.Import(path);
        Assert.Null(r.Error);
        var sample = ExamExcel.SamplePaper();
        Assert.Equal(sample.Title, r.Paper!.Title);
        Assert.Equal("Tin học", r.Paper.Subject);
        Assert.Equal(45, r.Paper.DurationMinutes);
        Assert.Equal(sample.Questions.Count, r.Paper.Questions.Count);
        Assert.Equal([0, 2], r.Paper.Questions[2].Correct);
        Assert.Equal("1024", r.Paper.Questions[3].Answer);
        Assert.Equal("Bàn phím đưa dữ liệu vào máy tính.", r.Paper.Questions[1].Explanation);

        // cột đảo thứ tự, đáp án Đ-S-Đ-S, điểm riêng, đáp án số
        var sheet = new SheetReader.Sheet("CauHoi",
        [
            ["Tên đề", "Đề thử"],
            ["Môn học", "Tin học", "Thời gian (phút)", "30"],
            ["Đáp án đúng", "Nội dung câu hỏi", "Loại câu (TN / DS / TLN)", "Phương án A / Ý a", "Phương án B / Ý b", "Phương án C / Ý c", "Phương án D / Ý d", "Điểm riêng"],
            ["Đ-S-Đ-S", "Nhận định:", "DS", "x", "y", "z", "t", "0.5"],
            ["-1,5", "Kết quả?", "TLN", "", "", "", "", ""],
            ["E", "Sai đáp án", "TN", "a", "b", "c", "d", ""],
        ]);
        var r2 = ExamExcel.Import([sheet], null, "x");
        Assert.Equal("Đề thử", r2.Paper!.Title);
        Assert.Equal(30, r2.Paper.DurationMinutes);
        Assert.Equal(2, r2.Paper.Questions.Count);
        Assert.Equal([0, 2], r2.Paper.Questions[0].Correct);
        Assert.Equal(0.5, r2.Paper.Questions[0].Points);
        Assert.Equal("-1,5", r2.Paper.Questions[1].Answer);
        Assert.Contains(r2.Warnings, w => w.Contains("Dòng 6"));
    }

    [Fact]
    public void Word_Import_Reads_Red_And_Underlined_Answers_And_Key_Table()
    {
        string path = _dir.File("de.docx");
        using (var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            var body = new Body();
            main.Document = new Document(body);
            body.Append(P(R("ĐỀ KIỂM TRA TIN HỌC 8", bold: true)));
            body.Append(P(R("Môn: Tin học - Lớp 8 | Thời gian: 40 phút")));
            body.Append(P(R("PHẦN I. Câu trắc nghiệm nhiều phương án lựa chọn", bold: true)));
            body.Append(P(R("Câu 1. Hàm nào tính tổng?")));
            body.Append(P(R("A. SUM"), Tab(), R("B. MAX", red: true), Tab(), R("C. AVERAGE"), Tab(), R("D. COUNT")));
            body.Append(P(R("Câu 2. Thiết bị vào?")));
            body.Append(P(R("A. Màn hình")));
            body.Append(P(R("B. "), R("Bàn phím", underline: true)));
            body.Append(P(R("C. Loa")));
            body.Append(P(R("D. Máy in")));
            body.Append(P(R("Câu 3. Thiết bị ra?")));
            body.Append(P(R("A. Chuột"), Tab(), R("B. Bàn phím"), Tab(), R("C. Máy in"), Tab(), R("D. Máy quét")));
            body.Append(P(R("PHẦN II. Câu trắc nghiệm đúng sai", bold: true)));
            body.Append(P(R("Câu 4. Nhận định:")));
            body.Append(P(R("a) Đúng 1", red: true)));
            body.Append(P(R("b) Sai 1")));
            body.Append(P(R("c) Đúng 2", red: true)));
            body.Append(P(R("d) Sai 2")));
            body.Append(P(R("PHẦN III. Câu trắc nghiệm trả lời ngắn", bold: true)));
            body.Append(P(R("Câu 5. 2^11 = ?")));
            body.Append(P(R("Trả lời: "), R("2048", red: true)));
            body.Append(P(R("BẢNG ĐÁP ÁN", bold: true)));
            body.Append(new Table(Row("Câu", "1", "2", "3", "4", "5"), Row("Đáp án", "A", "B", "C", "ĐSĐS", "2048")));
            main.Document.Save();
        }
        var r = ExamWord.Import(path);
        Assert.Null(r.Error);
        var p = r.Paper!;
        Assert.Equal("ĐỀ KIỂM TRA TIN HỌC 8", p.Title);
        Assert.Equal("Tin học", p.Subject);
        Assert.Equal("8", p.Grade);
        Assert.Equal(40, p.DurationMinutes);
        Assert.Equal(5, p.Questions.Count);
        Assert.Equal([0], p.Questions[0].Correct); // bảng đáp án thắng chữ đỏ (B), có báo
        Assert.Contains(r.Warnings, w => w.StartsWith("Câu 1:"));
        Assert.Equal([1], p.Questions[1].Correct);
        Assert.Equal([2], p.Questions[2].Correct); // chỉ có trong bảng đáp án
        Assert.Equal([0, 2], p.Questions[3].Correct);
        Assert.Equal("2048", p.Questions[4].Answer);
        Assert.Empty(p.Validate());

        // xuất ra Word (tô đỏ đáp án) rồi nhập lại được nguyên đề
        string outPath = _dir.File("xuat.docx");
        ExamWord.Export(outPath, p, markAnswers: true, keyTable: true);
        var back = ExamWord.Import(outPath);
        Assert.Null(back.Error);
        Assert.Equal(p.Questions.Select(ExamText.AnswerText), back.Paper!.Questions.Select(ExamText.AnswerText));

        string template = _dir.File("mau.docx");
        ExamWord.Export(template, null);
        Assert.Equal(4, ExamWord.Import(template).Paper!.Questions.Count);
    }

    /// <summary>Kiểu file mẫu giáo viên hay dùng: dòng hướng dẫn trước PHẦN I, phương án cùng dòng cách bằng dấu cách (không Tab),
    /// "Trả lời:" tô đỏ cả dòng, không có bảng đáp án; câu chưa tô vẫn được nạp (báo thiếu đáp án) để chọn trong cửa sổ Nhập đề.</summary>
    [Fact]
    public void Word_Import_Handles_Space_Separated_Options_And_Unmarked_Questions()
    {
        string path = _dir.File("mau-gv.docx");
        using (var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            var body = new Body();
            main.Document = new Document(body);
            body.Append(P(R("ĐỀ ÔN TẬP TIN HỌC", bold: true)));
            body.Append(P(R("Môn: Tin học - Lớp 7   |   Thời gian: 15 phút")));
            body.Append(P(R("(Hướng dẫn: đáp án đúng tô màu đỏ hoặc gạch chân)")));
            body.Append(P(R("PHẦN I. Câu trắc nghiệm nhiều phương án lựa chọn", bold: true)));
            body.Append(P(R("Câu 1. Phím nào xóa ký tự bên trái con trỏ?")));
            body.Append(P(R("A. Delete        "), R("B. Backspace        ", red: true, underline: true), R("C. Enter        "), R("D. Shift")));
            body.Append(P(R("Câu 2. Đơn vị nhỏ nhất của thông tin?")));
            body.Append(P(R("A. Byte")));
            body.Append(P(R("B. Bit")));
            body.Append(P(R("PHẦN III. Câu trắc nghiệm trả lời ngắn", bold: true)));
            body.Append(P(R("Câu 3. 1 KB bằng bao nhiêu byte?")));
            body.Append(P(R("Trả lời: 1024", bold: true, red: true)));
            main.Document.Save();
        }
        var r = ExamWord.Import(path);
        Assert.Null(r.Error);
        var p = r.Paper!;
        Assert.Equal(("Tin học", "7", 15), (p.Subject, p.Grade, p.DurationMinutes));
        Assert.Equal(3, p.Questions.Count);
        Assert.Equal(["Delete", "Backspace", "Enter", "Shift"], p.Questions[0].Choices);
        Assert.Equal([1], p.Questions[0].Correct);
        Assert.Empty(p.Questions[1].Correct);
        Assert.NotNull(ExamText.CheckQuestion(p.Questions[1]));
        Assert.Contains(r.Warnings, w => w.StartsWith("Câu 2:"));
        Assert.Equal("1024", p.Questions[2].Answer);
    }

    private static Paragraph P(params OpenXmlElement[] runs) => new(runs);
    private static Run Tab() => new(new TabChar());

    private static Run R(string text, bool bold = false, bool red = false, bool underline = false)
    {
        var rp = new RunProperties();
        if (bold) rp.Append(new Bold());
        if (red) rp.Append(new Color { Val = "FF0000" });
        if (underline) rp.Append(new Underline { Val = UnderlineValues.Single });
        return new Run(rp, new Text(text) { Space = SpaceProcessingModeValues.Preserve });
    }

    private static TableRow Row(params string[] cells) => new(cells.Select(c => new TableCell(new Paragraph(new Run(new Text(c))))));
}
