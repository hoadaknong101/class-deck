using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QLPM.Core.Protocol;

namespace QLPM.Core.Classroom;

/// <summary>Một file đi kèm bài tập hoặc bài nộp. File đã được gửi trước bằng các gói <c>blob</c> cùng <see cref="TransferId"/>.</summary>
public sealed record AssignmentFile(string TransferId, string Name, long Size, string Sha256);

public static class AssignmentLimits
{
    public const int MaxFiles = 20;
    public const long MaxGiveBytes = 500L << 20;    // GV gửi tối đa 500 MB mỗi bài
    public const int MaxSubmitMBLimit = 200;        // HS nộp tối đa (GV chọn ≤ 200 MB)
    public const int MaxTitle = 100;

    /// <summary>Tên file/thư mục an toàn: không đường dẫn, không ký tự cấm, không tên thiết bị DOS, không chấm/khoảng trắng cuối.</summary>
    public static bool IsSafeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 120) return false;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name is "." or "..") return false;
        if (name.EndsWith('.') || name.EndsWith(' ') || name.StartsWith(' ')) return false;
        string stem = Path.GetFileNameWithoutExtension(name).ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL") && !(stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3]));
    }

    /// <summary>Đổi tên tùy ý (tên HS, tiêu đề bài) thành tên thư mục an toàn.</summary>
    public static string SafeFolderName(string? text, string fallback)
    {
        var sb = new StringBuilder();
        foreach (char c in (text ?? "").Trim())
            sb.Append(Path.GetInvalidFileNameChars().Contains(c) || char.IsControl(c) ? '_' : c);
        string name = sb.ToString().Trim().TrimEnd('.');
        if (name.Length > 60) name = name[..60].TrimEnd();
        return IsSafeName(name) ? name : fallback;
    }

    public static string? ValidateFiles(IReadOnlyList<AssignmentFile>? files, long maxTotal, bool allowEmpty)
    {
        if (files is null || (!allowEmpty && files.Count == 0)) return "no-files";
        if (files.Count > MaxFiles) return "too-many-files";
        long total = 0;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
        {
            if (f is null || !StreamIds.IsValid(f.TransferId)) return "bad-transfer-id";
            if (!IsSafeName(f.Name) || !names.Add(f.Name)) return "bad-file-name";
            if (f.Size < 0 || f.Sha256 is not { Length: 64 } || !f.Sha256.All(Uri.IsHexDigit)) return "bad-file";
            total += f.Size;
        }
        return total > maxTotal ? "too-large" : null;
    }
}

/// <summary>assignment.give: GV giao bài (kèm file mẫu/đề, có thể không có file).</summary>
public sealed record AssignmentArgs(
    string Id,
    string Title,
    string? Instructions,
    List<AssignmentFile> Files,
    DateTimeOffset? Due = null,
    int MaxSubmitMB = 50)
{
    public string? Validate()
    {
        if (!StreamIds.IsValid(Id)) return "bad-id";
        if (string.IsNullOrWhiteSpace(Title) || Title.Length > AssignmentLimits.MaxTitle) return "bad-title";
        if ((Instructions?.Length ?? 0) > 4000) return "bad-instructions";
        if (MaxSubmitMB is < 1 or > AssignmentLimits.MaxSubmitMBLimit) return "bad-max-submit";
        return AssignmentLimits.ValidateFiles(Files, AssignmentLimits.MaxGiveBytes, allowEmpty: true);
    }

    public long MaxSubmitBytes => (long)MaxSubmitMB << 20;
}

/// <summary>assignment.collect: GV thu bài: máy HS tự nén thư mục bài làm và nộp.</summary>
public sealed record CollectArgs(string AssignmentId);

/// <summary>
/// Agent → Console sau các gói blob của bài nộp. <see cref="Collected"/>: do GV thu, không phải HS tự bấm nộp.
/// </summary>
public sealed record SubmitMessage(string AssignmentId, string SubmissionId, string StudentName, List<AssignmentFile> Files, bool Collected = false) : Message;

/// <summary>Console → Agent: đã nhận (kèm mã kiểm tra) hoặc lỗi.</summary>
public sealed record SubmitAckMessage(string SubmissionId, bool Ok, string? Error = null, string? Receipt = null) : Message;

public static class Receipt
{
    /// <summary>
    /// Mã kiểm tra bài nộp: băm tên + SHA-256 từng file (xếp theo tên). HS và GV cùng thấy mã này;
    /// khi có tranh cãi "em đã nộp rồi", hai bên so mã.
    /// </summary>
    public static string Compute(string assignmentId, IEnumerable<AssignmentFile> files)
    {
        var sb = new StringBuilder(assignmentId).Append('\n');
        foreach (var f in files.OrderBy(f => f.Name, StringComparer.Ordinal))
            sb.Append(f.Name).Append('\n').Append(f.Sha256.ToUpperInvariant()).Append('\n');
        string hex = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
        return $"{hex[..4]}-{hex[4..8]}-{hex[8..12]}";
    }
}

/// <summary>Một bài nộp đã lưu trên máy GV.</summary>
public sealed record SubmissionRecord(
    string SubmissionId,
    string Machine,
    string StudentName,
    DateTimeOffset ReceivedAt,
    string Folder,
    List<string> Files,
    long TotalBytes,
    string Receipt,
    bool Collected);

/// <summary>Bài đã giao và các bài nộp, lưu thành JSON để mở lại Console vẫn còn.</summary>
public sealed class AssignmentRecord
{
    public required AssignmentArgs Args { get; init; }
    public DateTimeOffset GivenAt { get; init; }
    /// <summary>Lớp lúc giao bài (vd. 10A1): bài nộp nằm trong Bài nộp\&lt;lớp&gt;\&lt;bài&gt;.</summary>
    public string? ClassName { get; init; }
    public List<string> Machines { get; init; } = [];
    public List<SubmissionRecord> Submissions { get; init; } = [];
}

/// <summary>
/// Console: giữ danh sách bài đã giao và nhận bài nộp vào Documents\QLPM\Bài nộp\&lt;bài&gt;\&lt;máy&gt; - &lt;tên HS&gt;\.
/// Mỗi lần nộp lại tạo thư mục mới (không ghi đè bài cũ).
/// </summary>
public sealed class AssignmentBook
{
    private readonly string _stateDir;
    private readonly string _submissionsRoot;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private readonly Dictionary<string, AssignmentRecord> _records = new(StringComparer.Ordinal);

    public AssignmentBook(string stateDir, string submissionsRoot, TimeProvider? time = null)
    {
        _stateDir = stateDir;
        _submissionsRoot = submissionsRoot;
        _time = time ?? TimeProvider.System;
        Directory.CreateDirectory(stateDir);
        foreach (var file in Directory.EnumerateFiles(stateDir, "*.json"))
        {
            try
            {
                var record = JsonSerializer.Deserialize<AssignmentRecord>(File.ReadAllText(file), QlpmJson.Options);
                if (record?.Args.Validate() is null && record is not null) _records[record.Args.Id] = record;
            }
            catch (Exception ex) when (ex is IOException or JsonException) { }
        }
    }

    public event Action<AssignmentRecord, SubmissionRecord>? SubmissionAdded;

    public string SubmissionsRoot => _submissionsRoot;

    public IReadOnlyList<AssignmentRecord> All
    {
        get { lock (_lock) return _records.Values.OrderByDescending(r => r.GivenAt).ToList(); }
    }

    public AssignmentRecord? Get(string id) { lock (_lock) return _records.GetValueOrDefault(id); }

    public string FolderOf(AssignmentArgs args, string? className = null)
    {
        string root = string.IsNullOrWhiteSpace(className) ? _submissionsRoot
            : Path.Combine(_submissionsRoot, AssignmentLimits.SafeFolderName(className.Trim(), "Lop"));
        return Path.Combine(root, AssignmentLimits.SafeFolderName(args.Title, "Bai") + " (" + args.Id[..6] + ")");
    }

    public string FolderOf(AssignmentRecord record) => FolderOf(record.Args, record.ClassName);

    public AssignmentRecord Add(AssignmentArgs args, IEnumerable<string> machines, string? className = null)
    {
        var record = new AssignmentRecord
        {
            Args = args, GivenAt = _time.GetUtcNow(), Machines = machines.ToList(),
            ClassName = string.IsNullOrWhiteSpace(className) ? null : className.Trim(),
        };
        lock (_lock)
        {
            _records[args.Id] = record;
            Save(record);
        }
        Directory.CreateDirectory(FolderOf(record));
        return record;
    }

    /// <summary>
    /// Lưu bài nộp. <paramref name="tempPaths"/> là file tạm đã kiểm SHA-256, cùng thứ tự với <c>message.Files</c>.
    /// Trả mã lỗi, hoặc null và bản ghi.
    /// </summary>
    public (string? Error, SubmissionRecord? Record) Accept(string machine, SubmitMessage message, IReadOnlyList<string> tempPaths)
    {
        AssignmentRecord? record;
        lock (_lock) record = _records.GetValueOrDefault(message.AssignmentId);
        if (record is null) return ("unknown-assignment", null);
        string? error = AssignmentLimits.ValidateFiles(message.Files, record.Args.MaxSubmitBytes, allowEmpty: false);
        if (error is not null) return (error, null);
        if (!StreamIds.IsValid(message.SubmissionId)) return ("bad-id", null);

        string student = AssignmentLimits.SafeFolderName(message.StudentName, "(không tên)");
        var now = _time.GetUtcNow();
        string folder = Path.Combine(FolderOf(record),
            $"{AssignmentLimits.SafeFolderName(machine, "may")} - {student} - {now.ToLocalTime():yyyyMMdd-HHmmss}");
        if (Directory.Exists(folder)) folder += "-" + message.SubmissionId[..4];
        Directory.CreateDirectory(folder);
        for (int i = 0; i < tempPaths.Count; i++)
            File.Move(tempPaths[i], Path.Combine(folder, message.Files[i].Name));

        var submission = new SubmissionRecord(message.SubmissionId, machine, (message.StudentName ?? "").Trim(), now, folder,
            message.Files.Select(f => f.Name).ToList(), message.Files.Sum(f => f.Size),
            Receipt.Compute(message.AssignmentId, message.Files), message.Collected);
        lock (_lock)
        {
            record.Submissions.Add(submission);
            Save(record);
        }
        SubmissionAdded?.Invoke(record, submission);
        return (null, submission);
    }

    private void Save(AssignmentRecord record)
    {
        string path = Path.Combine(_stateDir, record.Args.Id + ".json");
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(record, QlpmJson.Options));
        File.Move(path + ".tmp", path, overwrite: true);
    }
}
