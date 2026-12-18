using System.Globalization;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using QLPM.Core.Classroom;

namespace QLPM.Reports;

/// <summary>
/// Nhập danh sách lớp từ Excel: file xuất từ vnEdu (.xls, dòng "Lớp: 7 - GVCN: …" phía trên, bảng STT / Mã học sinh / Họ và tên /
/// Ngày sinh / Giới tính …) hoặc file .xlsx bất kỳ có các cột đó. Có cột Lớp thì tách theo từng lớp.
/// </summary>
public static partial class ClassExcel
{
    public sealed record ImportedClass(string? Name, string? Teacher, string? SchoolYear, List<ClassStudent> Students);
    public sealed record ImportResult(List<ImportedClass> Classes, List<string> Warnings, string? Error);

    [GeneratedRegex(@"\bL[ớo]p\s*[:：]\s*([^\-–,;]+?)\s*(?:[\-–,;]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex ClassTitle();
    [GeneratedRegex(@"\b(?:GVCN|GVBM|Giáo viên(?: chủ nhiệm)?|GV)\s*[:：]\s*(.+?)\s*(?:[\-–,;]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex TeacherTitle();
    [GeneratedRegex(@"(20\d\d)\s*[\-–/]\s*(20\d\d)")]
    private static partial Regex YearTitle();

    public static ImportResult Import(string path)
    {
        List<SheetReader.Sheet> sheets;
        try { sheets = SheetReader.Read(path); }
        catch (InvalidDataException ex) { return new ImportResult([], [], ex.Message); }
        return Import(sheets);
    }

    public static ImportResult Import(IReadOnlyList<SheetReader.Sheet> sheets)
    {
        foreach (var sheet in sheets)
            if (ImportSheet(sheet) is { } result) return result;
        return new ImportResult([], [], "Không tìm thấy dòng tiêu đề có cột \"Họ và tên\" (hoặc \"Họ đệm\" + \"Tên\") trong 20 dòng đầu.");
    }

    private sealed record ColumnMap(int? Number, int? Name, int? First, int? Last, int? Code, int? Birth, int? Gender, int? Class, int? Note);

    private static ImportResult? ImportSheet(SheetReader.Sheet sheet)
    {
        int width = sheet.Columns;
        for (int headerRow = 0; headerRow < Math.Min(20, sheet.Rows.Count); headerRow++)
        {
            var cols = MapColumns(sheet, headerRow, width);
            if (cols.Name is null && (cols.First is null || cols.Last is null)) continue;

            // thông tin phía trên bảng: "Lớp: 7 - GVCN: Dụng Thị Mỹ Thu", "Năm học 2026-2027"
            string? titleClass = null, teacher = null, year = null;
            for (int r = 0; r < headerRow; r++)
            {
                string line = string.Join(" ", sheet.Rows[r].Distinct().Where(c => c.Length > 0));
                if (titleClass is null && ClassTitle().Match(line) is { Success: true } mc) titleClass = mc.Groups[1].Value.Trim();
                if (teacher is null && TeacherTitle().Match(line) is { Success: true } mt) teacher = mt.Groups[1].Value.Trim();
                if (year is null && YearTitle().Match(line) is { Success: true } my && int.Parse(my.Groups[2].Value) == int.Parse(my.Groups[1].Value) + 1)
                    year = $"{my.Groups[1].Value}-{my.Groups[2].Value}";
            }

            var byClass = new Dictionary<string, List<ClassStudent>>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            var warnings = new List<string>();
            int blankRun = 0, count = 0;
            for (int r = headerRow + 1; r < sheet.Rows.Count; r++)
            {
                string name = cols.Name is { } nc ? sheet.Cell(r, nc) : (sheet.Cell(r, cols.First!.Value) + " " + sheet.Cell(r, cols.Last!.Value)).Trim();
                if (name.Length == 0)
                {
                    if (++blankRun >= 5) break; // hết bảng (dòng ký tên, ghi chú bên dưới)
                    continue;
                }
                blankRun = 0;
                string number = cols.Number is { } c0 ? sheet.Cell(r, c0) : "";
                if (cols.Number is not null && !int.TryParse(number, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                {
                    if (count > 0) break; // có cột STT mà dòng này không có số: hết bảng
                    continue;             // dòng tiêu đề phụ (tiêu đề hai dòng)
                }
                if (Normalize(name).StartsWith("tong", StringComparison.Ordinal)) break; // dòng "Tổng số"
                string birthRaw = cols.Birth is { } cb ? sheet.Cell(r, cb) : "";
                if (double.TryParse(birthRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out double serial) && serial is > 1000 and < 80000)
                    birthRaw = DateTime.FromOADate(serial).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture); // ô ngày không định dạng
                var student = new ClassStudent
                {
                    FullName = string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries)),
                    Code = Blank(cols.Code is { } cc ? sheet.Cell(r, cc) : null),
                    BirthDate = ClassBook.NormalizeDate(birthRaw) ?? Blank(birthRaw),
                    Gender = Genders.Normalize(cols.Gender is { } cg ? sheet.Cell(r, cg) : null),
                    Note = Blank(cols.Note is { } cn ? sheet.Cell(r, cn) : null),
                };
                if (student.BirthDate is { } bd && ClassBook.NormalizeDate(bd) is null)
                {
                    warnings.Add($"Dòng {r + 1}: ngày sinh \"{bd}\" không đọc được, đã bỏ trống.");
                    student.BirthDate = null;
                }
                if (student.Validate() is { } error) { warnings.Add($"Dòng {r + 1}: bỏ qua ({error})"); continue; }
                string cls = Blank(cols.Class is { } cl ? sheet.Cell(r, cl) : null) ?? titleClass ?? "";
                if (!byClass.TryGetValue(cls, out var list)) { byClass[cls] = list = []; order.Add(cls); }
                list.Add(student);
                count++;
            }
            if (count == 0) return new ImportResult([], warnings, $"Trang \"{sheet.Name}\" có dòng tiêu đề nhưng không có học sinh nào.");
            var classes = order.Select(c => new ImportedClass(c.Length == 0 ? null : c, teacher, year, byClass[c])).ToList();
            foreach (var c in classes)
            {
                int dup = ClassBook.FindDuplicates(new SchoolClass { Students = c.Students }).Count;
                if (dup > 0) warnings.Add($"Lớp {c.Name ?? "(không ghi)"}: {dup} nhóm hồ sơ trùng (cùng mã hoặc cùng họ tên + ngày sinh); dùng \"Gộp hồ sơ trùng\" sau khi nhập.");
            }
            return new ImportResult(classes, warnings, null);
        }
        return null;
    }

    private static ColumnMap MapColumns(SheetReader.Sheet sheet, int row, int width)
    {
        int? number = null, name = null, first = null, last = null, code = null, birth = null, gender = null, cls = null, note = null;
        for (int c = 0; c < width; c++)
        {
            string h = Normalize(sheet.Cell(row, c));
            if (h.Length == 0) continue;
            if (number is null && h is "stt" or "tt" or "so thu tu" or "so tt") number = c;
            else if (name is null && h is "ho ten" or "ho va ten" or "ho va ten hoc sinh" or "ho ten hoc sinh" or "ten hoc sinh" or "hoc sinh" or "full name" or "name") name = c;
            else if (first is null && h is "ho" or "ho dem" or "ho va ten dem" or "ho lot" or "ho va dem") first = c;
            else if (last is null && h is "ten") last = c;
            else if (code is null && h is "ma hs" or "ma hoc sinh" or "mshs" or "ma so" or "ma so hs" or "ma dinh danh" or "ma so hoc sinh" or "ma hs vnedu" or "ma" or "id") code = c;
            else if (birth is null && h is "ngay sinh" or "ngay thang nam sinh" or "sinh ngay" or "ns" or "nam sinh" or "birth date" or "dob") birth = c;
            else if (gender is null && h is "gioi tinh" or "gt" or "phai" or "nam nu" or "gender") gender = c;
            else if (cls is null && h is "lop" or "ten lop" or "class") cls = c;
            else if (note is null && h is "ghi chu" or "note") note = c;
        }
        return new ColumnMap(number, name, first, last, code, birth, gender, cls, note);
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    private static string Normalize(string s) => StudentExcel.Normalize(s);

    public static readonly string[] Headers = ["STT", "Mã học sinh", "Họ và tên", "Ngày sinh", "Giới tính", "Ghi chú"];

    /// <summary>
    /// Xuất lớp theo bố cục file vnEdu (dòng "Lớp: … - GVCN: …", bảng từ dòng 7) để nhập lại được. Lớp null = file mẫu có
    /// hai học sinh ví dụ.
    /// </summary>
    public static void Export(string path, SchoolClass? cls, string school = "")
    {
        using var workbook = new XLWorkbook();
        var ws = workbook.AddWorksheet("Danh sách học sinh");
        ws.Cell(1, 1).Value = school.Length > 0 ? school.ToUpperInvariant() : "TÊN TRƯỜNG";
        ws.Cell(3, 1).Value = "DANH SÁCH HỌC SINH";
        ws.Cell(3, 1).Style.Font.Bold = true;
        ws.Cell(3, 1).Style.Font.FontSize = 14;
        ws.Range(3, 1, 3, Headers.Length).Merge().Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        string name = cls?.Name ?? "7A1";
        string teacher = cls is null ? "Nguyễn Văn A" : cls.Teacher ?? "";
        ws.Cell(4, 1).Value = $"Lớp: {name} - GVCN: {teacher}";
        ws.Range(4, 1, 4, Headers.Length).Merge().Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        ws.Cell(5, 1).Value = $"Năm học {cls?.SchoolYear ?? ClassBook.CurrentSchoolYear(DateTime.Now)}" + (cls is { Subject.Length: > 0 } ? $" - Môn: {cls.Subject}" : "");
        ws.Range(5, 1, 5, Headers.Length).Merge().Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

        var students = cls?.Students ??
        [
            new ClassStudent { Code = "2006000001", FullName = "Nguyễn Văn An", BirthDate = "05/09/2014", Gender = Genders.Male },
            new ClassStudent { Code = "2006000002", FullName = "Trần Thị Bình", BirthDate = "21/01/2014", Gender = Genders.Female },
        ];
        var rows = students.Select((s, i) => new object?[] { i + 1, s.Code, s.FullName, s.BirthDate, s.Gender, s.Note }).ToList();
        ExcelTables.Write(ws, 7, Headers, rows, "HocSinh");
        ws.Column(2).Style.NumberFormat.Format = "@"; // mã HS dạng chữ, không thành số khoa học
        ws.Column(3).Width = Math.Max(ws.Column(3).Width, 28);
        ws.Column(4).Width = Math.Max(ws.Column(4).Width, 12);
        if (cls is null)
        {
            ws.Cell(7 + rows.Count + 3, 1).Value = "Cách dùng: giữ dòng \"Lớp: … - GVCN: …\" và dòng tiêu đề; điền mỗi học sinh một dòng. " +
                                                   "Ngày sinh dạng ngày/tháng/năm, giới tính Nam hoặc Nữ. File xuất từ vnEdu (.xls) nhập thẳng được.";
            ws.Cell(7 + rows.Count + 3, 1).Style.Font.Italic = true;
        }
        workbook.SaveAs(path);
    }
}
