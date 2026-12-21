using ClosedXML.Excel;
using QLPM.Core.Classroom;

namespace QLPM.Reports;

/// <summary>Bảng điểm thi trắc nghiệm (.xlsx): trang "Bảng điểm" gộp mọi ca của kỳ thi, mỗi ca thêm một trang đáp án từng câu.</summary>
public static class QuizExcel
{
    public static readonly string[] Headers =
        ["STT", "Họ và tên", "Ca", "Mã đề", "Máy", "TG làm (phút)", "Nộp lúc", "Trắc nghiệm", "Đúng/Sai", "Trả lời ngắn", "Tổng điểm", "Thang 10", "Trạng thái", "Vi phạm"];

    /// <summary>Kỳ thi nhiều ca: <paramref name="entries"/> từ <see cref="QuizBook.RunResults"/>.</summary>
    public static void ExportRun(string path, IReadOnlyList<QuizRecord> sessions, IReadOnlyList<ExamRunEntry> entries)
    {
        using var wb = new XLWorkbook();
        var first = sessions[0];
        double max = first.Key.Sum(k => k.Question.Points);
        var ws = wb.AddWorksheet("Bảng điểm");
        ws.Cell(1, 1).Value = first.Args.Title;
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 14;
        ws.Cell(2, 1).Value = (first.ClassName is { Length: > 0 } c ? $"Lớp {c} · " : "") + $"{sessions.Count} ca · {first.Key.Count} câu · tối đa {max:0.##} điểm";
        var rows = entries.Select(e => Row(e.Index, e.StudentName, e.Record, e.Machine, e.Result, max)).ToList();
        ExcelTables.Write(ws, 4, Headers, rows, "BangDiem");
        QuestionSheet(wb, sessions);
        foreach (var s in sessions) AnswerSheet(wb, s, $"Ca {s.Session}");
        wb.SaveAs(path);
    }

    /// <summary>Một bài thi đơn (không theo ca).</summary>
    public static void ExportRecord(string path, QuizRecord record)
    {
        using var wb = new XLWorkbook();
        double max = record.Key.Sum(k => k.Question.Points);
        var ws = wb.AddWorksheet("Bảng điểm");
        ws.Cell(1, 1).Value = record.Args.Title;
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 14;
        var machines = record.Machines.Concat(record.Results.Keys).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        var rows = machines.Select((m, i) =>
        {
            record.Results.TryGetValue(m, out var r);
            return Row(i + 1, record.Joined.GetValueOrDefault(m) ?? r?.StudentName ?? "", record, m, r, max);
        }).ToList();
        ExcelTables.Write(ws, 3, Headers, rows, "BangDiem");
        AnswerSheet(wb, record, "Đáp án HS");
        wb.SaveAs(path);
    }

    private static object?[] Row(int index, string name, QuizRecord? record, string? machine, QuizResult? r, double max)
    {
        if (record is null) return [index, name, null, null, null, null, null, null, null, null, null, null, "Chưa thi", null];
        var b = QuizBreakdown.Of(record.Key, r);
        bool done = r?.Final == true;
        double? minutes = done && !record.InLobby ? Math.Round(record.WorkTime(r!.UpdatedAt).TotalMinutes, 1) : null;
        string? code = machine is null ? null : record.Codes.GetValueOrDefault(machine);
        return
        [
            index, name, record.IsSession ? record.Session : null, code, machine, minutes, done ? r!.UpdatedAt : null,
            b.HasChoice && r is not null ? b.Choice : null, b.HasTrueFalse && r is not null ? b.TrueFalse : null, b.HasShort && r is not null ? b.Short : null,
            r?.Score, r?.Score is { } s ? ExamPaper.ToScale10(s, max) : null,
            done ? "Đã nộp" : record.StoppedAt is not null ? "Không nộp" : "Đang thi",
            machine is null ? null : record.Violations(machine),
        ];
    }

    private static void AnswerSheet(XLWorkbook wb, QuizRecord record, string name)
    {
        var ws = wb.AddWorksheet(name);
        var headers = new List<string> { "Máy", "Học sinh", "Điểm" };
        headers.AddRange(record.Key.Select((k, i) => $"Câu {i + 1}"));
        var rows = record.Results.Values.OrderBy(r => r.Machine, StringComparer.OrdinalIgnoreCase).Select(r =>
        {
            var row = new List<object?> { r.Machine, record.Joined.GetValueOrDefault(r.Machine) ?? r.StudentName, r.Score };
            row.AddRange(record.Key.Select(k => (object?)QuizScoring.AnswerText(k.Question, r.Answers, r.Texts)));
            return row.ToArray();
        }).ToList();
        // dòng đáp án đúng đầu bảng
        var key = new List<object?> { "", "ĐÁP ÁN", record.Key.Sum(k => k.Question.Points) };
        key.AddRange(record.Key.Select(k => (object?)KeyText(k)));
        rows.Insert(0, key.ToArray());
        ExcelTables.Write(ws, 1, headers, rows, "DapAn" + record.Session + Math.Abs(record.Args.Id.GetHashCode() % 10000));
    }

    private static string KeyText(QuizKeyQuestion k) => QuizBook.KeyText(k);

    /// <summary>Trang "Phân tích câu": tỉ lệ đúng từng câu, phương án sai nhiều nhất.</summary>
    private static void QuestionSheet(XLWorkbook wb, IReadOnlyList<QuizRecord> sessions)
    {
        var stats = QuestionStat.Analyze(sessions);
        if (stats.Count == 0) return;
        var ws = wb.AddWorksheet("Phân tích câu");
        string[] headers = ["Câu", "Nội dung", "Dạng", "Điểm", "Số bài", "Làm đúng", "Tỉ lệ đúng (%)", "Điểm TB", "Đáp án", "Sai nhiều nhất"];
        var rows = stats.Select(q => new object?[]
        {
            q.Number, q.Text, q.Kind, q.Points, q.Answered, q.Right, Math.Round(q.RightRate * 100, 1), q.AverageScore, q.Key, q.CommonWrong,
        }).ToList();
        ExcelTables.Write(ws, 1, headers, rows, "PhanTichCau");
    }

    /// <summary>Hồ sơ tiến bộ của một lớp: điểm thang 10 qua các kỳ thi.</summary>
    public static void ExportProgress(string path, string title, ProgressMatrix m)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Tiến bộ");
        ws.Cell(1, 1).Value = "Tiến bộ học sinh · " + title;
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 14;
        var headers = new List<string> { "STT", "Họ và tên" };
        headers.AddRange(m.Columns.Select((c, i) => $"{i + 1}. {c.Title} ({c.At.ToLocalTime():dd/MM/yyyy})"));
        headers.Add("Điểm TB");
        headers.Add("Xu hướng");
        var rows = m.Rows.Select((r, i) =>
        {
            var row = new List<object?> { i + 1, r.Name + (r.InClass ? "" : " (ngoài DS)") };
            row.AddRange(r.Scores.Select(x => (object?)x));
            row.Add(r.Average);
            row.Add(r.Trend);
            return row.ToArray();
        }).ToList();
        // tên cột bảng Excel phải khác nhau: kỳ thi trùng tên đã có số thứ tự đứng trước
        ExcelTables.Write(ws, 3, headers, rows, "TienBo");
        wb.SaveAs(path);
    }

    /// <summary>Bảng xếp hạng (cửa sổ Thống kê &amp; xếp hạng): thống kê chung, xếp loại, danh sách hạng.</summary>
    public static void ExportRanking(string path, string title, string subtitle, QuizStatsResult stats)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Xếp hạng");
        ws.Cell(1, 1).Value = title;
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 14;
        ws.Cell(2, 1).Value = subtitle;
        string[] headers = ["Hạng", "Họ và tên", "Lớp", "Điểm (thang 10)", "Xếp loại", "Thời gian (phút)", "Danh hiệu", "Ca", "Máy"];
        var rows = stats.Ranking.Select(r => new object?[]
        {
            r.Rank, r.Name, r.ClassName, r.Score10, r.Grade, r.Time is { } t ? Math.Round(t.TotalMinutes, 1) : null, r.Title, r.Session, r.Machine,
        }).ToList();
        ExcelTables.Write(ws, 4, headers, rows, "XepHang");

        var st = wb.AddWorksheet("Thống kê");
        var lines = new List<object?[]>
        {
            new object?[] { "Đã nộp", $"{stats.Submitted}/{stats.Total}" },
            new object?[] { "Điểm trung bình", stats.Average },
            new object?[] { "Trung vị", stats.Median },
            new object?[] { "Thời gian TB (phút)", stats.AverageTime is { } at ? Math.Round(at.TotalMinutes, 1) : null },
            new object?[] { "Cao nhất", stats.Highest },
            new object?[] { "Thấp nhất", stats.Lowest },
            new object?[] { "Tỉ lệ đạt ≥ 5 (%)", Math.Round(stats.PassRate * 100, 1) },
            new object?[] { "Tỉ lệ giỏi ≥ 8 (%)", Math.Round(stats.GoodRate * 100, 1) },
        };
        lines.AddRange(ScoreGrades.All.Select(g => new object?[] { $"{g} ({ScoreGrades.Range(g)})", stats.Grades.GetValueOrDefault(g) }));
        lines.AddRange(stats.Histogram.Select((n, i) => new object?[] { $"Phổ điểm {i}–{i + 1}", n }));
        ExcelTables.Write(st, 1, ["Chỉ số", "Giá trị"], lines, "ThongKe");
        wb.SaveAs(path);
    }

}
