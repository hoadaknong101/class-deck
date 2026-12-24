using System.Globalization;

namespace QLPM.Core.Classroom;

/// <summary>Một lớp trong danh sách lên lớp. <paramref name="Suggested"/>: đánh dấu sẵn. <paramref name="Note"/>: vì sao không đánh dấu.</summary>
public sealed record PromotionItem(SchoolClass Source, string NewName, bool Suggested, string? Note);

/// <summary>Lên lớp đầu năm: tạo lớp của năm học kế tiếp từ lớp cũ. Lớp cũ giữ nguyên vì điểm và bài đi theo id lớp.</summary>
public static class ClassPromotion
{
    private static readonly string[] FinalGrades = ["5", "9", "12"];

    /// <summary>"2026-2027" → "2027-2028".</summary>
    public static string NextYear(string schoolYear)
    {
        int start = int.Parse(schoolYear.AsSpan(0, 4), CultureInfo.InvariantCulture) + 1;
        return $"{start}-{start + 1}";
    }

    /// <summary>Khối kế tiếp; khối không phải số thì null.</summary>
    public static string? NextGrade(string grade) =>
        int.TryParse(grade, NumberStyles.None, CultureInfo.InvariantCulture, out int g) ? (g + 1).ToString(CultureInfo.InvariantCulture) : null;

    /// <summary>Các lớp của một năm học kèm tên lớp mới gợi ý.</summary>
    public static IReadOnlyList<PromotionItem> Plan(IReadOnlyList<SchoolClass> classes, string fromYear)
    {
        string year = NextYear(fromYear);
        return classes.Where(c => c.SchoolYear == fromYear).Select(c =>
        {
            string? grade = NextGrade(c.Grade), prefix = ClassBook.GradeFromClassName(c.Name);
            string name = c.Name.Trim();
            if (grade is not null && prefix == c.Grade && c.Grade != "12") name = grade + name[name.TakeWhile(char.IsDigit).Count()..];
            string? note = Existing(classes, name, c.Subject, year) ? $"Đã có lớp {name} năm học {year}"
                : FinalGrades.Contains(c.Grade) ? "Lớp cuối cấp"
                : grade is null ? "Khối không phải số, tự điền tên lớp mới"
                : prefix is not null && prefix != c.Grade ? $"Tên lớp không khớp khối {c.Grade}"
                : null;
            return new PromotionItem(c, name, note is null, note);
        }).ToList();
    }

    private static bool Existing(IEnumerable<SchoolClass> classes, string name, string subject, string year) =>
        classes.Any(c => c.SchoolYear == year && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)
                         && string.Equals(c.Subject, subject, StringComparison.OrdinalIgnoreCase));

    /// <summary>" 2026-2027" khi còn lớp khác cùng tên ở năm học khác, để phân biệt trong ô chọn. Không trùng thì rỗng.</summary>
    public static string YearSuffix(SchoolClass c, IReadOnlyList<SchoolClass> all) =>
        all.Any(o => o.SchoolYear != c.SchoolYear && string.Equals(o.Name, c.Name, StringComparison.OrdinalIgnoreCase)) ? " " + c.SchoolYear : "";

    /// <summary>Lớp mới (chưa lưu). Khối theo tên lớp mới, tên không có số thì khối cũ cộng một.</summary>
    public static SchoolClass Promote(SchoolClass source, string newName)
    {
        var c = source.Clone();
        c.Id = ClassBook.NewId();
        c.Name = newName;
        c.Grade = ClassBook.GradeFromClassName(newName) ?? NextGrade(source.Grade) ?? source.Grade;
        c.SchoolYear = NextYear(source.SchoolYear);
        return c;
    }

    /// <summary>
    /// Năm học nguồn chọn sẵn: năm còn lớp chưa lên. Tháng 8 đến 12 ưu tiên năm học trước, tháng khác ưu tiên năm học hiện tại.
    /// Không có lớp nào thì null.
    /// </summary>
    public static string? SuggestYear(IReadOnlyList<SchoolClass> classes, DateTime now)
    {
        var years = classes.Select(c => c.SchoolYear).Distinct().OrderDescending(StringComparer.Ordinal).ToList();
        var pending = years.Where(y => Plan(classes, y).Any(i => i.Suggested)).ToList();
        // Tháng 8 năm N: năm học trước là (N-1)-N. Tháng 5 năm N: năm học hiện tại cũng là (N-1)-N.
        string preferred = $"{now.Year - 1}-{now.Year}";
        return pending.Contains(preferred) ? preferred : pending.FirstOrDefault() ?? years.FirstOrDefault();
    }
}
