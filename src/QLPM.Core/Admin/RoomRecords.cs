using System.Text.Json;
using System.Text.Json.Serialization;
using QLPM.Core.Protocol;

namespace QLPM.Core.Admin;

/// <summary>Đọc/ghi file JSON dữ liệu phòng (thụt dòng, giữ tiếng Việt, ghi tạm rồi đổi tên để không hỏng file khi mất điện).</summary>
public static class RoomFiles
{
    public static readonly JsonSerializerOptions Json = new(QlpmJson.Options)
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>rooms\{phòng}.{loại}.json trong thư mục dữ liệu GV.</summary>
    public static string PathFor(string roomId, string kind) => Path.Combine(QlpmPaths.UserDataDir, "rooms", $"{roomId}.{kind}.json");

    /// <summary>
    /// Null: chưa có file hoặc không đọc được. File hỏng được chép sang "….hong-(giờ)" trước, vì lần lưu sau sẽ ghi đè file chính và mất hẳn dữ liệu cũ.
    /// </summary>
    public static T? Load<T>(string path) where T : class
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) : null;
            }
            // phần mềm diệt virus hay chương trình đồng bộ giữ file trong chốc lát: thử lại
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 5) { Thread.Sleep(100); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                KeepCopy(path);
                return null;
            }
        }
    }

    /// <summary>Chép file dữ liệu sang tên khác cạnh nó để còn lấy lại được.</summary>
    public static void KeepCopy(string path)
    {
        try { File.Copy(path, $"{path}.hong-{DateTime.Now:yyyyMMdd-HHmmss}", overwrite: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(value, Json));
        File.Move(path + ".tmp", path, overwrite: true);
    }
}

/// <summary>Kết quả kiểm tra phần cứng/mạng gần nhất của từng máy trong phòng (rooms\{phòng}.inventory.json).</summary>
public sealed class InventoryStore
{
    private readonly string _path;
    private readonly object _lock = new();
    private readonly Dictionary<string, InventoryReport> _reports;

    public InventoryStore(string path)
    {
        _path = path;
        var loaded = RoomFiles.Load<Dictionary<string, InventoryReport>>(path) ?? [];
        _reports = new Dictionary<string, InventoryReport>(loaded, StringComparer.OrdinalIgnoreCase);
    }

    public static string PathForRoom(string roomId) => RoomFiles.PathFor(roomId, "inventory");

    public event Action<InventoryReport>? Changed;

    public IReadOnlyList<InventoryReport> All
    {
        get { lock (_lock) return _reports.Values.OrderBy(r => r.Machine, StringComparer.OrdinalIgnoreCase).ToList(); }
    }

    public InventoryReport? Get(string machine)
    {
        lock (_lock) return _reports.GetValueOrDefault(machine);
    }

    public void Put(InventoryReport report)
    {
        lock (_lock)
        {
            _reports[report.Machine] = report;
            RoomFiles.Save(_path, _reports);
        }
        Changed?.Invoke(report);
    }
}

public static class RepairStatus
{
    public const string Open = "open";
    public const string InProgress = "in-progress";
    public const string Fixed = "fixed";

    public static string Label(string status) => status switch
    {
        InProgress => "Đang sửa",
        Fixed => "Đã xong",
        _ => "Chờ sửa",
    };
}

/// <summary>Một mục trong sổ sửa chữa: máy hỏng gì, ai báo, đã xử lý thế nào.</summary>
public sealed record RepairEntry
{
    public required string Id { get; init; }
    public required string Machine { get; init; }
    public required string Issue { get; init; }
    public string Category { get; init; } = RepairCategories.Hardware;
    public string Status { get; init; } = RepairStatus.Open;
    public DateTimeOffset ReportedAt { get; init; }
    public string? ReportedBy { get; init; }
    public string? Action { get; init; }
    public DateTimeOffset? FixedAt { get; init; }

    [JsonIgnore] public bool IsOpen => Status != RepairStatus.Fixed;

    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Machine) || Machine.Length > 64) return "bad-machine";
        if (string.IsNullOrWhiteSpace(Issue) || Issue.Length > 1000) return "bad-issue";
        if ((Action?.Length ?? 0) > 2000) return "bad-action";
        if (Status is not (RepairStatus.Open or RepairStatus.InProgress or RepairStatus.Fixed)) return "bad-status";
        return null;
    }
}

public static class RepairCategories
{
    public const string Hardware = "Phần cứng";
    public static readonly IReadOnlyList<string> All = [Hardware, "Phần mềm", "Mạng", "Màn hình / chuột / bàn phím", "Điện / nguồn", "Khác"];
}

/// <summary>Sổ sửa chữa của phòng (rooms\{phòng}.repairs.json). Mới nhất lên đầu.</summary>
public sealed class RepairBook
{
    private readonly string _path;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private readonly List<RepairEntry> _entries;

    public RepairBook(string path, TimeProvider? time = null)
    {
        _path = path;
        _time = time ?? TimeProvider.System;
        _entries = (RoomFiles.Load<List<RepairEntry>>(path) ?? []).Where(e => e.Validate() is null).ToList();
    }

    public static string PathForRoom(string roomId) => RoomFiles.PathFor(roomId, "repairs");

    public event Action? Changed;

    public IReadOnlyList<RepairEntry> All
    {
        get { lock (_lock) return _entries.OrderByDescending(e => e.IsOpen).ThenByDescending(e => e.ReportedAt).ToList(); }
    }

    public IReadOnlyList<RepairEntry> OpenFor(string machine)
    {
        lock (_lock) return _entries.Where(e => e.IsOpen && string.Equals(e.Machine, machine, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>Máy đang có lỗi chưa sửa xong.</summary>
    public HashSet<string> MachinesWithOpenIssues()
    {
        lock (_lock) return _entries.Where(e => e.IsOpen).Select(e => e.Machine).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public RepairEntry Add(string machine, string issue, string category, string? reportedBy = null)
    {
        var entry = new RepairEntry
        {
            Id = Guid.NewGuid().ToString("N")[..12],
            Machine = machine.Trim(),
            Issue = issue.Trim(),
            Category = category,
            ReportedAt = _time.GetUtcNow(),
            ReportedBy = string.IsNullOrWhiteSpace(reportedBy) ? null : reportedBy.Trim(),
        };
        if (entry.Validate() is { } error) throw new ArgumentException(error);
        lock (_lock)
        {
            _entries.Add(entry);
            Save();
        }
        Changed?.Invoke();
        return entry;
    }

    /// <summary>Sửa một mục (đổi trạng thái, ghi cách xử lý…). Chuyển sang Đã xong thì ghi ngày xong.</summary>
    public RepairEntry? Update(string id, Func<RepairEntry, RepairEntry> change)
    {
        RepairEntry? updated;
        lock (_lock)
        {
            int i = _entries.FindIndex(e => e.Id == id);
            if (i < 0) return null;
            var old = _entries[i];
            updated = change(old) with { Id = old.Id, ReportedAt = old.ReportedAt };
            if (updated.Validate() is { } error) throw new ArgumentException(error);
            if (updated.Status == RepairStatus.Fixed && updated.FixedAt is null) updated = updated with { FixedAt = _time.GetUtcNow() };
            if (updated.Status != RepairStatus.Fixed) updated = updated with { FixedAt = null };
            _entries[i] = updated;
            Save();
        }
        Changed?.Invoke();
        return updated;
    }

    public bool Remove(string id)
    {
        lock (_lock)
        {
            if (_entries.RemoveAll(e => e.Id == id) == 0) return false;
            Save();
        }
        Changed?.Invoke();
        return true;
    }

    private void Save() => RoomFiles.Save(_path, _entries);
}

/// <summary>Một học sinh trong danh sách lớp, có thể gắn với một máy của phòng.</summary>
public sealed record StudentEntry(string FullName, string? StudentCode = null, string? ClassName = null, string? Machine = null, int? Number = null)
{
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(FullName) || FullName.Length > 100) return "bad-name";
        if ((StudentCode?.Length ?? 0) > 40 || (ClassName?.Length ?? 0) > 40 || (Machine?.Length ?? 0) > 64) return "too-long";
        return null;
    }
}

/// <summary>Danh sách học sinh dùng phòng (rooms\{phòng}.students.json), nhiều lớp trong cùng một file.</summary>
public sealed class StudentList
{
    private readonly string _path;
    private readonly object _lock = new();
    private List<StudentEntry> _entries;

    public StudentList(string path)
    {
        _path = path;
        _entries = (RoomFiles.Load<List<StudentEntry>>(path) ?? []).Where(e => e.Validate() is null).ToList();
    }

    public static string PathForRoom(string roomId) => RoomFiles.PathFor(roomId, "students");

    public event Action? Changed;

    public IReadOnlyList<StudentEntry> All { get { lock (_lock) return _entries.ToList(); } }

    public IReadOnlyList<string> Classes
    {
        get
        {
            lock (_lock)
                return _entries.Select(e => e.ClassName).OfType<string>().Where(c => c.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    /// <summary>Thay cả danh sách (sau khi nhập Excel hoặc sửa trên bảng). Bỏ dòng không hợp lệ.</summary>
    public void ReplaceAll(IEnumerable<StudentEntry> entries)
    {
        lock (_lock)
        {
            _entries = entries.Select(Clean).Where(e => e.Validate() is null).ToList();
            RoomFiles.Save(_path, _entries);
        }
        Changed?.Invoke();
    }

    /// <summary>Học sinh ngồi máy này. Ưu tiên lớp đang dạy; không ghi lớp đang dạy thì chỉ trả về khi máy chỉ có một học sinh.</summary>
    public StudentEntry? StudentAt(string machine, string? className)
    {
        lock (_lock)
        {
            var atMachine = _entries.Where(e => string.Equals(e.Machine, machine, StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(className))
                return atMachine.FirstOrDefault(e => string.Equals(e.ClassName, className, StringComparison.OrdinalIgnoreCase));
            return atMachine.Count == 1 ? atMachine[0] : null;
        }
    }

    /// <summary>Xếp lần lượt học sinh chưa có máy (theo STT) vào các máy còn trống của lớp đó.</summary>
    public static List<StudentEntry> AutoAssign(IReadOnlyList<StudentEntry> students, IReadOnlyList<string> machines)
    {
        var result = students.ToList();
        var byClass = result.Select((s, i) => (s, i)).GroupBy(x => x.s.ClassName ?? "", StringComparer.OrdinalIgnoreCase);
        foreach (var group in byClass)
        {
            var used = group.Where(x => !string.IsNullOrWhiteSpace(x.s.Machine)).Select(x => x.s.Machine!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var free = new Queue<string>(machines.Where(m => !used.Contains(m)));
            foreach (var (s, i) in group.Where(x => string.IsNullOrWhiteSpace(x.s.Machine)).OrderBy(x => x.s.Number ?? int.MaxValue).ThenBy(x => x.i))
            {
                if (free.Count == 0) break;
                result[i] = s with { Machine = free.Dequeue() };
            }
        }
        return result;
    }

    private static StudentEntry Clean(StudentEntry e) => e with
    {
        FullName = CollapseSpaces(e.FullName),
        StudentCode = Blank(e.StudentCode),
        ClassName = Blank(e.ClassName),
        Machine = Blank(e.Machine),
    };

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string CollapseSpaces(string s) => string.Join(' ', (s ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
}
