using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using QLPM.Core.Classroom;
using M = DocumentFormat.OpenXml.Math;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;

namespace QLPM.Reports;

/// <summary>
/// Nhập/xuất đề Word (.docx). Đề viết như đề giấy:
/// tiêu đề (dòng đậm đầu tiên), "Môn: Tin học - Lớp 8 | Thời gian: 45 phút", "PHẦN I/II/III …", "Câu N. …",
/// phương án "A. …" (nhiều phương án trên một dòng cách nhau bằng Tab/khoảng trắng), ý "a) …", "Trả lời: …", "Lời giải: …".
/// Đáp án đúng: chữ ĐỎ hoặc GẠCH CHÂN (một phần dòng cũng được), dấu * như soạn văn bản, hoặc "BẢNG ĐÁP ÁN" cuối đề
/// (dòng "Câu | 1 | 2 …", dòng "Đáp án | B | ĐSĐS | 2048 …"; bảng thắng khi khác định dạng, có báo).
/// Ảnh trong câu được giữ (ảnh đầu tiên của câu); công thức (OMML) lấy dạng chữ.
/// </summary>
public static partial class ExamWord
{
    public sealed record ImportResult(ExamPaper? Paper, List<string> Warnings, string? Error);

    [GeneratedRegex(@"M[ôo]n\s*(?:h[ọo]c)?\s*[:：]\s*(.+?)\s*(?:$|[\-–|]\s*(?:L[ớo]p|Kh[ốo]i)|\|)", RegexOptions.IgnoreCase)]
    private static partial Regex SubjectMeta();
    [GeneratedRegex(@"(?:L[ớo]p|Kh[ốo]i)\s*[:：]?\s*([0-9A-Za-z/\.]+)", RegexOptions.IgnoreCase)]
    private static partial Regex GradeMeta();
    [GeneratedRegex(@"Th[ờo]i gian(?: l[àa]m b[àa]i)?\s*[:：]?\s*(\d{1,3})\s*ph", RegexOptions.IgnoreCase)]
    private static partial Regex TimeMeta();
    [GeneratedRegex(@"^\s*(?:Câu|Cau|Question)\s*\d+|^\s*(?:PHẦN|Phần|PART)\s+([IVX]+|\d+)\b", RegexOptions.IgnoreCase)]
    private static partial Regex StartOfBody();
    /// <summary>Mốc phương án/ý trong dòng: đầu dòng hoặc sau khoảng trắng/Tab.</summary>
    [GeneratedRegex(@"(?:^\s*|\t\s*|\s{2,})(\*?)([A-Ha-h])\s*([\.\)])\s+")]
    private static partial Regex OptionMarker();
    [GeneratedRegex(@"^\s*(\*?)([A-Ha-h])\s*[\.\)]\s+")]
    private static partial Regex OptionStart();
    [GeneratedRegex(@"^\s*(?:BẢNG ĐÁP ÁN|Bảng đáp án|ĐÁP ÁN|Đáp án)\s*:?\s*$")]
    private static partial Regex KeyHeading();

    /// <summary>Một dòng chữ kèm đánh dấu từng ký tự (đỏ/gạch chân) và ảnh.</summary>
    private sealed class Line
    {
        public StringBuilder Text = new();
        public List<bool> Marked = [];
        public bool Bold;
        public List<byte[]> Images = [];
        public void Append(string s, bool marked)
        {
            Text.Append(s);
            for (int i = 0; i < s.Length; i++) Marked.Add(marked);
        }
    }

    public static ImportResult Import(string path)
    {
        try
        {
            using var doc = WordprocessingDocument.Open(path, false);
            return Import(doc, Path.GetFileNameWithoutExtension(path));
        }
        catch (Exception ex) when (ex is OpenXmlPackageException or InvalidDataException or IOException or FileFormatException or UnauthorizedAccessException)
        {
            return new ImportResult(null, [], "Không đọc được file Word (.docx): " + ex.Message);
        }
    }

    public static ImportResult Import(WordprocessingDocument doc, string fallbackTitle)
    {
        var body = doc.MainDocumentPart?.Document?.Body;
        if (body is null) return new ImportResult(null, [], "File Word trống.");
        var warnings = new List<string>();
        var lines = new List<Line>();
        var keyTables = new List<Table>();
        bool afterKeyHeading = false;
        foreach (var el in body.Elements())
        {
            if (el is Paragraph p)
            {
                var line = ReadParagraph(p, doc.MainDocumentPart!);
                if (KeyHeading().IsMatch(line.Text.ToString())) { afterKeyHeading = true; continue; }
                lines.Add(line);
            }
            else if (el is Table t)
            {
                if (afterKeyHeading || LooksLikeKeyTable(t)) { keyTables.Add(t); continue; }
                foreach (var cp in t.Descendants<Paragraph>()) lines.Add(ReadParagraph(cp, doc.MainDocumentPart!));
            }
        }

        // tiêu đề + thông tin đề: phần trước "PHẦN …"/"Câu 1"
        var paper = new ExamPaper { Title = fallbackTitle };
        int startBody = lines.FindIndex(l => StartOfBody().IsMatch(l.Text.ToString()));
        if (startBody < 0) return new ImportResult(null, [], "Không thấy câu hỏi nào (mỗi câu bắt đầu bằng \"Câu 1.\", \"Câu 2.\"…). Bấm \"Xuất Word mẫu\" để xem mẫu.");
        bool titled = false;
        for (int i = 0; i < startBody; i++)
        {
            string s = lines[i].Text.ToString().Trim();
            if (s.Length == 0) continue;
            bool meta = false;
            if (SubjectMeta().Match(s) is { Success: true } ms) { paper.Subject = ms.Groups[1].Value.Trim(); meta = true; }
            if (meta && GradeMeta().Match(s) is { Success: true } mg) paper.Grade = mg.Groups[1].Value.Trim();
            if (TimeMeta().Match(s) is { Success: true } mt) { paper.DurationMinutes = int.Parse(mt.Groups[1].Value, CultureInfo.InvariantCulture); meta = true; }
            if (!meta && !titled && lines[i].Bold && s.Length <= 150) { paper.Title = s; titled = true; }
        }

        // phần thân → văn bản soạn đề (thêm * trước phương án/ý được tô đỏ hoặc gạch chân)
        var text = new StringBuilder();
        var imageAtLine = new List<(int Line, byte[] Image)>();
        int lineNo = 0;
        foreach (var line in lines.Skip(startBody))
        {
            lineNo++;
            text.Append(MarkOptions(line)).Append('\n');
            foreach (var img in line.Images) imageAtLine.Add((lineNo, img));
        }
        var parsed = ExamText.Parse(text.ToString(), requireAnswers: false);
        warnings.AddRange(parsed.Errors);
        paper.Questions = parsed.Questions;

        for (int i = 0; i < paper.Questions.Count; i++)
        {
            var q = paper.Questions[i];
            // câu trả lời ngắn: "Trả lời:" là đáp án; khi trả lời nằm trong câu (đỏ/đậm) không cần dấu *
            if (q.Kind == ExamQuestionKinds.ShortAnswer && q.Answer is { } a) q.Answer = string.Join(";", a.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        }
        foreach (var (at, img) in imageAtLine)
        {
            int qi = parsed.Lines.FindLastIndex(l => l <= at);
            if (qi < 0) continue;
            if (paper.Questions[qi].Image is null && img.Length <= ExamText.MaxImageBytes && ExamText.IsImage(img)) paper.Questions[qi].Image = img;
            else warnings.Add($"Câu {qi + 1}: có nhiều ảnh hoặc ảnh không hỗ trợ (chỉ giữ ảnh PNG/JPG/GIF/BMP đầu tiên, tối đa 2 MB).");
        }

        foreach (var table in keyTables) ApplyKeyTable(table, paper.Questions, warnings);

        for (int i = 0; i < paper.Questions.Count; i++)
            if (ExamText.CheckQuestion(paper.Questions[i]) is { } e) warnings.Add($"Câu {i + 1}: {e}");
        if (paper.Questions.Count == 0) return new ImportResult(null, warnings, "Không đọc được câu hỏi nào.");
        if (paper.Title.Length > 150) paper.Title = paper.Title[..150];
        return new ImportResult(paper, warnings, null);
    }

    private static Line ReadParagraph(Paragraph p, MainDocumentPart main)
    {
        var line = new Line();
        bool anyText = false, allBold = true;
        bool paraBold = p.ParagraphProperties?.ParagraphMarkRunProperties?.GetFirstChild<Bold>() is { } pb && pb.Val?.Value != false;
        foreach (var el in p.Descendants())
        {
            switch (el)
            {
                case Run run when run.Parent is not M.OfficeMath && run.Ancestors<M.OfficeMath>().FirstOrDefault() is null:
                    var rp = run.RunProperties;
                    bool marked = IsMarked(rp);
                    bool bold = rp?.Bold is { } b ? b.Val?.Value != false : paraBold;
                    foreach (var child in run.ChildElements)
                    {
                        switch (child)
                        {
                            case Text t:
                                line.Append(t.Text, marked);
                                if (t.Text.Trim().Length > 0) { anyText = true; allBold &= bold; }
                                break;
                            case TabChar: line.Append("\t", false); break;
                            case Break: line.Append(" ", false); break;
                            case Drawing d: AddImages(d, main, line); break;
                        }
                    }
                    break;
                case M.OfficeMath math when math.Ancestors<M.OfficeMath>().FirstOrDefault() is null:
                    line.Append(string.Concat(math.Descendants<M.Text>().Select(t => t.Text)), false);
                    anyText = true;
                    break;
                case DocumentFormat.OpenXml.Vml.ImageData img when img.RelationshipId?.Value is { } rid:
                    if (TryImage(main, rid) is { } bytes) line.Images.Add(bytes);
                    break;
            }
        }
        line.Bold = anyText && allBold;
        return line;
    }

    private static void AddImages(Drawing d, MainDocumentPart main, Line line)
    {
        foreach (var blip in d.Descendants<A.Blip>())
            if (blip.Embed?.Value is { } rid && TryImage(main, rid) is { } bytes) line.Images.Add(bytes);
    }

    private static byte[]? TryImage(MainDocumentPart main, string rid)
    {
        try
        {
            if (main.GetPartById(rid) is not ImagePart part) return null;
            using var s = part.GetStream();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        }
        catch (Exception ex) when (ex is ArgumentException or KeyNotFoundException or IOException) { return null; }
    }

    /// <summary>Chữ đỏ (đỏ đậm như C00000 cũng tính) hoặc gạch chân.</summary>
    private static bool IsMarked(RunProperties? rp)
    {
        if (rp is null) return false;
        if (rp.Underline is { } u && u.Val?.Value != UnderlineValues.None) return true;
        if (rp.Color?.Val?.Value is { Length: 6 } hex
            && int.TryParse(hex[..2], NumberStyles.HexNumber, null, out int r)
            && int.TryParse(hex[2..4], NumberStyles.HexNumber, null, out int g)
            && int.TryParse(hex[4..], NumberStyles.HexNumber, null, out int b))
            return r >= 0xB0 && g <= 0x60 && b <= 0x60;
        return false;
    }

    /// <summary>Dòng phương án/ý: thêm * trước mốc nào có chữ được đánh dấu trong phần của nó.</summary>
    private static string MarkOptions(Line line)
    {
        string s = line.Text.ToString();
        if (!OptionStart().IsMatch(s)) return s;
        // chỉ nhận các mốc nối tiếp A, B, C… (hoặc a, b, c…) để "Vitamin C. …" trong thân phương án không bị coi là mốc
        var markers = new List<Match>();
        foreach (Match m in OptionMarker().Matches(s))
        {
            char letter = m.Groups[2].Value[0];
            if (markers.Count == 0 ? m.Index == 0 : letter == markers[^1].Groups[2].Value[0] + 1) markers.Add(m);
        }
        if (markers.Count == 0) return s;
        var sb = new StringBuilder(s);
        for (int i = markers.Count - 1; i >= 0; i--)
        {
            var m = markers[i];
            if (m.Groups[1].Value == "*") continue;
            int from = m.Index, to = i + 1 < markers.Count ? markers[i + 1].Index : s.Length;
            bool marked = false;
            for (int k = from; k < to && !marked; k++) marked = !char.IsWhiteSpace(s[k]) && k < line.Marked.Count && line.Marked[k];
            if (marked) sb.Insert(m.Groups[2].Index, '*');
        }
        return sb.ToString();
    }

    private static bool LooksLikeKeyTable(Table t)
    {
        var rows = t.Elements<TableRow>().ToList();
        if (rows.Count < 2) return false;
        string first = StudentExcel.Normalize(CellText(rows[0].Elements<TableCell>().FirstOrDefault()));
        return first is "cau" or "cau hoi" && rows.Skip(1).Any(r => StudentExcel.Normalize(CellText(r.Elements<TableCell>().FirstOrDefault())).StartsWith("dap an", StringComparison.Ordinal));
    }

    private static string CellText(TableCell? c) => c is null ? "" : string.Join(" ", c.Descendants<Paragraph>().Select(p => string.Concat(p.Descendants<Text>().Select(t => t.Text)))).Trim();

    /// <summary>Bảng đáp án: các cặp dòng "Câu | 1 | 2 …" / "Đáp án | B | ĐSĐS …" (bảng dài có thể lặp nhiều cặp).</summary>
    private static void ApplyKeyTable(Table t, List<ExamQuestion> questions, List<string> warnings)
    {
        var rows = t.Elements<TableRow>().Select(r => r.Elements<TableCell>().Select(CellText).ToList()).ToList();
        for (int r = 0; r + 1 < rows.Count; r++)
        {
            if (StudentExcel.Normalize(rows[r].FirstOrDefault() ?? "") is not ("cau" or "cau hoi")) continue;
            var answers = rows[r + 1];
            if (!StudentExcel.Normalize(answers.FirstOrDefault() ?? "").StartsWith("dap an", StringComparison.Ordinal)) continue;
            for (int c = 1; c < rows[r].Count && c < answers.Count; c++)
            {
                if (!int.TryParse(rows[r][c].Trim().TrimEnd('.'), out int n) || n < 1 || n > questions.Count) continue;
                string a = answers[c].Trim();
                if (a.Length == 0) continue;
                var q = questions[n - 1];
                switch (q.Kind)
                {
                    case ExamQuestionKinds.Fill or ExamQuestionKinds.Order or ExamQuestionKinds.Match or ExamQuestionKinds.Group:
                        break; // đáp án nằm trong câu
                    case ExamQuestionKinds.Choice or ExamQuestionKinds.Multi:
                        if (ExamText.ParseChoiceKey(a, q.Choices.Count) is { } key) Set(q, key, n, warnings);
                        else warnings.Add($"Bảng đáp án, câu {n}: \"{a}\" không khớp phương án nào.");
                        break;
                    case ExamQuestionKinds.TrueFalse:
                        if (ExamText.ParseTrueFalseKey(a, q.Choices.Count) is { } tf) Set(q, tf, n, warnings);
                        else warnings.Add($"Bảng đáp án, câu {n}: \"{a}\" phải gồm {q.Choices.Count} ký tự Đ/S.");
                        break;
                    default:
                        string ans = string.Join(";", a.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
                        if (q.Answer is { Length: > 0 } old && !string.Equals(old, ans, StringComparison.OrdinalIgnoreCase))
                            warnings.Add($"Câu {n}: trong đề ghi trả lời \"{old}\", bảng đáp án ghi \"{ans}\"; dùng bảng đáp án.");
                        q.Answer = ans;
                        break;
                }
            }
            r++;
        }
    }

    private static void Set(ExamQuestion q, List<int> key, int n, List<string> warnings)
    {
        if (q.Correct.Count > 0 && !q.Correct.Order().SequenceEqual(key))
            warnings.Add($"Câu {n}: đáp án tô đỏ/gạch chân trong đề ({ExamText.AnswerText(q)}) khác bảng đáp án; dùng bảng đáp án.");
        q.Correct = key;
    }

    // ───────────── Xuất ─────────────

    /// <summary>
    /// Xuất đề ra .docx. <paramref name="markAnswers"/>: tô đỏ + gạch chân đáp án (bản GV, nhập lại được);
    /// <paramref name="keyTable"/>: thêm "BẢNG ĐÁP ÁN" cuối đề. Đề null = file mẫu có hướng dẫn.
    /// </summary>
    /// <summary>
    /// Vẽ công thức LaTeX thành ảnh PNG (vẽ ở 2× để nét). Console gán khi khởi động (WpfMath cần WPF); null thì công thức ghi nguyên văn $…$.
    /// </summary>
    public static Func<string, byte[]?>? MathRenderer { get; set; }

    /// <param name="code">Mã đề (in ở đầu đề), null nếu không trộn.</param>
    public static void Export(string path, ExamPaper? paper, bool markAnswers = true, bool keyTable = false, string? code = null)
    {
        bool template = paper is null;
        uint drawingId = 1000;
        paper ??= ExamExcel.SamplePaper();
        using var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = doc.AddMainDocumentPart();
        var body = new Body();
        main.Document = new Document(body);

        body.Append(Para(paper.Title.ToUpper(CultureInfo.GetCultureInfo("vi-VN")), bold: true, size: 28, center: true));
        string meta = $"Môn: {paper.Subject}" + (paper.Grade.Length > 0 ? $" - Lớp {paper.Grade}" : "") + $" | Thời gian: {paper.DurationMinutes} phút";
        body.Append(Para(meta, center: true, italic: true));
        if (code is { Length: > 0 }) body.Append(Para($"Mã đề: {code}", bold: true, center: true));
        if (template)
        {
            body.Append(Para("Hướng dẫn: mỗi câu bắt đầu bằng \"Câu N.\"; phương án A. B. C. D. (để trên một dòng cách nhau bằng Tab cũng được); " +
                             "ý đúng/sai a) b) c) d); câu trả lời ngắn ghi \"Trả lời: …\". Đáp án đúng tô ĐỎ hoặc GẠCH CHÂN (ý Đúng/Sai: tô các ý ĐÚNG), " +
                             "hoặc ghi ở BẢNG ĐÁP ÁN cuối đề. \"Lời giải: …\" để ghi lời giải (tùy chọn). Xóa đoạn hướng dẫn này trước khi dùng.", italic: true, size: 20));
        }

        string? part = null;
        int n = 0;
        foreach (var q in paper.Questions)
        {
            n++;
            if (q.Part != part && q.Part is { Length: > 0 }) body.Append(Para(q.Part, bold: true, spaceBefore: 200));
            part = q.Part;
            var head = new Paragraph(new ParagraphProperties(new SpacingBetweenLines { Before = "120", After = "40" }));
            head.Append(MakeRun($"Câu {n}. ", bold: true));
            string stem = q.Text.Replace('\n', ' ');
            if (q.Kind == ExamQuestionKinds.Fill && !markAnswers)
            {
                int blank = 0;
                stem = ExamText.BlankPattern().Replace(stem, _ => $"……({++blank})……");
            }
            AppendRich(head, main, stem, ref drawingId);
            if (Math.Abs(q.Points - ExamQuestion.DefaultPoints(q.Kind)) > 0.0001) head.Append(MakeRun($" ({ExamText.FormatPoints(q.Points)} điểm)", italic: true));
            body.Append(head);
            if (q.Image is { } img && ExamText.IsImage(img)) body.Append(ImageParagraph(main, img, n));
            if (q.Kind == ExamQuestionKinds.Multi && markAnswers && q.Correct.Count < 2) body.Append(Para("Dạng: nhiều đáp án", italic: true, size: 20));
            if (q.Kind == ExamQuestionKinds.Multi && !markAnswers) body.Append(Para("(Có thể có nhiều đáp án đúng)", italic: true, size: 22));
            if (ExamQuestionKinds.IsChoiceLike(q.Kind))
            {
                // phương án ngắn: cả 4 trên một dòng (cách bằng Tab) như đề giấy; dài thì mỗi phương án một dòng
                bool oneLine = q.Choices.All(c => c.Length <= 18) && q.Choices.Count <= 4;
                var line = new Paragraph();
                for (int i = 0; i < q.Choices.Count; i++)
                {
                    bool right = markAnswers && q.Correct.Contains(i);
                    if (!oneLine && i > 0) { body.Append(line); line = new Paragraph(); }
                    if (oneLine && i > 0) line.Append(new Run(new TabChar()), new Run(new TabChar()));
                    AppendRich(line, main, $"{(char)('A' + i)}. {q.Choices[i]}", ref drawingId, red: right);
                }
                body.Append(line);
            }
            else if (q.Kind == ExamQuestionKinds.TrueFalse)
            {
                for (int i = 0; i < q.Choices.Count; i++)
                {
                    var statement = new Paragraph();
                    AppendRich(statement, main, $"{(char)('a' + i)}) {q.Choices[i]}", ref drawingId, red: markAnswers && q.Correct.Contains(i));
                    body.Append(statement);
                }
            }
            else if (q.Kind == ExamQuestionKinds.Fill)
            {
                // bản GV giữ [[đáp án]] trong câu (nhập lại được); bản HS là chỗ chấm
            }
            else if (q.Kind is ExamQuestionKinds.Order or ExamQuestionKinds.Match or ExamQuestionKinds.Group)
            {
                AppendItems(body, main, q, n, markAnswers, ref drawingId);
            }
            else if (markAnswers)
            {
                body.Append(new Paragraph(MakeRun("Trả lời: ", bold: true), MakeRun(q.Answer ?? "", red: true, bold: true)));
            }
            else
            {
                body.Append(Para("Trả lời: ……………………"));
            }
            if (markAnswers && q.Explanation is { Length: > 0 } ex)
            {
                var explain = new Paragraph(MakeRun("Lời giải: ", italic: true));
                AppendRich(explain, main, ex, ref drawingId, italic: true);
                body.Append(explain);
            }
        }

        if (keyTable && paper.Questions.Count > 0)
        {
            body.Append(Para("BẢNG ĐÁP ÁN", bold: true, center: true, spaceBefore: 300));
            const int perRow = 10;
            var table = new Table(new TableProperties(
                new TableBorders(new TopBorder { Val = BorderValues.Single, Size = 4 }, new BottomBorder { Val = BorderValues.Single, Size = 4 },
                    new LeftBorder { Val = BorderValues.Single, Size = 4 }, new RightBorder { Val = BorderValues.Single, Size = 4 },
                    new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4 }, new InsideVerticalBorder { Val = BorderValues.Single, Size = 4 }),
                new TableWidth { Type = TableWidthUnitValues.Pct, Width = "5000" }));
            for (int start = 0; start < paper.Questions.Count; start += perRow)
            {
                var nums = new TableRow(Cell("Câu", true));
                var keys = new TableRow(Cell("Đáp án", true));
                for (int i = start; i < Math.Min(start + perRow, paper.Questions.Count); i++)
                {
                    var q = paper.Questions[i];
                    nums.Append(Cell((i + 1).ToString(CultureInfo.InvariantCulture), true));
                    keys.Append(Cell(KeyText(q, i + 1), false));
                }
                table.Append(nums, keys);
            }
            body.Append(table);
        }
        body.Append(new SectionProperties(new PageMargin { Top = 1134, Bottom = 1134, Left = 1418, Right = 1134 }));
        main.Document.Save();
    }

    /// <summary>Bảng đáp án các mã đề: mỗi dòng một câu, mỗi cột một mã đề (in cho GV chấm / đối chiếu).</summary>
    public static void ExportKeyTable(string path, string title, IReadOnlyList<(string Code, ExamPaper Paper)> variants)
    {
        using var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = doc.AddMainDocumentPart();
        var body = new Body();
        main.Document = new Document(body);
        body.Append(Para("BẢNG ĐÁP ÁN CÁC MÃ ĐỀ", bold: true, size: 28, center: true));
        body.Append(Para(title, center: true, italic: true));
        int rows = variants.Count == 0 ? 0 : variants.Max(v => v.Paper.Questions.Count);
        // nhiều mã đề: chia thành từng bảng tối đa 8 mã cho vừa khổ giấy
        for (int start = 0; start < variants.Count; start += 8)
        {
            var group = variants.Skip(start).Take(8).ToList();
            var table = new Table(new TableProperties(
                new TableBorders(new TopBorder { Val = BorderValues.Single, Size = 4 }, new BottomBorder { Val = BorderValues.Single, Size = 4 },
                    new LeftBorder { Val = BorderValues.Single, Size = 4 }, new RightBorder { Val = BorderValues.Single, Size = 4 },
                    new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4 }, new InsideVerticalBorder { Val = BorderValues.Single, Size = 4 }),
                new TableWidth { Type = TableWidthUnitValues.Pct, Width = "5000" }));
            var head = new TableRow(Cell("Câu", true));
            foreach (var v in group) head.Append(Cell("Mã " + v.Code, true));
            table.Append(head);
            for (int i = 0; i < rows; i++)
            {
                var row = new TableRow(Cell((i + 1).ToString(CultureInfo.InvariantCulture), true));
                foreach (var v in group) row.Append(Cell(i < v.Paper.Questions.Count ? KeyText(v.Paper.Questions[i], i + 1) : "", false));
                table.Append(row);
            }
            body.Append(new Paragraph(), table);
        }
        body.Append(new SectionProperties(new PageMargin { Top = 1134, Bottom = 1134, Left = 1418, Right = 1134 }));
        main.Document.Save();
    }

    /// <summary>
    /// Sắp xếp / nối cột / phân loại. Bản có đáp án ghi theo định dạng nhập lại được ("Dạng: …", "- trái = phải");
    /// bản cho HS: sắp xếp in các mục đã xáo (cố định theo câu), nối cột in hai cột, phân loại in các nhóm và các mục, kèm dòng trả lời.
    /// </summary>
    private static void AppendItems(Body body, MainDocumentPart main, ExamQuestion q, int n, bool markAnswers, ref uint drawingIdRef)
    {
        uint drawingId = drawingIdRef;
        try { AppendItemsCore(); }
        finally { drawingIdRef = drawingId; }

        void AppendItemsCore()
        {
        string Opt(int j) => j >= 0 && j < q.Options.Count ? q.Options[j] : "";
        void Line(string text, bool red = false, int indent = 360)
        {
            var p = new Paragraph(new ParagraphProperties(new Indentation { Left = indent.ToString(CultureInfo.InvariantCulture) }));
            AppendRich(p, main, text, ref drawingId, red: red);
            body.Append(p);
        }
        if (markAnswers)
        {
            switch (q.Kind)
            {
                case ExamQuestionKinds.Order:
                    body.Append(Para("Dạng: sắp xếp", italic: true, size: 20));
                    foreach (var c in q.Choices) Line("- " + c, red: true);
                    break;
                case ExamQuestionKinds.Match:
                    body.Append(Para("Dạng: nối cột", italic: true, size: 20));
                    for (int i = 0; i < q.Choices.Count; i++) Line($"- {q.Choices[i]} = {Opt(q.Correct.ElementAtOrDefault(i))}", red: true);
                    for (int j = 0; j < q.Options.Count; j++) if (!q.Correct.Contains(j)) Line("- = " + q.Options[j]);
                    break;
                default:
                    body.Append(Para("Dạng: phân loại", italic: true, size: 20));
                    var names = new Paragraph();
                    AppendRich(names, main, "Nhóm: " + string.Join(" | ", q.Options), ref drawingId);
                    body.Append(names);
                    for (int i = 0; i < q.Choices.Count; i++) Line($"- {q.Choices[i]} = {Opt(q.Correct.ElementAtOrDefault(i))}", red: true);
                    break;
            }
            return;
        }
        switch (q.Kind)
        {
            case ExamQuestionKinds.Order:
            {
                var order = ExamPrint.Items(q, n);
                for (int k = 0; k < order.Count; k++) Line($"{(char)('a' + k)}) {q.Choices[order[k]]}");
                body.Append(Para("Thứ tự đúng: ……………………"));
                break;
            }
            case ExamQuestionKinds.Match:
            {
                var table = new Table(new TableProperties(new TableWidth { Type = TableWidthUnitValues.Pct, Width = "5000" }));
                int rows = Math.Max(q.Choices.Count, q.Options.Count);
                var right = ExamPrint.Options(q, n);
                for (int i = 0; i < rows; i++)
                    {
                    var leftCell = new Paragraph();
                    var rightCell = new Paragraph();
                    AppendRich(leftCell, main, i < q.Choices.Count ? $"{i + 1}. {q.Choices[i]}" : "", ref drawingId);
                    AppendRich(rightCell, main, i < q.Options.Count ? $"{(char)('a' + i)}. {q.Options[right[i]]}" : "", ref drawingId);
                    table.Append(new TableRow(new TableCell(leftCell), new TableCell(rightCell)));
                }
                body.Append(table);
                body.Append(Para("Trả lời: " + string.Join("   ", q.Choices.Select((_, i) => $"{i + 1} – …"))));
                break;
            }
            default:
                var groups = new Paragraph();
                AppendRich(groups, main, "Các nhóm: " + string.Join(";   ", q.Options.Select((o, j) => $"({j + 1}) {o}")), ref drawingId);
                body.Append(groups);
                for (int i = 0; i < q.Choices.Count; i++) Line($"{i + 1}. {q.Choices[i]}  → nhóm: ……");
                break;
        }
        }
    }

    /// <summary>Đáp án ngắn trong bảng đáp án (khớp với đề in cho HS).</summary>
    public static string KeyText(ExamQuestion q, int n) => q.Kind switch
    {
        ExamQuestionKinds.TrueFalse => string.Concat(q.Choices.Select((_, k) => q.Correct.Contains(k) ? "Đ" : "S")),
        ExamQuestionKinds.ShortAnswer => q.Answer ?? "",
        ExamQuestionKinds.Fill => string.Join(" | ", ExamText.Blanks(q.Text)),
        ExamQuestionKinds.Order => ExamPrint.Items(q, n) is var order ? string.Concat(Enumerable.Range(0, q.Choices.Count).Select(j => (char)('a' + order.IndexOf(j)))) : "",
        ExamQuestionKinds.Match => ExamPrint.Options(q, n) is var right ? string.Join(" ", q.Correct.Select((c, i) => $"{i + 1}{(char)('a' + right.IndexOf(c))}")) : "",
        ExamQuestionKinds.Group => string.Join(" ", q.Correct.Select((c, i) => $"{i + 1}→{c + 1}")),
        _ => string.Concat(q.Correct.Order().Select(k => (char)('A' + k))),
    };

    private static TableCell Cell(string text, bool bold) =>
        new(new Paragraph(new ParagraphProperties(new Justification { Val = JustificationValues.Center }), MakeRun(text, bold: bold)));

    private static Paragraph Para(string text, bool bold = false, bool italic = false, int size = 0, bool center = false, int spaceBefore = 0)
    {
        var props = new ParagraphProperties();
        if (center) props.Append(new Justification { Val = JustificationValues.Center });
        if (spaceBefore > 0) props.Append(new SpacingBetweenLines { Before = spaceBefore.ToString(CultureInfo.InvariantCulture) });
        return new Paragraph(props, MakeRun(text, bold: bold, italic: italic, size: size));
    }

    private static Run MakeRun(string text, bool bold = false, bool italic = false, bool red = false, int size = 0)
    {
        var rp = new RunProperties(new RunFonts { Ascii = "Times New Roman", HighAnsi = "Times New Roman", ComplexScript = "Times New Roman" });
        if (bold) rp.Append(new Bold());
        if (italic) rp.Append(new Italic());
        if (red) { rp.Append(new Color { Val = "FF0000" }); rp.Append(new Underline { Val = UnderlineValues.Single }); }
        rp.Append(new FontSize { Val = (size > 0 ? size : 26).ToString(CultureInfo.InvariantCulture) });
        return new Run(rp, new Text(text) { Space = SpaceProcessingModeValues.Preserve });
    }

    /// <summary>Chữ có công thức $…$: chữ thành Run, công thức thành ảnh nằm trong dòng (không vẽ được thì ghi nguyên văn).</summary>
    private static void AppendRich(Paragraph para, MainDocumentPart main, string text, ref uint drawingId, bool bold = false, bool italic = false, bool red = false)
    {
        if (MathRenderer is null || !ExamMath.HasMath(text)) { para.Append(MakeRun(ExamMath.HasMath(text) ? text : text.Replace("\\$", "$"), bold, italic, red)); return; }
        foreach (var s in ExamMath.Split(text))
        {
            byte[]? png = s.IsMath ? MathRenderer(s.Text) : null;
            if (png is null) { para.Append(MakeRun(s.IsMath ? $"${s.Text}$" : s.Text, bold, italic, red)); continue; }
            if (s.IsDisplay) para.Append(new Run(new Break()));
            para.Append(InlineImageRun(main, png, ++drawingId, halfSize: true));
            if (s.IsDisplay) para.Append(new Run(new Break()));
        }
    }

    /// <summary>Ảnh nằm trong dòng chữ. <paramref name="halfSize"/>: ảnh vẽ ở 2× nên hiển thị một nửa số điểm ảnh.</summary>
    private static Run InlineImageRun(MainDocumentPart main, byte[] image, uint id, bool halfSize)
    {
        var part = main.AddImagePart(ImagePartType.Png);
        using (var ms = new MemoryStream(image)) part.FeedData(ms);
        string rid = main.GetIdOfPart(part);
        (int w, int h) = ImageSize(image);
        const long emuPerPx = 9525, maxW = 5400000;
        long cx = Math.Max(1, w) * emuPerPx / (halfSize ? 2 : 1), cy = Math.Max(1, h) * emuPerPx / (halfSize ? 2 : 1);
        if (cx > maxW) { cy = cy * maxW / cx; cx = maxW; }
        return new Run(new Drawing(new DW.Inline(
            new DW.Extent { Cx = cx, Cy = cy },
            new DW.DocProperties { Id = id, Name = $"Cong thuc {id}" },
            new A.Graphic(new A.GraphicData(
                new PIC.Picture(
                    new PIC.NonVisualPictureProperties(new PIC.NonVisualDrawingProperties { Id = 0U, Name = $"ct{id}" }, new PIC.NonVisualPictureDrawingProperties()),
                    new PIC.BlipFill(new A.Blip { Embed = rid }, new A.Stretch(new A.FillRectangle())),
                    new PIC.ShapeProperties(new A.Transform2D(new A.Offset { X = 0, Y = 0 }, new A.Extents { Cx = cx, Cy = cy }),
                        new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle })))
            { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" }))
        { DistanceFromTop = 0U, DistanceFromBottom = 0U, DistanceFromLeft = 0U, DistanceFromRight = 0U }));
    }

    private static Paragraph ImageParagraph(MainDocumentPart main, byte[] image, int n)
    {
        var type = image[0] == 0x89 ? ImagePartType.Png : image[0] == 0xFF ? ImagePartType.Jpeg : image[0] == 'G' ? ImagePartType.Gif : ImagePartType.Bmp;
        var part = main.AddImagePart(type);
        using (var ms = new MemoryStream(image)) part.FeedData(ms);
        string rid = main.GetIdOfPart(part);
        // kích thước: giữ tỉ lệ, rộng tối đa ~12 cm
        (int w, int h) = ImageSize(image);
        const long emuPerPx = 9525, maxW = 4320000;
        long cx = Math.Max(1, w) * emuPerPx, cy = Math.Max(1, h) * emuPerPx;
        if (cx > maxW) { cy = cy * maxW / cx; cx = maxW; }
        var drawing = new Drawing(new DW.Inline(
            new DW.Extent { Cx = cx, Cy = cy },
            new DW.DocProperties { Id = (uint)n, Name = $"Hinh cau {n}" },
            new A.Graphic(new A.GraphicData(
                new PIC.Picture(
                    new PIC.NonVisualPictureProperties(new PIC.NonVisualDrawingProperties { Id = 0U, Name = $"cau{n}" }, new PIC.NonVisualPictureDrawingProperties()),
                    new PIC.BlipFill(new A.Blip { Embed = rid }, new A.Stretch(new A.FillRectangle())),
                    new PIC.ShapeProperties(new A.Transform2D(new A.Offset { X = 0, Y = 0 }, new A.Extents { Cx = cx, Cy = cy }),
                        new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle })))
            { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" }))
        { DistanceFromTop = 0U, DistanceFromBottom = 0U, DistanceFromLeft = 0U, DistanceFromRight = 0U });
        return new Paragraph(new ParagraphProperties(new Justification { Val = JustificationValues.Center }), new Run(drawing));
    }

    /// <summary>Kích thước điểm ảnh từ phần đầu tệp PNG/GIF/BMP/JPEG; không đọc được thì 400×300.</summary>
    private static (int W, int H) ImageSize(byte[] b)
    {
        try
        {
            if (b[0] == 0x89 && b.Length > 24) return (BE(b, 16), BE(b, 20));
            if (b[0] == 'G' && b.Length > 10) return (b[6] | b[7] << 8, b[8] | b[9] << 8);
            if (b[0] == 'B' && b.Length > 26) return (BitConverter.ToInt32(b, 18), Math.Abs(BitConverter.ToInt32(b, 22)));
            for (int i = 2; i + 9 < b.Length;)
            {
                if (b[i] != 0xFF) break;
                byte marker = b[i + 1];
                int len = b[i + 2] << 8 | b[i + 3];
                if (marker is >= 0xC0 and <= 0xC3) return (b[i + 7] << 8 | b[i + 8], b[i + 5] << 8 | b[i + 6]);
                i += 2 + len;
            }
        }
        catch (ArgumentException) { }
        return (400, 300);
        static int BE(byte[] x, int o) => x[o] << 24 | x[o + 1] << 16 | x[o + 2] << 8 | x[o + 3];
    }
}
