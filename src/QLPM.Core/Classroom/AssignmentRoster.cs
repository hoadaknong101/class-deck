using QLPM.Core.Protocol;

namespace QLPM.Core.Classroom;

/// <summary>Một học sinh trong danh sách lớp chụp lúc giao. <see cref="No"/> là số thứ tự từ 1, cũng là khóa gửi cho máy HS.</summary>
public sealed record AssignmentStudent(int No, string StudentId, string FullName);

/// <summary>Phần của danh sách lớp gửi xuống máy HS: không có mã học sinh hay ngày sinh.</summary>
public sealed record RosterName(int No, string Name);

/// <summary>Một người nộp. <see cref="No"/> null là tên tự gõ hoặc chưa khớp danh sách.</summary>
public sealed record Submitter(string Name, int? No = null);

/// <summary>Agent → Console: các em vừa chọn tên trên máy này. Chỉ gửi cho bài có <see cref="AssignmentArgs.ReportNames"/>.</summary>
public sealed record AssignmentNamesMessage(string AssignmentId, List<Submitter> Names) : Message;

/// <summary>Luật về danh sách lớp và người nộp (specs/001-giao-bai/contracts/giao-thuc.md mục 6).</summary>
public static class AssignmentRoster
{
    public const int MaxStudents = 200, MaxName = 80, MaxSubmitters = 2;

    /// <summary>Hai tên ghép lại vẫn phải lọt giới hạn 60 ký tự của tên thư mục.</summary>
    private const int MaxFolderName = 28;

    /// <summary>Chụp danh sách lớp. Sửa lớp sau đó không đổi bài đã giao.</summary>
    public static List<AssignmentStudent> Snapshot(IEnumerable<ClassStudent> students) =>
        students.Select(s => (s.Id, Name: QuizNames.Clean(s.FullName))).Where(s => s.Name.Length > 0).Take(MaxStudents)
            .Select((s, i) => new AssignmentStudent(i + 1, s.Id, s.Name)).ToList();

    public static List<RosterName>? ForStudents(IReadOnlyList<AssignmentStudent> roster) =>
        roster.Count == 0 ? null : roster.Select(s => new RosterName(s.No, Cut(s.FullName, MaxName))).ToList();

    public static bool IsValidRoster(IReadOnlyList<RosterName>? roster)
    {
        if (roster is null) return true;
        var numbers = new HashSet<int>();
        return roster.Count <= MaxStudents && roster.All(r => r is { No: >= 1 and <= MaxStudents, Name.Length: >= 1 and <= MaxName } && numbers.Add(r.No));
    }

    /// <summary>Null là hợp lệ: một hoặc hai người, không trùng số thứ tự, không trùng tên tự gõ.</summary>
    public static string? Validate(IReadOnlyList<Submitter>? people)
    {
        if (people is not { Count: >= 1 and <= MaxSubmitters }) return "bad-submitters";
        foreach (var p in people)
            if (p is null || QuizNames.Clean(p.Name).Length is 0 or > MaxName || p.No is < 1 or > MaxStudents) return "bad-submitters";
        return people.Count == 2 && SamePerson(people[0], people[1]) ? "bad-submitters" : null;
    }

    /// <summary>Cùng số thứ tự, hoặc cùng tên khi có người không có số. Hai bạn trùng tên mà khác số là hai người.</summary>
    public static bool SamePerson(Submitter a, Submitter b) => a.No is { } x && b.No is { } y ? x == y : QuizNames.Same(a.Name, b.Name);

    public static string Join(IEnumerable<Submitter> people) => string.Join(" + ", people.Select(p => p.Name));

    /// <summary>Tên thư mục bài nộp: hai người thì mỗi tên cắt còn 28 ký tự.</summary>
    public static string FolderName(IReadOnlyList<Submitter> people) => people.Count == 1 ? people[0].Name : string.Join(" + ", people.Select(p => Cut(p.Name, MaxFolderName)));

    /// <summary>
    /// Khớp từng người với danh sách: số thứ tự và tên cùng đúng, rồi mới tới tên khớp đúng một em. Trùng tên mà không có số thì không đoán.
    /// Hai người khớp cùng một em thì giữ một.
    /// </summary>
    public static List<Submitter> Match(IReadOnlyList<AssignmentStudent> roster, IEnumerable<Submitter> people)
    {
        var result = new List<Submitter>();
        foreach (var p in people)
        {
            string name = QuizNames.Clean(p.Name);
            bool Same(AssignmentStudent s) => QuizNames.Same(s.FullName, name) || QuizNames.Same(Cut(s.FullName, MaxName), name);
            var student = roster.FirstOrDefault(s => s.No == p.No && Same(s));
            if (student is null && roster.Where(Same).Take(2).ToList() is [var only]) student = only;
            var matched = student is null ? new Submitter(name) : new Submitter(student.FullName, student.No);
            if (!result.Any(r => SamePerson(r, matched))) result.Add(matched);
        }
        return result;
    }

    /// <summary>Người đứng tên một lần nộp. Bài từ bản cũ chỉ có một tên.</summary>
    public static IReadOnlyList<Submitter> Of(SubmissionRecord submission) =>
        submission.Submitters is { Count: > 0 } people ? people : [new Submitter(submission.StudentName)];

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max].TrimEnd();
}
