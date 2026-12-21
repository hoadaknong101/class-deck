using ClosedXML.Excel;
using QLPM.Core.Classroom;

namespace QLPM.Reports;

/// <summary>Bảng điểm thi trắc nghiệm (.xlsx): trang "Bảng điểm" gộp mọi ca của kỳ thi, mỗi ca thêm một trang đáp án từng câu.</summary>
public static class QuizExcel
{
    public static readonly string[] Headers =
        ["STT", "Họ và tên", "Ca", "Máy", "TG làm (phút)", "Nộp lúc", "Trắc nghiệm", "Đúng/Sai", "Trả lời ngắn", "Tổng điểm", "Thang 10", "Trạng thái", "Vi phạm"];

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
        if (record is null) return [index, name, null, null, null, null, null, null, null, null, null, "Chưa thi", null];
        var b = QuizBreakdown.Of(record.Key, r);
        bool done = r?.Final == true;
        double? minutes = done && !record.InLobby ? Math.Round((r!.UpdatedAt - record.StartedAt).TotalMinutes, 1) : null;
        return
        [
            index, name, record.IsSession ? record.Session : null, machine, minutes, done ? r!.UpdatedAt : null,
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

    private static string KeyText(QuizKeyQuestion k)
    {
        var q = k.Question;
        if (q.IsText) return (k.Answer ?? "").Replace("\n", " | ");
        if (q.IsTrueFalse) return string.Concat(q.Choices.Select((_, i) => k.Correct.Contains(i) ? 'Đ' : 'S'));
        if (q.IsOrder || q.IsMapping) return string.Join(",", k.Correct);
        return string.Concat(k.Correct.Order().Select(i => (char)('A' + i)));
    }
}
