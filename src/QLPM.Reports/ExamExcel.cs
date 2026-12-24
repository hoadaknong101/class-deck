using System.Globalization;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using QLPM.Core.Classroom;

namespace QLPM.Reports;

/// <summary>
/// Soạn đề bằng Excel. Trang "CauHoi": dòng "Tên đề", dòng "Môn học … Thời gian (phút)", rồi bảng
/// STT | Loại câu (TN/DS/TLN) | Nội dung câu hỏi | Phương án A / Ý a … D / Ý d | Đáp án đúng | Chuyên đề | Mức độ | Điểm riêng | Giải thích | File ảnh.
/// Cột nhận theo tên, không theo vị trí. Trang "HuongDan" chỉ để đọc.
/// </summary>
public static partial class ExamExcel
{
    public sealed record ImportResult(ExamPaper? Paper, List<string> Warnings, string? Error);

    [GeneratedRegex(@"^(?:phuong an|pa|lua chon|y)\s+([a-h])\b|^([a-h])$")]
    private static partial Regex OptionHeader();

    private sealed class Columns
    {
        public int? Kind, Text, Answer, Topic, Level, Points, Explanation, Image, Part;
        public SortedDictionary<int, int> Options = []; // chỉ số phương án → cột
    }

    public static ImportResult Import(string path)
    {
        List<SheetReader.Sheet> sheets;
        try { sheets = SheetReader.Read(path); }
        catch (InvalidDataException ex) { return new ImportResult(null, [], ex.Message); }
        return Import(sheets, Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetFileNameWithoutExtension(path));
    }

    public static ImportResult Import(IReadOnlyList<SheetReader.Sheet> sheets, string? imageFolder, string fallbackTitle)
    {
        var ordered = sheets.OrderByDescending(s => Normalize(s.Name) is "cauhoi" or "cau hoi").ToList();
        foreach (var sheet in ordered)
        {
            if (Normalize(sheet.Name) is "huongdan" or "huong dan") continue;
            for (int h = 0; h < Math.Min(20, sheet.Rows.Count); h++)
            {
                var cols = Map(sheet, h);
                if (cols.Text is null || (cols.Options.Count == 0 && cols.Answer is null)) continue;
                return ReadTable(sheet, h, cols, imageFolder, fallbackTitle);
            }
        }
        return new ImportResult(null, [], "Không tìm thấy bảng câu hỏi (dòng tiêu đề có cột \"Nội dung câu hỏi\" và \"Phương án A\" / \"Đáp án đúng\"). " +
                                          "Bấm \"Xuất Excel mẫu\" để lấy file đúng mẫu.");
    }

    private static Columns Map(SheetReader.Sheet sheet, int row)
    {
        var c = new Columns();
        for (int i = 0; i < sheet.Columns; i++)
        {
            string h = Normalize(sheet.Cell(row, i));
            if (h.Length == 0) continue;
            if (OptionHeader().Match(h) is { Success: true } m)
            {
                int index = (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)[0] - 'a';
                c.Options.TryAdd(index, i);
            }
            else if (c.Kind is null && (h.StartsWith("loai", StringComparison.Ordinal) || h == "dang cau")) c.Kind = i;
            else if (c.Text is null && (h.StartsWith("noi dung", StringComparison.Ordinal) || h is "cau hoi" or "de bai" or "question")) c.Text = i;
            else if (c.Answer is null && h.StartsWith("dap an", StringComparison.Ordinal)) c.Answer = i;
            else if (c.Topic is null && h.StartsWith("chuyen de", StringComparison.Ordinal)) c.Topic = i;
            else if (c.Level is null && h.StartsWith("muc do", StringComparison.Ordinal)) c.Level = i;
            else if (c.Points is null && h.StartsWith("diem", StringComparison.Ordinal)) c.Points = i;
            else if (c.Explanation is null && (h.StartsWith("giai thich", StringComparison.Ordinal) || h.StartsWith("loi giai", StringComparison.Ordinal))) c.Explanation = i;
            else if (c.Image is null && (h.Contains("anh", StringComparison.Ordinal) || h.Contains("hinh", StringComparison.Ordinal))) c.Image = i;
            else if (c.Part is null && h.StartsWith("phan", StringComparison.Ordinal)) c.Part = i;
        }
        return c;
    }

    private static ImportResult ReadTable(SheetReader.Sheet sheet, int header, Columns cols, string? imageFolder, string fallbackTitle)
    {
        var paper = new ExamPaper { Title = fallbackTitle };
        // thông tin đề phía trên bảng: "Tên đề" | …; "Môn học" | … | "Thời gian (phút)" | 45; "Khối/Lớp" | …
        for (int r = 0; r < header; r++)
        {
            var row = sheet.Rows[r];
            for (int c = 0; c + 1 < row.Length; c++)
            {
                string k = Normalize(row[c]);
                string v = NextValue(row, c);
                if (v.Length == 0) continue;
                if (k is "ten de" or "ten de thi" or "de thi" or "tieu de") paper.Title = v;
                else if (k is "mon hoc" or "mon") paper.Subject = v;
                else if (k.StartsWith("thoi gian", StringComparison.Ordinal) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int minutes)) paper.DurationMinutes = minutes;
                else if (k is "khoi" or "lop" or "khoi lop") paper.Grade = v;
            }
        }

        var warnings = new List<string>();
        int blank = 0;
        for (int r = header + 1; r < sheet.Rows.Count; r++)
        {
            string text = sheet.Cell(r, cols.Text!.Value);
            if (text.Length == 0)
            {
                if (++blank >= 5) break;
                continue;
            }
            blank = 0;
            int lineNo = r + 1;
            var options = cols.Options.Select(o => sheet.Cell(r, o.Value)).ToList();
            while (options.Count > 0 && options[^1].Length == 0) options.RemoveAt(options.Count - 1);
            string answer = cols.Answer is { } ca ? sheet.Cell(r, ca) : "";
            string kind = KindOf(cols.Kind is { } ck ? sheet.Cell(r, ck) : "", options.Count, answer);
            var q = new ExamQuestion
            {
                Kind = kind, Text = text,
                Topic = Blank(cols.Topic is { } ct ? sheet.Cell(r, ct) : null),
                Level = Blank(cols.Level is { } cl ? sheet.Cell(r, cl) : null)?.ToUpperInvariant(),
                Explanation = Blank(cols.Explanation is { } ce ? sheet.Cell(r, ce) : null),
                Part = Blank(cols.Part is { } cp ? sheet.Cell(r, cp) : null) ?? DefaultPart(kind),
            };
            q.Points = ExamQuestion.DefaultPoints(kind);
            if (cols.Points is { } cpt && sheet.Cell(r, cpt) is { Length: > 0 } ps)
            {
                if (double.TryParse(ps.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double pts)) q.Points = pts;
                else warnings.Add($"Dòng {lineNo}: điểm \"{ps}\" không phải số, dùng điểm mặc định.");
            }
            switch (kind)
            {
                case ExamQuestionKinds.Fill:
                    break;
                case ExamQuestionKinds.Order or ExamQuestionKinds.Match or ExamQuestionKinds.Group:
                    ExamText.ApplyItems(q, options);
                    break;
                case ExamQuestionKinds.Choice or ExamQuestionKinds.Multi:
                    q.Choices = options;
                    if (ExamText.ParseChoiceKey(answer, options.Count) is { } key) q.Correct = key;
                    else { warnings.Add($"Dòng {lineNo}: đáp án \"{answer}\" không khớp phương án A–{(char)('A' + Math.Max(options.Count - 1, 0))}; bỏ câu này."); continue; }
                    break;
                case ExamQuestionKinds.TrueFalse:
                    q.Choices = options;
                    if (ExamText.ParseTrueFalseKey(answer, options.Count) is { } tf) q.Correct = tf;
                    else { warnings.Add($"Dòng {lineNo}: đáp án Đúng/Sai \"{answer}\" phải có {options.Count} ký tự Đ/S (vd. ĐSĐS); bỏ câu này."); continue; }
                    break;
                default:
                    q.Answer = string.Join(";", answer.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
                    break;
            }
            if (cols.Image is { } ci && sheet.Cell(r, ci) is { Length: > 0 } imageName)
            {
                string? file = imageFolder is null ? null : Path.Combine(imageFolder, Path.GetFileName(imageName));
                byte[]? bytes = null;
                try { if (file is not null && File.Exists(file)) bytes = File.ReadAllBytes(file); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                if (bytes is not null && bytes.Length <= ExamText.MaxImageBytes && ExamText.IsImage(bytes)) q.Image = bytes;
                else warnings.Add($"Dòng {lineNo}: không mở được ảnh \"{imageName}\" (đặt ảnh PNG/JPG cùng thư mục với file Excel, tối đa 2 MB).");
            }
            if (ExamText.CheckQuestion(q) is { } error) { warnings.Add($"Dòng {lineNo}: {error} Bỏ câu này."); continue; }
            paper.Questions.Add(q);
        }
        if (paper.Questions.Count == 0) return new ImportResult(null, warnings, "Không có câu hỏi hợp lệ nào trong bảng.");
        return new ImportResult(paper, warnings, null);
    }

    private static string NextValue(string[] row, int c)
    {
        for (int i = c + 1; i < row.Length; i++)
            if (row[i].Length > 0 && row[i] != row[c]) return row[i];
        return "";
    }

    /// <summary>Loại câu: TN / DS / TLN (và cách viết khác); trống thì đoán theo phương án và đáp án.</summary>
    private static string KindOf(string raw, int options, string answer)
    {
        string k = Normalize(raw).Replace(" ", "");
        if (k is "tn" or "tracnghiem" or "nhieulựachon" or "nlc" or "mc" or "choice" or "nhieuluachon") return ExamQuestionKinds.Choice;
        if (k is "ds" or "dungsai" or "tf" or "truefalse") return ExamQuestionKinds.TrueFalse;
        if (k is "tln" or "traloingan" or "tl" or "short" or "tlngan") return ExamQuestionKinds.ShortAnswer;
        if (k is "nda" or "nhieudapan" or "nhieudapandung" or "multi") return ExamQuestionKinds.Multi;
        if (k is "dk" or "dienkhuyet" or "fill") return ExamQuestionKinds.Fill;
        if (k is "sx" or "sapxep" or "sapxepthutu" or "order") return ExamQuestionKinds.Order;
        if (k is "nc" or "noicot" or "match") return ExamQuestionKinds.Match;
        if (k is "pl" or "phanloai" or "group") return ExamQuestionKinds.Group;
        if (options == 0) return ExamQuestionKinds.ShortAnswer;
        if (ExamText.ParseTrueFalseKey(answer, options) is not null && answer.Length >= options) return ExamQuestionKinds.TrueFalse;
        return ExamQuestionKinds.Choice;
    }

    private static string DefaultPart(string kind) => kind switch
    {
        ExamQuestionKinds.TrueFalse => "PHẦN II. Câu trắc nghiệm đúng sai",
        ExamQuestionKinds.ShortAnswer => "PHẦN III. Câu trắc nghiệm trả lời ngắn",
        ExamQuestionKinds.Choice or ExamQuestionKinds.Multi => "PHẦN I. Câu trắc nghiệm nhiều phương án lựa chọn",
        _ => "Câu " + ExamQuestionKinds.Label(kind).ToLower(CultureInfo.GetCultureInfo("vi-VN")),
    };

    private static string KindCode(string kind) => kind switch
    {
        ExamQuestionKinds.TrueFalse => "DS",
        ExamQuestionKinds.ShortAnswer => "TLN",
        ExamQuestionKinds.Multi => "NDA",
        ExamQuestionKinds.Fill => "DK",
        ExamQuestionKinds.Order => "SX",
        ExamQuestionKinds.Match => "NC",
        ExamQuestionKinds.Group => "PL",
        _ => "TN",
    };

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    private static string Normalize(string s) => StudentExcel.Normalize(s);

    public static readonly string[] Headers =
    [
        "STT", "Loại câu (TN / DS / TLN / NDA / DK / SX / NC / PL)", "Nội dung câu hỏi", "Phương án A / Ý a", "Phương án B / Ý b", "Phương án C / Ý c", "Phương án D / Ý d",
        "Đáp án đúng", "Chuyên đề", "Mức độ (NB/TH/VD/VDC)", "Điểm riêng", "Giải thích", "File ảnh",
    ];

    /// <summary>Mẫu soạn đề: vài câu ví dụ đủ ba loại.</summary>
    public static ExamPaper SamplePaper() => new()
    {
        Title = "Kiểm tra thường xuyên môn Tin học", Subject = "Tin học", Grade = "8", DurationMinutes = 45,
        Questions =
        [
            new() { Kind = ExamQuestionKinds.Choice, Text = "Hàm nào dùng để tính tổng trong bảng tính?", Choices = ["SUM", "MAX", "AVERAGE", "COUNT"], Correct = [0], Topic = "Bảng tính", Level = "NB", Points = 0.25 },
            new() { Kind = ExamQuestionKinds.Choice, Text = "Thiết bị nào là thiết bị vào?", Choices = ["Màn hình", "Máy in", "Bàn phím", "Loa"], Correct = [2], Topic = "Máy tính", Level = "NB", Points = 0.25, Explanation = "Bàn phím đưa dữ liệu vào máy tính." },
            new() { Kind = ExamQuestionKinds.TrueFalse, Text = "Về mạng máy tính:", Choices = ["Internet là mạng toàn cầu.", "Wi-Fi luôn cần dây cáp mạng tới từng máy.", "Mật khẩu mạnh nên có chữ, số và ký hiệu.", "Mọi thông tin trên Internet đều chính xác."], Correct = [0, 2], Topic = "Mạng", Level = "TH", Points = 1 },
            new() { Kind = ExamQuestionKinds.ShortAnswer, Text = "1 KB bằng bao nhiêu byte?", Answer = "1024", Topic = "Dữ liệu", Level = "VD", Points = 0.25 },
        ],
    };

    /// <summary>Xuất đề ra Excel đúng mẫu (nhập lại được). Đề null = file mẫu kèm trang Hướng dẫn.</summary>
    public static void Export(string path, ExamPaper? paper)
    {
        bool template = paper is null;
        paper ??= SamplePaper();
        using var workbook = new XLWorkbook();
        var ws = workbook.AddWorksheet("CauHoi");
        ws.Cell(1, 1).Value = "Tên đề";
        ws.Cell(1, 2).Value = paper.Title;
        ws.Cell(2, 1).Value = "Môn học";
        ws.Cell(2, 2).Value = paper.Subject;
        ws.Cell(2, 3).Value = "Thời gian (phút)";
        ws.Cell(2, 4).Value = paper.DurationMinutes;
        ws.Cell(2, 5).Value = "Khối/Lớp";
        ws.Cell(2, 6).Value = paper.Grade;
        foreach (var c in new[] { ws.Cell(1, 1), ws.Cell(2, 1), ws.Cell(2, 3), ws.Cell(2, 5) }) c.Style.Font.Bold = true;
        var rows = paper.Questions.Select((q, i) =>
        {
            var row = new object?[Headers.Length];
            row[0] = i + 1;
            row[1] = KindCode(q.Kind);
            row[2] = q.Text;
            var cells = q.Kind switch
            {
                ExamQuestionKinds.Match or ExamQuestionKinds.Group => q.Choices.Select((c, k) => $"{c} = {(k < q.Correct.Count && q.Correct[k] >= 0 && q.Correct[k] < q.Options.Count ? q.Options[q.Correct[k]] : "")}")
                    .Concat(q.Kind == ExamQuestionKinds.Match ? q.Options.Where((_, j) => !q.Correct.Contains(j)).Select(o => "= " + o) : []).ToList(),
                _ => q.Choices,
            };
            for (int k = 0; k < 4; k++) row[3 + k] = k < cells.Count ? cells[k] : null;
            row[7] = q.Kind switch
            {
                ExamQuestionKinds.TrueFalse => string.Concat(q.Choices.Select((_, k) => q.Correct.Contains(k) ? "Đ" : "S")),
                ExamQuestionKinds.ShortAnswer => q.Answer,
                ExamQuestionKinds.Fill or ExamQuestionKinds.Order or ExamQuestionKinds.Match or ExamQuestionKinds.Group => null,
                _ => string.Concat(q.Correct.Order().Select(k => (char)('A' + k))),
            };
            row[8] = q.Topic;
            row[9] = q.Level;
            row[10] = Math.Abs(q.Points - ExamQuestion.DefaultPoints(q.Kind)) > 0.0001 ? q.Points : null;
            row[11] = q.Explanation;
            row[12] = null;
            return row;
        }).ToList();
        ExcelTables.Write(ws, 3, Headers, rows, "CauHoi");
        ws.Column(8).Style.NumberFormat.Format = "@"; // "ĐSĐS", "1024" giữ dạng chữ
        ws.Column(3).Width = 50;
        ws.Column(3).Style.Alignment.WrapText = true;
        if (paper.Questions.Any(q => q.Choices.Count + (q.Kind == ExamQuestionKinds.Match ? q.Options.Count - q.Correct.Distinct().Count() : 0) > 4))
            ws.Cell(rows.Count + 6, 1).Value = "Lưu ý: câu có hơn 4 phương án / mục chỉ xuất 4 dòng đầu (dùng Xuất gói đề hoặc Word để giữ đủ).";

        if (template)
        {
            var help = workbook.AddWorksheet("HuongDan");
            string[] lines =
            [
                "HƯỚNG DẪN SOẠN ĐỀ BẰNG EXCEL (QLPM)",
                "",
                "• Dòng 1: Tên đề. Dòng 2: Môn học, Thời gian (phút), Khối/Lớp.",
                "• Mỗi câu một dòng trong bảng. Cột nhận theo TÊN, có thể đổi thứ tự hoặc bỏ cột không dùng.",
                "• Loại câu: TN = nhiều phương án (A–D), DS = đúng/sai 4 ý a–d, TLN = trả lời ngắn.",
                "• Đáp án đúng: TN ghi chữ cái (B; nhiều đáp án: A,C). DS ghi 4 ký tự Đ/S theo ý a–d (ĐSĐS hoặc Đ-S-Đ-S). TLN ghi đáp án (2048, -1,5); nhiều đáp án chấp nhận cách nhau bằng dấu ;",
                "• Dạng câu thêm: NDA = nhiều đáp án đúng (Đáp án: A,C). DK = điền khuyết: viết chỗ trống trong nội dung là [[đáp án]], vd. \"Thủ đô Việt Nam là [[Hà Nội]]\".",
                "  SX = sắp xếp: ghi các mục vào cột phương án theo ĐÚNG thứ tự. NC = nối cột: mỗi ô phương án ghi \"trái = phải\". PL = phân loại: mỗi ô ghi \"mục = nhóm\".",
                "• Điểm riêng: để trống thì TN 0,25 – DS 1 – TLN 0,25 điểm.",
                "  Điền khuyết, sắp xếp, nối cột, phân loại mặc định 0,5 điểm.",
                "• Mức độ: NB (nhận biết), TH (thông hiểu), VD (vận dụng), VDC (vận dụng cao). Chuyên đề, Giải thích: tùy chọn.",
                "• File ảnh: tên file ảnh (PNG/JPG, tối đa 2 MB) đặt cùng thư mục với file Excel này.",
                "• Lưu file rồi bấm \"Nhập từ Excel\" trong Thư viện đề thi, hoặc kéo-thả file vào bảng đề.",
            ];
            for (int i = 0; i < lines.Length; i++) help.Cell(i + 1, 1).Value = lines[i];
            help.Cell(1, 1).Style.Font.Bold = true;
            help.Cell(1, 1).Style.Font.FontSize = 14;
            help.Column(1).Width = 120;
        }
        workbook.SaveAs(path);
    }
}
