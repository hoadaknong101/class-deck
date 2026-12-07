using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using QLPM.Core.Admin;

namespace QLPM.Reports;

/// <summary>
/// Nhập/xuất danh sách học sinh bằng Excel. Nhập: tự tìm dòng tiêu đề (trong 15 dòng đầu) theo tên cột thường gặp
/// trong danh sách lớp ở trường: STT, Họ và tên (hoặc Họ đệm + Tên), Mã HS, Lớp, Máy.
/// </summary>
public static class StudentExcel
{
    public sealed record ImportResult(List<StudentEntry> Students, List<string> Warnings, string? Error);

    public static readonly string[] Headers = ["STT", "Họ và tên", "Mã HS", "Lớp", "Máy"];

    public static ImportResult Import(string path, string? defaultClass = null)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); // đọc được cả khi file đang mở trong Excel
        return Import(stream, defaultClass);
    }

    public static ImportResult Import(Stream stream, string? defaultClass = null)
    {
        XLWorkbook workbook;
        try { workbook = new XLWorkbook(stream); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or FormatException or ArgumentException or InvalidOperationException
                                       or DocumentFormat.OpenXml.Packaging.OpenXmlPackageException)
        {
            return new ImportResult([], [], "Không đọc được file Excel (.xlsx). Nếu là file .xls cũ, hãy mở bằng Excel rồi lưu lại thành .xlsx.");
        }
        using (workbook)
        {
            foreach (var sheet in workbook.Worksheets)
            {
                var result = ImportSheet(sheet, defaultClass);
                if (result is not null) return result;
            }
        }
        return new ImportResult([], [], "Không tìm thấy dòng tiêu đề có cột \"Họ và tên\" (hoặc \"Họ đệm\" + \"Tên\") trong 15 dòng đầu.");
    }

    private static ImportResult? ImportSheet(IXLWorksheet sheet, string? defaultClass)
    {
        var used = sheet.RangeUsed();
        if (used is null) return null;
        int lastRow = used.LastRow().RowNumber(), lastCol = used.LastColumn().ColumnNumber();
        for (int headerRow = 1; headerRow <= Math.Min(15, lastRow); headerRow++)
        {
            var columns = MapColumns(sheet, headerRow, lastCol);
            if (columns.Name is null && (columns.Last is null || columns.First is null)) continue;

            var students = new List<StudentEntry>();
            var warnings = new List<string>();
            int blankRun = 0;
            for (int r = headerRow + 1; r <= lastRow; r++)
            {
                string name = columns.Name is { } nc ? Text(sheet, r, nc)
                    : (Text(sheet, r, columns.First!.Value) + " " + Text(sheet, r, columns.Last!.Value)).Trim();
                if (name.Length == 0)
                {
                    if (++blankRun >= 5) break; // hết bảng (dòng ký tên, ghi chú bên dưới)
                    continue;
                }
                blankRun = 0;
                if (columns.Name is null && Normalize(name).StartsWith("tong", StringComparison.Ordinal)) break; // dòng "Tổng số"
                int? number = columns.Number is { } c0 && int.TryParse(Text(sheet, r, c0), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : null;
                // có cột STT mà dòng này không có số thứ tự: đã hết bảng (dòng ký tên, ghi chú)
                if (number is null && columns.Number is not null && students.Count > 0) break;
                var entry = new StudentEntry(
                    string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries)),
                    Blank(columns.Code is { } c1 ? Text(sheet, r, c1) : null),
                    Blank(columns.Class is { } c2 ? Text(sheet, r, c2) : null) ?? Blank(defaultClass),
                    Blank(columns.Machine is { } c3 ? Text(sheet, r, c3) : null),
                    number);
                if (entry.Validate() is not null) { warnings.Add($"Dòng {r}: bỏ qua (tên quá dài hoặc dữ liệu không hợp lệ)."); continue; }
                students.Add(entry);
            }
            if (students.Count == 0) return new ImportResult([], warnings, $"Trang \"{sheet.Name}\" có dòng tiêu đề nhưng không có học sinh nào.");
            var dupMachines = students.Where(s => s.Machine is not null).GroupBy(s => (s.ClassName ?? "", s.Machine!.ToUpperInvariant()))
                .Where(g => g.Count() > 1).Select(g => g.Key.Item2).ToList();
            if (dupMachines.Count > 0) warnings.Add("Một máy được gán cho nhiều học sinh cùng lớp: " + string.Join(", ", dupMachines.Take(10)));
            return new ImportResult(students, warnings, null);
        }
        return null;
    }

    private sealed record ColumnMap(int? Number, int? Name, int? First, int? Last, int? Code, int? Class, int? Machine);

    private static ColumnMap MapColumns(IXLWorksheet sheet, int row, int lastCol)
    {
        int? number = null, name = null, first = null, last = null, code = null, cls = null, machine = null;
        for (int c = 1; c <= lastCol; c++)
        {
            string h = Normalize(Text(sheet, row, c));
            if (h.Length == 0) continue;
            if (number is null && h is "stt" or "tt" or "so thu tu" or "so tt") number = c;
            else if (name is null && h is "ho ten" or "ho va ten" or "ho va ten hoc sinh" or "ho ten hoc sinh" or "ten hoc sinh" or "hoc sinh" or "full name" or "name") name = c;
            else if (first is null && h is "ho" or "ho dem" or "ho va ten dem" or "ho lot" or "ho va dem") first = c;
            else if (last is null && h is "ten") last = c;
            else if (code is null && (h is "ma hs" or "ma hoc sinh" or "mshs" or "ma so" or "ma so hs" or "ma dinh danh" or "ma so hoc sinh" or "ma" or "id")) code = c;
            else if (cls is null && h is "lop" or "ten lop" or "class") cls = c;
            else if (machine is null && h is "may" or "ten may" or "may so" or "so may" or "may tinh" or "machine" or "cho ngoi") machine = c;
        }
        return new ColumnMap(number, name, first, last, code, cls, machine);
    }

    private static string Text(IXLWorksheet sheet, int row, int col)
    {
        var cell = sheet.Cell(row, col);
        // ô gộp (tiêu đề hai dòng): lấy giá trị ô đầu của vùng gộp
        if (cell.IsMerged()) cell = cell.MergedRange().FirstCell();
        return cell.GetFormattedString().Replace('\n', ' ').Trim();
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>Chữ thường, bỏ dấu tiếng Việt và dấu câu: "Họ và tên" → "ho va ten".</summary>
    internal static string Normalize(string s)
    {
        var sb = new StringBuilder();
        foreach (char ch in s.Normalize(NormalizationForm.FormD))
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark) continue;
            char c = ch is 'đ' or 'Đ' ? 'd' : char.ToLowerInvariant(ch);
            sb.Append(char.IsLetterOrDigit(c) ? c : ' ');
        }
        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Xuất danh sách (cũng là file mẫu khi danh sách trống): một trang, dòng 1 là tiêu đề để nhập lại được.</summary>
    public static void Export(string path, IReadOnlyList<StudentEntry> students)
    {
        using var workbook = new XLWorkbook();
        var ws = workbook.AddWorksheet("Danh sách HS");
        var rows = students.Select((s, i) => new object?[] { s.Number ?? i + 1, s.FullName, s.StudentCode, s.ClassName, s.Machine }).ToList();
        if (rows.Count == 0) rows.Add([1, "Nguyễn Văn An", "HS001", "10A1", "PC01"]); // dòng mẫu
        ExcelTables.Write(ws, 1, Headers, rows, "HocSinh");
        ws.Column(2).Width = Math.Max(ws.Column(2).Width, 28);
        workbook.SaveAs(path);
    }
}
