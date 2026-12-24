using System.Globalization;
using System.Text;
using System.Text.Json;
using QLPM.Core.Admin;

namespace QLPM.Core.Classroom;

/// <summary>Một học sinh trong lớp (hồ sơ theo vnEdu: mã, họ tên, ngày sinh, giới tính).</summary>
public sealed class ClassStudent
{
    public string Id { get; set; } = ClassBook.NewId();
    public string FullName { get; set; } = "";
    /// <summary>Mã học sinh (vnEdu / mã định danh).</summary>
    public string? Code { get; set; }
    /// <summary>Ngày sinh dạng dd/MM/yyyy (như vnEdu); có thể trống hoặc chỉ có năm.</summary>
    public string? BirthDate { get; set; }
    /// <summary>"Nam", "Nữ" hoặc trống.</summary>
    public string? Gender { get; set; }
    public string? Note { get; set; }

    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(FullName) || FullName.Length > 100) return "Họ tên trống hoặc dài quá 100 ký tự.";
        if ((Code?.Length ?? 0) > 40) return "Mã học sinh dài quá 40 ký tự.";
        if (BirthDate is { Length: > 0 } b && ClassBook.NormalizeDate(b) is null) return $"Ngày sinh \"{b}\" không đúng dạng ngày/tháng/năm.";
        if ((Note?.Length ?? 0) > 500) return "Ghi chú dài quá 500 ký tự.";
        return null;
    }

    public ClassStudent Clone() => (ClassStudent)MemberwiseClone();
}

/// <summary>Một lớp học: tên, khối, môn, năm học, GV và danh sách học sinh.</summary>
public sealed class SchoolClass
{
    public string Id { get; set; } = ClassBook.NewId();
    public string Name { get; set; } = "";
    /// <summary>Khối: "6" … "12" hoặc khối GV tự thêm.</summary>
    public string Grade { get; set; } = "";
    public string Subject { get; set; } = "";
    /// <summary>"2026-2027".</summary>
    public string SchoolYear { get; set; } = "";
    public string? Teacher { get; set; }
    public string? Note { get; set; }
    public List<ClassStudent> Students { get; set; } = [];
    public DateTimeOffset UpdatedAt { get; set; }

    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 40) return "Tên lớp trống hoặc dài quá 40 ký tự.";
        if (string.IsNullOrWhiteSpace(Grade) || Grade.Length > 20) return "Chưa chọn khối.";
        if (Subject.Length > 60) return "Tên môn dài quá 60 ký tự.";
        if (!ClassBook.IsSchoolYear(SchoolYear)) return "Năm học phải có dạng 2026-2027.";
        if ((Teacher?.Length ?? 0) > 80) return "Tên GV dài quá 80 ký tự.";
        if (Students.Count > ClassBook.MaxStudentsPerClass) return $"Một lớp tối đa {ClassBook.MaxStudentsPerClass} học sinh.";
        return Students.Select(s => s.Validate()).FirstOrDefault(e => e is not null);
    }

    /// <summary>"Lớp 7 (Khối 7 • Tin học • 2026-2027)".</summary>
    public string Describe() => $"Lớp {Name} (Khối {Grade}" + (Subject.Length > 0 ? $" • {Subject}" : "") + $" • {SchoolYear})";

    public SchoolClass Clone()
    {
        var c = (SchoolClass)MemberwiseClone();
        c.Students = Students.Select(s => s.Clone()).ToList();
        return c;
    }
}

/// <summary>
/// Sổ lớp học của GV (classes.json trong thư mục dữ liệu GV): các lớp, khối, học sinh. Mọi thao tác ghi file ngay.
/// Danh sách trả ra là bản sao: sửa xong gọi <see cref="SaveClass"/>.
/// </summary>
public sealed class ClassBook
{
    public const int MaxClasses = 500, MaxStudentsPerClass = 200;
    public static readonly string[] DefaultGrades = ["6", "7", "8", "9", "10", "11", "12"];

    private sealed class Data
    {
        public List<string> Grades { get; set; } = [.. DefaultGrades];
        public List<SchoolClass> Classes { get; set; } = [];
    }

    private readonly string _path;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private Data _data;

    public ClassBook(string path, TimeProvider? time = null)
    {
        _path = path;
        _time = time ?? TimeProvider.System;
        _data = RoomFiles.Load<Data>(path) ?? new Data();
        _data.Grades = (_data.Grades ?? []).Select(NormalizeGrade).Where(g => g.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        _data.Classes ??= [];
        foreach (var c in _data.Classes) c.Grade = NormalizeGrade(c.Grade);
        int before = _data.Classes.Count;
        _data.Classes = _data.Classes.Where(c => c.Validate() is null).ToList();
        if (_data.Classes.Count < before) RoomFiles.KeepCopy(path); // lớp bị loại sẽ mất ở lần lưu sau
    }

    public static string DefaultPath => Path.Combine(QlpmPaths.UserDataDir, "classes", "classes.json");

    public event Action? Changed;

    public IReadOnlyList<SchoolClass> Classes
    {
        get { lock (_lock) return _data.Classes.Select(c => c.Clone()).OrderBy(c => c, ClassOrder.Instance).ToList(); }
    }

    public SchoolClass? Get(string id) { lock (_lock) return _data.Classes.FirstOrDefault(c => c.Id == id)?.Clone(); }

    /// <summary>Khối: mặc định 6–12, thêm các khối GV tự tạo và khối của các lớp đang có.</summary>
    public IReadOnlyList<string> Grades
    {
        get
        {
            lock (_lock)
                return _data.Grades.Concat(_data.Classes.Select(c => c.Grade)).Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(g => g, GradeOrder.Instance).ToList();
        }
    }

    public IReadOnlyList<string> Subjects { get { lock (_lock) return Distinct(_data.Classes.Select(c => c.Subject)); } }
    public IReadOnlyList<string> SchoolYears { get { lock (_lock) return Enumerable.Reverse(Distinct(_data.Classes.Select(c => c.SchoolYear))).ToList(); } }

    private static List<string> Distinct(IEnumerable<string> values) =>
        values.Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();

    public string? AddGrade(string grade)
    {
        grade = NormalizeGrade(grade);
        if (grade.Length is 0 or > 20) return "Tên khối từ 1 đến 20 ký tự.";
        lock (_lock)
        {
            if (Grades.Contains(grade, StringComparer.OrdinalIgnoreCase)) return $"Đã có khối {grade}.";
            _data.Grades.Add(grade);
            Save();
        }
        Changed?.Invoke();
        return null;
    }

    /// <summary>Thêm hoặc sửa lớp (theo Id). Trả lỗi hoặc null. Lớp trùng tên + môn + năm học bị từ chối.</summary>
    public string? SaveClass(SchoolClass cls)
    {
        var c = Clean(cls);
        if (c.Validate() is { } error) return error;
        lock (_lock)
        {
            if (_data.Classes.Any(o => o.Id != c.Id && SameClass(o, c)))
                return $"Đã có lớp {c.Name} môn {(c.Subject.Length > 0 ? c.Subject : "(không ghi)")} năm học {c.SchoolYear}.";
            int index = _data.Classes.FindIndex(o => o.Id == c.Id);
            if (index < 0 && _data.Classes.Count >= MaxClasses) return $"Tối đa {MaxClasses} lớp.";
            c.UpdatedAt = _time.GetUtcNow();
            if (index < 0) _data.Classes.Add(c); else _data.Classes[index] = c;
            Save();
        }
        Changed?.Invoke();
        return null;
    }

    /// <summary>Thêm nhiều lớp mới một lần (lên lớp đầu năm): một lớp lỗi thì không thêm lớp nào. Trả lỗi hoặc null.</summary>
    public string? AddClasses(IReadOnlyList<SchoolClass> classes)
    {
        var added = classes.Select(Clean).ToList();
        lock (_lock)
        {
            if (_data.Classes.Count + added.Count > MaxClasses) return $"Tối đa {MaxClasses} lớp.";
            for (int i = 0; i < added.Count; i++)
            {
                var c = added[i];
                if (c.Validate() is { } error) return $"Lớp \"{c.Name}\": {error}";
                if (_data.Classes.Any(o => o.Id == c.Id || SameClass(o, c))) return $"Đã có lớp {c.Name} năm học {c.SchoolYear}.";
                if (added.Take(i).Any(o => o.Id == c.Id || SameClass(o, c))) return $"Có hai lớp mới cùng tên {c.Name}.";
                c.UpdatedAt = _time.GetUtcNow();
            }
            int before = _data.Classes.Count;
            _data.Classes.AddRange(added);
            try { Save(); }
            catch { _data.Classes.RemoveRange(before, added.Count); throw; }
        }
        Changed?.Invoke();
        return null;
    }

    public bool DeleteClass(string id)
    {
        lock (_lock)
        {
            if (_data.Classes.RemoveAll(c => c.Id == id) == 0) return false;
            Save();
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>Lớp cùng tên + môn + năm học (để gộp khi nhập lại file).</summary>
    public SchoolClass? Find(string name, string subject, string schoolYear)
    {
        var probe = new SchoolClass { Name = Collapse(name), Subject = Collapse(subject), SchoolYear = schoolYear };
        lock (_lock) return _data.Classes.FirstOrDefault(c => SameClass(c, probe))?.Clone();
    }

    private static bool SameClass(SchoolClass a, SchoolClass b) =>
        string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase) && string.Equals(a.Subject, b.Subject, StringComparison.OrdinalIgnoreCase)
        && a.SchoolYear == b.SchoolYear;

    // ───────────── Học sinh ─────────────

    /// <summary>
    /// Đưa danh sách nhập vào lớp. <paramref name="replace"/> = thay cả danh sách; ngược lại gộp: HS trùng mã (hoặc trùng họ tên
    /// + ngày sinh) được cập nhật, HS mới được thêm. Trả (thêm, cập nhật).
    /// </summary>
    public static (int Added, int Updated) Merge(SchoolClass cls, IEnumerable<ClassStudent> incoming, bool replace)
    {
        var list = incoming.Select(Clean).Where(s => s.Validate() is null).ToList();
        if (replace)
        {
            cls.Students = list;
            return (list.Count, 0);
        }
        int added = 0, updated = 0;
        foreach (var s in list)
        {
            var match = cls.Students.FirstOrDefault(o => SameStudent(o, s));
            if (match is null) { cls.Students.Add(s); added++; continue; }
            match.FullName = s.FullName;
            match.Code = s.Code ?? match.Code;
            match.BirthDate = s.BirthDate ?? match.BirthDate;
            match.Gender = s.Gender ?? match.Gender;
            match.Note = s.Note ?? match.Note;
            updated++;
        }
        return (added, updated);
    }

    /// <summary>Hai hồ sơ là một học sinh: cùng mã, hoặc (không có mã) cùng họ tên và ngày sinh.</summary>
    public static bool SameStudent(ClassStudent a, ClassStudent b)
    {
        if (a.Code is { Length: > 0 } ca && b.Code is { Length: > 0 } cb) return string.Equals(ca, cb, StringComparison.OrdinalIgnoreCase);
        return string.Equals(NameKey(a.FullName), NameKey(b.FullName), StringComparison.Ordinal)
               && (a.BirthDate is null || b.BirthDate is null || a.BirthDate == b.BirthDate);
    }

    /// <summary>Các nhóm hồ sơ trùng trong lớp (trùng mã, hoặc trùng họ tên + ngày sinh).</summary>
    public static List<List<ClassStudent>> FindDuplicates(SchoolClass cls)
    {
        var groups = new List<List<ClassStudent>>();
        var used = new HashSet<ClassStudent>();
        foreach (var s in cls.Students)
        {
            if (used.Contains(s)) continue;
            var group = cls.Students.Where(o => !used.Contains(o) && (ReferenceEquals(o, s) || IsDuplicate(o, s))).ToList();
            if (group.Count < 2) continue;
            foreach (var g in group) used.Add(g);
            groups.Add(group);
        }
        return groups;
    }

    private static bool IsDuplicate(ClassStudent a, ClassStudent b)
    {
        if (a.Code is { Length: > 0 } ca && b.Code is { Length: > 0 } cb && string.Equals(ca, cb, StringComparison.OrdinalIgnoreCase)) return true;
        return string.Equals(NameKey(a.FullName), NameKey(b.FullName), StringComparison.Ordinal)
               && (a.BirthDate ?? "") == (b.BirthDate ?? "")
               && !(a.Code is { Length: > 0 } x && b.Code is { Length: > 0 } y && !string.Equals(x, y, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Gộp mỗi nhóm trùng thành hồ sơ đầu tiên (điền các trường còn trống từ hồ sơ sau). Trả số hồ sơ đã bỏ.</summary>
    public static int MergeDuplicates(SchoolClass cls)
    {
        int removed = 0;
        foreach (var group in FindDuplicates(cls))
        {
            var keep = group[0];
            foreach (var other in group.Skip(1))
            {
                keep.Code ??= other.Code;
                keep.BirthDate ??= other.BirthDate;
                keep.Gender ??= other.Gender;
                keep.Note = keep.Note is null ? other.Note : other.Note is null || keep.Note.Contains(other.Note) ? keep.Note : keep.Note + "; " + other.Note;
                cls.Students.Remove(other);
                removed++;
            }
        }
        return removed;
    }

    /// <summary>
    /// "Thêm nhanh nhiều HS": mỗi dòng một học sinh, các cột cách nhau bằng Tab (dán từ Excel), dấu ; hoặc |:
    /// Họ tên [; Ngày sinh] [; Giới tính] [; Mã HS]. Thứ tự cột sau họ tên tự nhận theo dạng dữ liệu.
    /// </summary>
    public static (List<ClassStudent> Students, List<string> Errors) ParseQuickList(string text)
    {
        var students = new List<ClassStudent>();
        var errors = new List<string>();
        int lineNo = 0;
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            lineNo++;
            var parts = raw.Split(['\t', ';', '|'], StringSplitOptions.TrimEntries).Where(p => p.Length > 0).ToList();
            if (parts.Count == 0) continue;
            // dán cả cột STT từ Excel: bỏ số thứ tự đứng đầu
            if (parts.Count > 1 && int.TryParse(parts[0].TrimEnd('.'), out _)) parts.RemoveAt(0);
            var s = new ClassStudent();
            foreach (var p in parts)
            {
                if (s.FullName.Length == 0 && p.Any(char.IsLetter) && Genders.Normalize(p) is null) s.FullName = p;
                else if (s.Gender is null && Genders.Normalize(p) is { } g) s.Gender = g;
                else if (s.BirthDate is null && NormalizeDate(p) is { } d) s.BirthDate = d;
                else if (s.Code is null) s.Code = p;
                else s.Note = s.Note is null ? p : s.Note + " " + p;
            }
            s = Clean(s);
            if (s.Validate() is { } error) errors.Add($"Dòng {lineNo}: {error}");
            else students.Add(s);
        }
        return (students, errors);
    }

    // ───────────── Tiện ích ─────────────

    public static string NewId() => Guid.NewGuid().ToString("N")[..12];

    /// <summary>Năm học hiện tại: từ tháng 8 tính sang năm học mới.</summary>
    public static string CurrentSchoolYear(DateTime now) => now.Month >= 8 ? $"{now.Year}-{now.Year + 1}" : $"{now.Year - 1}-{now.Year}";

    public static bool IsSchoolYear(string s) =>
        s.Length == 9 && s[4] == '-' && int.TryParse(s[..4], out int a) && int.TryParse(s[5..], out int b) && b == a + 1 && a is >= 2000 and <= 2100;

    /// <summary>Khối từ tên lớp: "7" → "7", "10A1" → "10", "6/2" → "6". Không có số đứng đầu thì null.</summary>
    /// <summary>Tên khối không kèm chữ "Khối" (chip và cột Khối tự thêm): "Khối 1", "khoi 10", "K7" → "1", "10", "7".</summary>
    public static string NormalizeGrade(string? grade)
    {
        string g = Collapse(grade ?? "");
        foreach (var prefix in new[] { "khối", "khoi", "khôi", "khối:" })
            if (g.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) { g = g[prefix.Length..].TrimStart(' ', ':', '-'); break; }
        if (g.Length > 1 && (g[0] is 'K' or 'k') && char.IsDigit(g[1])) g = g[1..];
        return g.Trim();
    }
    public static string? GradeFromClassName(string name)
    {
        string digits = new(name.Trim().TakeWhile(char.IsDigit).ToArray());
        return digits.Length is 1 or 2 && int.TryParse(digits, out int g) && g is >= 1 and <= 12 ? g.ToString(CultureInfo.InvariantCulture) : null;
    }

    private static readonly string[] DateFormats =
        ["d/M/yyyy", "d-M-yyyy", "d.M.yyyy", "yyyy-M-d", "d/M/yy", "M/d/yyyy h:mm:ss tt", "d/M/yyyy H:mm:ss", "yyyy-MM-ddTHH:mm:ss"];

    /// <summary>Chuẩn hóa ngày sinh về dd/MM/yyyy. Chỉ có năm (vd. "2014") thì giữ nguyên. Không nhận được thì null.</summary>
    public static string? NormalizeDate(string? s)
    {
        s = s?.Trim();
        if (string.IsNullOrEmpty(s)) return null;
        if (s.Length == 4 && int.TryParse(s, out int year) && year is >= 1900 and <= 2100) return s;
        if (DateTime.TryParseExact(s, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var d) && d.Year is >= 1900 and <= 2100)
            return d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        return null;
    }

    private static SchoolClass Clean(SchoolClass c)
    {
        var x = c.Clone();
        x.Name = Collapse(x.Name);
        x.Grade = NormalizeGrade(x.Grade);
        x.Grade = Collapse(x.Grade);
        x.Subject = Collapse(x.Subject);
        x.SchoolYear = x.SchoolYear.Replace(" ", "").Replace('–', '-').Replace('/', '-');
        x.Teacher = Blank(x.Teacher);
        x.Note = Blank(x.Note);
        x.Students = x.Students.Select(Clean).ToList();
        return x;
    }

    private static ClassStudent Clean(ClassStudent s)
    {
        var x = s.Clone();
        x.FullName = Collapse(x.FullName);
        x.Code = Blank(x.Code);
        x.BirthDate = Blank(x.BirthDate) is { } b ? NormalizeDate(b) ?? b : null;
        x.Gender = Genders.Normalize(x.Gender) ?? Blank(x.Gender);
        x.Note = Blank(x.Note);
        return x;
    }

    private static string Collapse(string? s) => string.Join(' ', (s ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : Collapse(s);

    /// <summary>Họ tên để so trùng: chữ thường, chuẩn Unicode, gộp khoảng trắng.</summary>
    private static string NameKey(string name) => Collapse(name).Normalize(NormalizationForm.FormC).ToLowerInvariant();

    private void Save() => RoomFiles.Save(_path, _data);

    /// <summary>Khối số trước (theo giá trị), khối chữ sau.</summary>
    public sealed class GradeOrder : IComparer<string>
    {
        public static readonly GradeOrder Instance = new();
        public int Compare(string? x, string? y)
        {
            bool nx = int.TryParse(x, out int a), ny = int.TryParse(y, out int b);
            if (nx && ny) return a.CompareTo(b);
            if (nx != ny) return nx ? -1 : 1;
            return string.Compare(x, y, StringComparison.CurrentCultureIgnoreCase);
        }
    }

    /// <summary>Năm học mới trước, rồi khối, tên lớp (số trong tên so theo giá trị: 6A2 trước 6A10), môn.</summary>
    private sealed class ClassOrder : IComparer<SchoolClass>
    {
        public static readonly ClassOrder Instance = new();
        public int Compare(SchoolClass? x, SchoolClass? y)
        {
            int c = string.CompareOrdinal(y!.SchoolYear, x!.SchoolYear);
            if (c == 0) c = GradeOrder.Instance.Compare(x.Grade, y.Grade);
            if (c == 0) c = NaturalCompare(x.Name, y.Name);
            if (c == 0) c = string.Compare(x.Subject, y.Subject, StringComparison.CurrentCultureIgnoreCase);
            return c;
        }
    }

    public static int NaturalCompare(string a, string b)
    {
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
            {
                int si = i, sj = j;
                while (i < a.Length && char.IsDigit(a[i])) i++;
                while (j < b.Length && char.IsDigit(b[j])) j++;
                int c = long.Parse(a[si..Math.Min(i, si + 18)]).CompareTo(long.Parse(b[sj..Math.Min(j, sj + 18)]));
                if (c != 0) return c;
            }
            else
            {
                int c = string.Compare(a[i].ToString(), b[j].ToString(), StringComparison.CurrentCultureIgnoreCase);
                if (c != 0) return c;
                i++; j++;
            }
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }

    /// <summary>Bản sao JSON (sao lưu / chuyển máy).</summary>
    public string ExportJson() { lock (_lock) return JsonSerializer.Serialize(_data, RoomFiles.Json); }
}

public static class Genders
{
    public const string Male = "Nam", Female = "Nữ";

    /// <summary>"nam", "Nam", "M", "male", "1" → "Nam"; "nữ", "nu", "F", "female", "0"… → "Nữ"; khác → null.</summary>
    public static string? Normalize(string? s)
    {
        string k = (s ?? "").Trim().ToLowerInvariant();
        return k switch
        {
            "nam" or "m" or "male" or "trai" => Male,
            "nữ" or "nu" or "nư" or "f" or "female" or "gái" or "gai" => Female,
            _ => null,
        };
    }
}
