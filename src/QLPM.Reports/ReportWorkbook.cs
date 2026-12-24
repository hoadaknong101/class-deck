using System.Text.Json;
using ClosedXML.Excel;
using QLPM.Core.Admin;
using QLPM.Core.Audit;
using QLPM.Core.Classroom;

namespace QLPM.Reports;

/// <summary>Ghi một bảng có tiêu đề, kẻ khung, lọc, cố định dòng đầu; ngày giờ theo giờ máy.</summary>
internal static class ExcelTables
{
    public static void Write(IXLWorksheet ws, int firstRow, IReadOnlyList<string> headers, IReadOnlyList<object?[]> rows, string tableName)
    {
        for (int c = 0; c < headers.Count; c++) ws.Cell(firstRow, c + 1).Value = headers[c];
        for (int r = 0; r < rows.Count; r++)
            for (int c = 0; c < headers.Count && c < rows[r].Length; c++)
                Set(ws.Cell(firstRow + 1 + r, c + 1), rows[r][c]);
        var range = ws.Range(firstRow, 1, firstRow + Math.Max(rows.Count, 1), headers.Count);
        var table = range.CreateTable(tableName);
        table.Theme = XLTableTheme.TableStyleMedium2;
        table.ShowRowStripes = true;
        ws.SheetView.FreezeRows(firstRow);
        ws.Columns(1, headers.Count).AdjustToContents(firstRow, firstRow + Math.Min(rows.Count, 300));
        foreach (var col in ws.Columns(1, headers.Count))
        {
            if (col.Width > 60) { col.Width = 60; col.Style.Alignment.WrapText = true; }
            if (col.Width < 8) col.Width = 8;
        }
    }

    private static void Set(IXLCell cell, object? value)
    {
        switch (value)
        {
            case null: break;
            case DateTimeOffset d:
                cell.Value = d.ToLocalTime().DateTime;
                cell.Style.DateFormat.Format = "dd/MM/yyyy HH:mm";
                break;
            case int i: cell.Value = i; break;
            case long l: cell.Value = l; break;
            case double x: cell.Value = x; break;
            case decimal m: cell.Value = m; break;
            case bool b: cell.Value = b ? "Có" : "Không"; break;
            default:
                string text = value.ToString() ?? "";
                cell.Value = text;
                if (text.Length > 0 && text[0] is '=' or '+' or '-' or '@') cell.Style.IncludeQuotePrefix = true; // sửa ô trong Excel vẫn là chữ, không thành công thức
                break;
        }
    }
}

/// <summary>Trạng thái một máy trong phòng lúc xuất báo cáo.</summary>
public sealed record MachineReportRow(string Machine, string Status, string? User, string? Student, string? Address, string? Mac,
    string? AgentVersion, DateTimeOffset? LastSeen);

/// <summary>Toàn bộ dữ liệu một báo cáo phòng máy. Phần nào null thì không có trang đó.</summary>
public sealed record ReportData(
    string Room,
    string? Teacher,
    DateTimeOffset GeneratedAt,
    DateTimeOffset? From,
    DateTimeOffset? To,
    IReadOnlyList<MachineReportRow>? Machines,
    IReadOnlyList<InventoryReport>? Inventory,
    IReadOnlyList<RepairEntry>? Repairs,
    IReadOnlyList<StudentEntry>? Students,
    IReadOnlyList<AssignmentRecord>? Assignments,
    IReadOnlyList<QuizRecord>? Quizzes,
    IReadOnlyList<AuditEntry>? Audit);

/// <summary>Báo cáo phòng máy: một file Excel nhiều trang (Tổng quan, Máy, Cấu hình, Sửa chữa, Học sinh, Bài nộp, Thi, Nhật ký).</summary>
public static class ReportWorkbook
{
    private static bool InRange(ReportData d, DateTimeOffset t) => (d.From is null || t >= d.From) && (d.To is null || t < d.To);

    public static void Write(string path, ReportData d)
    {
        using var wb = new XLWorkbook();
        var summary = wb.AddWorksheet("Tổng quan");
        var lines = new List<(string, object?)>
        {
            ("Phòng", d.Room),
            ("Giáo viên / máy GV", d.Teacher),
            ("Thời điểm xuất", d.GeneratedAt),
            ("Khoảng thời gian", d.From is null && d.To is null ? "Toàn bộ"
                : $"{d.From?.ToLocalTime():dd/MM/yyyy} – {d.To?.AddDays(-1).ToLocalTime():dd/MM/yyyy}"),
        };

        if (d.Machines is { } machines)
        {
            lines.Add(("Số máy", machines.Count));
            lines.Add(("Máy đang trực tuyến", machines.Count(m => m.Status.StartsWith("Trực tuyến", StringComparison.Ordinal))));
            var ws = wb.AddWorksheet("Máy");
            ExcelTables.Write(ws, 1, ["Máy", "Trạng thái", "Người dùng", "Học sinh", "Địa chỉ IP", "MAC", "Phiên bản Agent", "Lần cuối thấy"],
                machines.Select(m => new object?[] { m.Machine, m.Status, m.User, m.Student, m.Address, m.Mac, m.AgentVersion, m.LastSeen }).ToList(), "May");
        }

        if (d.Inventory is { } inventory)
        {
            int warn = inventory.Count(r => InventoryHealth.Warnings(r).Count > 0);
            lines.Add(("Máy đã kiểm tra cấu hình", inventory.Count));
            lines.Add(("Máy có cảnh báo phần cứng/mạng", warn));
            var ws = wb.AddWorksheet("Cấu hình");
            ExcelTables.Write(ws, 1,
                ["Máy", "Cảnh báo", "Hệ điều hành", "CPU", "Nhân", "RAM (GB)", "Ổ hệ thống", "Trống (GB)", "Tổng (GB)", "Card đồ họa", "Màn hình",
                 "Hãng / Model", "IP", "MAC", "Tốc độ mạng (Mbps)", "Ping cổng mạng (ms)", "DNS (ms)", "Internet (ms)", "Nhiệt độ (°C)", "Chạy liên tục (giờ)", "Kiểm tra lúc"],
                inventory.Select(r =>
                {
                    var disk = r.SystemDisk;
                    var nic = r.MainNic;
                    return new object?[]
                    {
                        r.Machine, string.Join("; ", InventoryHealth.Warnings(r)), r.Os, r.Cpu, r.Cores, Math.Round(r.RamBytes / (double)(1L << 30), 1),
                        disk?.Name.TrimEnd('\\'), disk is null ? null : Math.Round(disk.Free / (double)(1L << 30), 1),
                        disk is null ? null : Math.Round(disk.Total / (double)(1L << 30), 1), r.Gpu, r.Screen,
                        string.Join(" ", new[] { r.Manufacturer, r.Model }.Where(x => !string.IsNullOrWhiteSpace(x))),
                        nic is null ? null : string.Join(", ", nic.Ipv4), nic?.Mac, nic?.SpeedMbps,
                        r.Net.GatewayPingMs, r.Net.DnsMs, r.Net.InternetMs, r.MaxCelsius, Math.Round(r.UptimeSeconds / 3600.0, 1), r.CheckedAt,
                    };
                }).ToList(), "CauHinh");
        }

        if (d.Repairs is { } repairs)
        {
            var list = repairs.Where(e => e.IsOpen || InRange(d, e.ReportedAt) || (e.FixedAt is { } f && InRange(d, f))).ToList();
            lines.Add(("Lỗi chưa sửa xong", repairs.Count(e => e.IsOpen)));
            lines.Add(("Lỗi đã sửa trong kỳ", list.Count(e => !e.IsOpen)));
            var ws = wb.AddWorksheet("Sửa chữa");
            ExcelTables.Write(ws, 1, ["Máy", "Loại", "Mô tả lỗi", "Trạng thái", "Ngày báo", "Người báo", "Cách xử lý", "Ngày xong"],
                list.Select(e => new object?[] { e.Machine, e.Category, e.Issue, RepairStatus.Label(e.Status), e.ReportedAt, e.ReportedBy, e.Action, e.FixedAt }).ToList(), "SuaChua");
        }

        if (d.Students is { } students)
        {
            lines.Add(("Học sinh trong danh sách", students.Count));
            var ws = wb.AddWorksheet("Học sinh");
            ExcelTables.Write(ws, 1, StudentExcel.Headers,
                students.Select((s, i) => new object?[] { s.Number ?? i + 1, s.FullName, s.StudentCode, s.ClassName, s.Machine }).ToList(), "HocSinh");
        }

        if (d.Assignments is { } assignments)
        {
            var list = assignments.Where(a => InRange(d, a.GivenAt)).OrderBy(a => a.GivenAt).ToList();
            lines.Add(("Bài đã giao", list.Count));
            var rows = new List<object?[]>();
            foreach (var a in list)
            {
                // Bài có danh sách lớp: đủ mọi em, kể cả em chưa nộp
                if (a.Roster.Count > 0)
                {
                    foreach (var row in AssignmentStatus.StudentRows(a, d.GeneratedAt))
                        rows.Add([a.Args.Title, a.ClassName, a.GivenAt, a.Args.Due, row.Machine, row.Kind == StudentRowKind.Unknown ? "Chưa rõ học sinh"
                            : row.Kind == StudentRowKind.Outside ? row.Name + " (ngoài danh sách)" : row.Name, row.Text, row.Last?.ReceivedAt,
                            row.Last is null ? null : string.Join(", ", row.Last.Files), row.Last?.Receipt, row.No, a.Grade(AssignmentGrading.KeyOf(a, row))?.Score, a.Grade(AssignmentGrading.KeyOf(a, row))?.Comment]);
                    continue;
                }
                foreach (var row in AssignmentStatus.Rows(a, d.GeneratedAt))
                    rows.Add([a.Args.Title, a.ClassName, a.GivenAt, a.Args.Due, row.Machine, row.Students, row.Text, row.Last?.ReceivedAt,
                        row.Last is null ? null : string.Join(", ", row.Last.Files), row.Last?.Receipt, null,
                        a.Grade(AssignmentGrading.MachineKey(row.Machine))?.Score, a.Grade(AssignmentGrading.MachineKey(row.Machine))?.Comment]);
            }
            var ws = wb.AddWorksheet("Bài nộp");
            ExcelTables.Write(ws, 1, ["Bài", "Lớp", "Giao lúc", "Hạn nộp", "Máy", "Học sinh", "Trạng thái", "Nộp lúc", "File", "Mã kiểm tra", "STT trong lớp", "Điểm", "Nhận xét"], rows, "BaiNop");
        }

        if (d.Quizzes is { } quizzes)
        {
            var list = quizzes.Where(q => InRange(d, q.StartedAt)).OrderBy(q => q.StartedAt).ToList();
            lines.Add(("Bài thi / bình chọn", list.Count));
            var rows = new List<object?[]>();
            foreach (var q in list)
            {
                foreach (string m in q.Machines.Concat(q.Results.Keys).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
                {
                    q.Results.TryGetValue(m, out var r);
                    rows.Add([q.Args.Title, q.Args.Mode == QuizModes.Poll ? "Bình chọn" : "Thi", q.StartedAt, m, r?.StudentName,
                        r is null ? "Chưa làm" : r.Final ? "Đã nộp" : "Đang làm", r?.Score, r?.Max, r?.Correct, q.Key.Count, r?.UpdatedAt]);
                }
            }
            var ws = wb.AddWorksheet("Thi");
            ExcelTables.Write(ws, 1, ["Bài", "Loại", "Bắt đầu", "Máy", "Học sinh", "Trạng thái", "Điểm", "Điểm tối đa", "Số câu đúng", "Số câu", "Cập nhật"], rows, "Thi");
        }

        if (d.Audit is { } audit)
        {
            var list = audit.Where(e => InRange(d, e.Ts)).ToList();
            lines.Add(("Thao tác trong nhật ký", list.Count));
            var ws = wb.AddWorksheet("Nhật ký");
            ExcelTables.Write(ws, 1, ["Thời gian", "Thao tác", "Chi tiết"],
                list.Select(e => new object?[] { e.Ts, e.Action, Compact(e.Data) }).ToList(), "NhatKy");
        }

        for (int i = 0; i < lines.Count; i++)
        {
            summary.Cell(i + 3, 1).Value = lines[i].Item1;
            var cell = summary.Cell(i + 3, 2);
            switch (lines[i].Item2)
            {
                case DateTimeOffset t: cell.Value = t.ToLocalTime().DateTime; cell.Style.DateFormat.Format = "dd/MM/yyyy HH:mm"; break;
                case int n: cell.Value = n; break;
                case { } o: cell.Value = o.ToString(); break;
            }
            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Left;
        }
        summary.Cell(1, 1).Value = $"Báo cáo phòng máy {d.Room}";
        summary.Cell(1, 1).Style.Font.Bold = true;
        summary.Cell(1, 1).Style.Font.FontSize = 16;
        summary.Range(3, 1, lines.Count + 2, 1).Style.Font.Bold = true;
        summary.Column(1).Width = 34;
        summary.Column(2).Width = 40;
        wb.SaveAs(path);
    }

    private static readonly JsonSerializerOptions ReadableJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string Compact(JsonElement data)
    {
        string s = data.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? "" : JsonSerializer.Serialize(data, ReadableJson);
        return s.Length > 500 ? s[..500] + "…" : s;
    }
}
