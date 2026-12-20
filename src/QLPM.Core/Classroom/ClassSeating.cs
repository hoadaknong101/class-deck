using QLPM.Core.Admin;

namespace QLPM.Core.Classroom;

/// <summary>
/// Xếp máy cho học sinh của một lớp trong phòng đang mở. Chỗ ngồi lưu ở danh sách HS của phòng (rooms\{phòng}.students.json,
/// <see cref="StudentList"/>): mỗi lớp là các dòng có <see cref="StudentEntry.ClassName"/> = tên lớp. Lớp và học sinh lấy từ
/// <see cref="ClassBook"/> (trang Quản lý lớp học); file của phòng chỉ còn giữ học sinh nào ngồi máy nào.
/// </summary>
public static class ClassSeating
{
    /// <summary>Máy của từng học sinh trong lớp (theo Id học sinh). Khớp dòng của phòng theo mã HS, không có mã thì theo họ tên.</summary>
    public static Dictionary<string, string> SeatsOf(SchoolClass cls, IReadOnlyList<StudentEntry> room)
    {
        var pool = room.Where(e => SameClass(e, cls) && !string.IsNullOrWhiteSpace(e.Machine)).ToList();
        var seats = new Dictionary<string, string>();
        foreach (var s in cls.Students.Where(s => !string.IsNullOrWhiteSpace(s.Code)))
            if (pool.FirstOrDefault(e => string.Equals(e.StudentCode, s.Code, StringComparison.OrdinalIgnoreCase)) is { } e)
            {
                seats[s.Id] = e.Machine!;
                pool.Remove(e);
            }
        foreach (var s in cls.Students.Where(s => !seats.ContainsKey(s.Id)))
            if (pool.FirstOrDefault(e => string.IsNullOrWhiteSpace(e.StudentCode) || string.IsNullOrWhiteSpace(s.Code)
                                         ? string.Equals(e.FullName, s.FullName, StringComparison.CurrentCultureIgnoreCase) : false) is { } e)
            {
                seats[s.Id] = e.Machine!;
                pool.Remove(e);
            }
        return seats;
    }

    /// <summary>Danh sách mới của phòng: bỏ các dòng cũ của lớp, thêm cả lớp (STT theo thứ tự trong lớp) với máy đã xếp.</summary>
    public static List<StudentEntry> Replace(IReadOnlyList<StudentEntry> room, SchoolClass cls, IReadOnlyDictionary<string, string> seats) =>
        room.Where(e => !SameClass(e, cls))
            .Concat(cls.Students.Select((s, i) => new StudentEntry(s.FullName, s.Code, cls.Name, seats.GetValueOrDefault(s.Id), i + 1)))
            .ToList();

    /// <summary>Xếp lần lượt (theo thứ tự trong lớp) học sinh chưa có máy vào các máy còn trống; trả bản mới.</summary>
    public static Dictionary<string, string> AutoAssign(SchoolClass cls, IReadOnlyDictionary<string, string> seats, IReadOnlyList<string> machines)
    {
        var result = new Dictionary<string, string>(seats);
        var used = result.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var free = new Queue<string>(machines.Order(NaturalComparer.Instance).Where(m => !used.Contains(m)));
        foreach (var s in cls.Students.Where(s => !result.ContainsKey(s.Id)))
        {
            if (free.Count == 0) break;
            result[s.Id] = free.Dequeue();
        }
        return result;
    }

    /// <summary>Đặt máy cho một học sinh; máy đó đang có bạn khác của lớp thì đổi chỗ hai em. machine null = bỏ xếp.</summary>
    public static Dictionary<string, string> Move(IReadOnlyDictionary<string, string> seats, string studentId, string? machine)
    {
        var result = new Dictionary<string, string>(seats);
        string? old = result.GetValueOrDefault(studentId);
        if (machine is null) { result.Remove(studentId); return result; }
        var other = result.FirstOrDefault(kv => kv.Key != studentId && string.Equals(kv.Value, machine, StringComparison.OrdinalIgnoreCase)).Key;
        if (other is not null)
        {
            if (old is not null) result[other] = old; else result.Remove(other);
        }
        result[studentId] = machine;
        return result;
    }

    /// <summary>
    /// Chuyển dữ liệu trang Học sinh cũ: lớp có trong danh sách của phòng mà sổ lớp chưa có (theo tên) thành lớp mới, giữ họ tên, mã.
    /// Học sinh không ghi lớp gom vào lớp "Phòng {phòng}". Không đụng tới chỗ ngồi (vẫn ở file của phòng, khớp theo tên lớp).
    /// </summary>
    public static List<SchoolClass> FromRoom(IReadOnlyList<StudentEntry> room, IEnumerable<SchoolClass> existing, string roomId, string schoolYear)
    {
        var have = existing.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new List<SchoolClass>();
        foreach (var group in room.GroupBy(e => string.IsNullOrWhiteSpace(e.ClassName) ? null : e.ClassName!.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            string name = group.Key ?? $"Phòng {roomId}";
            if (have.Contains(name) || name.Length > 40) continue;
            var cls = new SchoolClass
            {
                Name = name,
                Grade = ClassBook.GradeFromClassName(name) ?? OtherGrade,
                SchoolYear = schoolYear,
                Note = $"Chuyển từ danh sách học sinh phòng {roomId}",
                Students = group.OrderBy(e => e.Number ?? int.MaxValue)
                    .Select(e => new ClassStudent { FullName = e.FullName, Code = e.StudentCode }).ToList(),
            };
            if (cls.Validate() is null) result.Add(cls);
        }
        return result;
    }

    /// <summary>Khối cho lớp không đoán được từ tên (vd. "Phòng P1").</summary>
    public const string OtherGrade = "Khác";

    private static bool SameClass(StudentEntry e, SchoolClass cls) => string.Equals(e.ClassName?.Trim(), cls.Name, StringComparison.OrdinalIgnoreCase);

    private sealed class NaturalComparer : IComparer<string>
    {
        public static readonly NaturalComparer Instance = new();
        public int Compare(string? x, string? y) => ClassBook.NaturalCompare(x ?? "", y ?? "");
    }
}
