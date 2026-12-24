using ClosedXML.Excel;
using QLPM.Core.Classroom;

namespace QLPM.Reports;

/// <summary>Bảng điểm của một bài: mỗi em một dòng, cả em chưa nộp. Bài không có danh sách lớp thì mỗi máy một dòng.</summary>
public static class GradeExcel
{
    public static string SuggestedName(AssignmentRecord record) =>
        AssignmentLimits.SafeFolderName($"Bảng điểm - {record.Args.Title}{(record.ClassName is { Length: > 0 } c ? " - " + c : "")}", "Bảng điểm") + ".xlsx";

    public static void Write(string path, AssignmentRecord record, DateTimeOffset now)
    {
        var states = record.Roster.Count == 0
            ? AssignmentStatus.Rows(record, now).ToDictionary(r => AssignmentGrading.MachineKey(r.Machine), r => r.Text)
            : AssignmentStatus.StudentRows(record, now).GroupBy(r => AssignmentGrading.KeyOf(record, r)).ToDictionary(g => g.Key, g => g.First().Text);
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Bảng điểm");
        ExcelTables.Write(ws, 1, ["STT", "Họ và tên", "Máy", "Trạng thái nộp", "Muộn (phút)", "Điểm", "Nhận xét", "Trạng thái chấm"],
            AssignmentGrading.Targets(record, now).Select((t, i) => new object?[]
            {
                record.Roster.Count == 0 ? i + 1 : t.No, t.Name.Length > 0 ? t.Name : record.Roster.Count == 0 ? null : "Chưa rõ học sinh", t.Machine, states[t.Key],
                t.Last is { } last && AssignmentStatus.LateBy(record, last) is { } late ? (int)Math.Ceiling(late.TotalMinutes) : null,
                t.Grade?.Score, t.Grade?.Comment, AssignmentGrading.StateText(t, record.Args.MaxSubmitMB),
            }).ToList(), "BangDiem");
        wb.SaveAs(path);
    }
}
