using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using ExcelDataReader;

namespace QLPM.Reports;

/// <summary>
/// Đọc mọi trang của file Excel thành bảng chữ (đã định dạng như Excel hiện): .xlsx bằng ClosedXML, .xls (Excel 97-2003,
/// file xuất từ vnEdu) bằng ExcelDataReader. Ô gộp lấy giá trị ô đầu vùng gộp. Ngày ghi dạng dd/MM/yyyy.
/// </summary>
public static class SheetReader
{
    public sealed record Sheet(string Name, List<string[]> Rows)
    {
        public string Cell(int row, int col) => row < Rows.Count && col < Rows[row].Length ? Rows[row][col] : "";
        public int Columns => Rows.Count == 0 ? 0 : Rows.Max(r => r.Length);
    }

    public const int MaxRows = 5000, MaxColumns = 60;

    static SheetReader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); // .xls cũ dùng bảng mã Windows-1258…

    /// <summary>Đọc file; lỗi định dạng ném <see cref="InvalidDataException"/> có thông báo tiếng Việt.</summary>
    public static List<Sheet> Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); // đọc được cả khi file đang mở trong Excel
        return Read(stream, Path.GetExtension(path));
    }

    public static List<Sheet> Read(Stream stream, string extension)
    {
        bool xls = extension.Equals(".xls", StringComparison.OrdinalIgnoreCase);
        try
        {
            return xls ? ReadLegacy(stream) : ReadOpenXml(stream);
        }
        catch (Exception ex) when (ex is not InvalidDataException and not IOException and not UnauthorizedAccessException)
        {
            throw new InvalidDataException(xls
                ? "Không đọc được file Excel 97-2003 (.xls): " + ex.Message
                : "Không đọc được file Excel (.xlsx). File .xls cũ hãy chọn đúng đuôi .xls. Chi tiết: " + ex.Message, ex);
        }
    }

    private static List<Sheet> ReadOpenXml(Stream stream)
    {
        using var workbook = new XLWorkbook(stream);
        var sheets = new List<Sheet>();
        foreach (var ws in workbook.Worksheets)
        {
            var used = ws.RangeUsed();
            var rows = new List<string[]>();
            if (used is not null)
            {
                int lastRow = Math.Min(used.LastRow().RowNumber(), MaxRows), lastCol = Math.Min(used.LastColumn().ColumnNumber(), MaxColumns);
                for (int r = 1; r <= lastRow; r++)
                {
                    var row = new string[lastCol];
                    for (int c = 1; c <= lastCol; c++)
                    {
                        var cell = ws.Cell(r, c);
                        if (cell.IsMerged()) cell = cell.MergedRange().FirstCell();
                        row[c - 1] = cell.DataType == XLDataType.DateTime
                            ? cell.GetDateTime().ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)
                            : Clean(cell.GetFormattedString());
                    }
                    rows.Add(row);
                }
            }
            sheets.Add(new Sheet(ws.Name, rows));
        }
        return sheets;
    }

    private static List<Sheet> ReadLegacy(Stream stream)
    {
        using var reader = ExcelReaderFactory.CreateReader(stream);
        var sheets = new List<Sheet>();
        do
        {
            var rows = new List<string[]>();
            while (rows.Count < MaxRows && reader.Read())
            {
                int n = Math.Min(reader.FieldCount, MaxColumns);
                var row = new string[n];
                for (int c = 0; c < n; c++)
                {
                    row[c] = reader.GetValue(c) switch
                    {
                        null => "",
                        DateTime d => d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
                        double x => x.ToString("0.##########", CultureInfo.InvariantCulture),
                        bool b => b ? "TRUE" : "FALSE",
                        var v => Clean(Convert.ToString(v, CultureInfo.InvariantCulture) ?? ""),
                    };
                }
                rows.Add(row);
            }
            // ô gộp: chép giá trị ô đầu vùng sang cả vùng (tiêu đề hai dòng)
            foreach (var m in reader.MergeCells ?? [])
            {
                if (m.FromRow >= rows.Count || m.FromColumn >= rows[m.FromRow].Length) continue;
                string v = rows[m.FromRow][m.FromColumn];
                for (int r = m.FromRow; r <= m.ToRow && r < rows.Count; r++)
                    for (int c = m.FromColumn; c <= m.ToColumn && c < rows[r].Length; c++)
                        if (rows[r][c].Length == 0) rows[r][c] = v;
            }
            sheets.Add(new Sheet(reader.Name, rows));
        } while (reader.NextResult());
        return sheets;
    }

    private static string Clean(string s) => s.Replace("\r\n", " ").Replace('\n', ' ').Replace(' ', ' ').Trim();

    /// <summary>Chữ thường, bỏ dấu tiếng Việt và dấu câu: "Họ và tên" → "ho va ten".</summary>
    public static string Normalize(string s) => StudentExcel.Normalize(s);
}
