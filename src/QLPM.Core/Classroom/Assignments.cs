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
/// <param name="Roster">Tên các em trong lớp để chọn. Chỉ có trong lệnh gửi máy HS, sổ của GV giữ ở <see cref="AssignmentRecord.Roster"/>.</param>
/// <param name="ReportNames">Console hiểu <see cref="AssignmentNamesMessage"/>.</param>
public sealed record AssignmentArgs(
    string Id,
    string Title,
    string? Instructions,
    List<AssignmentFile> Files,
    DateTimeOffset? Due = null,
    int MaxSubmitMB = 50,
    string? ClassName = null,
    List<RosterName>? Roster = null,
    bool ReportNames = false)
{
    public string? Validate()
    {
        if (!StreamIds.IsValid(Id)) return "bad-id";
        if (string.IsNullOrWhiteSpace(Title) || Title.Length > AssignmentLimits.MaxTitle) return "bad-title";
        if ((Instructions?.Length ?? 0) > 4000) return "bad-instructions";
        if (MaxSubmitMB is < 1 or > AssignmentLimits.MaxSubmitMBLimit) return "bad-max-submit";
        if (!AssignmentRoster.IsValidRoster(Roster)) return "bad-roster";
        return AssignmentLimits.ValidateFiles(Files, AssignmentLimits.MaxGiveBytes, allowEmpty: true);
    }

    public long MaxSubmitBytes => (long)MaxSubmitMB << 20;
}

/// <summary>assignment.collect: GV thu bài: máy HS tự nén thư mục bài làm và nộp. <see cref="Report"/>: thu lỗi thì gửi <see cref="CollectReportMessage"/>.</summary>
public sealed record CollectArgs(string AssignmentId, bool Report = false);

/// <summary>assignment.update: hạn hiện hành và trạng thái nhận bài, chỉ để máy HS hiển thị. Máy GV luôn là nơi quyết có nhận bài hay không.</summary>
public sealed record AssignmentUpdateArgs(string Id, DateTimeOffset? Due, bool Closed);

/// <summary>Agent → Console: không gửi được bài GV yêu cầu thu. Chỉ gửi khi lệnh thu có <see cref="CollectArgs.Report"/>.</summary>
public sealed record CollectReportMessage(string AssignmentId, string Error) : Message;

/// <summary>
/// Agent → Console sau các gói blob của bài nộp. <see cref="Collected"/>: do GV thu, không phải HS tự bấm nộp.
/// </summary>
/// <param name="Skipped">Số file không đọc được khi thu.</param>
/// <param name="WorkFiles">Số file mới hoặc đã sửa so với file GV giao. Null là không biết.</param>
/// <param name="Submitters">Một hoặc hai người nộp. Null là máy HS bản cũ, hoặc bài thu khi chưa em nào chọn tên.</param>
public sealed record SubmitMessage(string AssignmentId, string SubmissionId, string StudentName, List<AssignmentFile> Files, bool Collected = false,
    int Skipped = 0, int? WorkFiles = null, List<Submitter>? Submitters = null) : Message;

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
    bool Collected,
    int Skipped = 0,
    int? WorkFiles = null,
    List<Submitter>? Submitters = null);

/// <summary>Kết quả gửi bài tới một máy.</summary>
public static class DeliveryStates
{
    public const string Pending = "pending";      // chưa gửi, hoặc Console tắt giữa chừng
    public const string Delivered = "delivered";  // máy HS xác nhận
    public const string Failed = "failed";
    public const string Unknown = "unknown";      // bài từ bản 0.2.0, không biết đã nhận chưa

    /// <summary>Coi như máy đang giữ bài: thu, nhắc và báo hết giờ được.</summary>
    public static bool HasAssignment(string state) => state is Delivered or Unknown;
}

/// <summary>Trạng thái nhận bài của một máy.</summary>
public sealed class AssignmentRecipient
{
    public required string Machine { get; init; }
    public string Delivery { get; set; } = DeliveryStates.Pending;
    /// <summary>Mã lỗi giao, khi <see cref="Delivery"/> là failed.</summary>
    public string? Error { get; set; }
    public DateTimeOffset? DeliveredAt { get; set; }
    /// <summary>Lần yêu cầu thu gần nhất.</summary>
    public DateTimeOffset? CollectRequestedAt { get; set; }
    /// <summary>Mã lỗi của lần thu gần nhất.</summary>
    public string? CollectError { get; set; }
    /// <summary>Các em đã chọn tên trên máy này, 0 đến 2. Đổi thì gán danh sách mới, không sửa tại chỗ.</summary>
    public IReadOnlyList<Submitter> Names { get; set; } = [];

    internal AssignmentRecipient Clone() => (AssignmentRecipient)MemberwiseClone();
}

/// <summary>Bài đã giao và các bài nộp, lưu thành JSON để mở lại Console vẫn còn.</summary>
public sealed class AssignmentRecord
{
    /// <summary>Bài tự đóng vẫn nhận thêm chừng này sau hạn, để bài nộp sát giờ kịp truyền xong.</summary>
    public static readonly TimeSpan DueGrace = TimeSpan.FromSeconds(30);

    /// <summary><c>Args.Due</c> là hạn hiện hành (GV gia hạn thì đổi).</summary>
    public required AssignmentArgs Args { get; set; }
    public DateTimeOffset GivenAt { get; init; }
    /// <summary>Lớp lúc giao bài (vd. 10A1): bài nộp nằm trong Bài nộp\&lt;lớp&gt;\&lt;bài&gt;.</summary>
    public string? ClassName { get; init; }
    /// <summary>Tên mọi máy nhận, luôn khớp với <see cref="Recipients"/>. Giữ để Console bản cũ đọc được.</summary>
    public List<string> Machines { get; init; } = [];
    public List<SubmissionRecord> Submissions { get; init; } = [];
    /// <summary>Id lớp trong Quản lý lớp học.</summary>
    public string? ClassId { get; init; }
    /// <summary>Danh sách lớp chụp lúc giao. Trống thì theo dõi theo máy.</summary>
    public IReadOnlyList<AssignmentStudent> Roster { get; init; } = [];
    /// <summary>Phòng lúc giao. Null là bài từ bản cũ.</summary>
    public string? RoomId { get; init; }
    public List<AssignmentRecipient> Recipients { get; init; } = [];
    public bool CloseAtDue { get; set; }
    /// <summary>Lúc GV đóng nhận bài. Null là GV chưa đóng.</summary>
    public DateTimeOffset? ClosedAt { get; set; }
    /// <summary>Hạn đã báo hết giờ. Khác <c>Args.Due</c> thì hạn hiện hành chưa báo.</summary>
    public DateTimeOffset? DueNoticeFor { get; set; }

    /// <summary>Kết quả chấm, mỗi đích chấm một bản.</summary>
    public IReadOnlyList<AssignmentGrade> Grades { get; set; } = [];

    public AssignmentGrade? Grade(string key) => Grades.FirstOrDefault(g => g.Key == key);

    public bool IsClosed(DateTimeOffset now) => ClosedAt is not null || (CloseAtDue && Args.Due is { } due && now > due + DueGrace);

    public AssignmentRecipient? Recipient(string machine) =>
        Recipients.FirstOrDefault(r => string.Equals(r.Machine, machine, StringComparison.OrdinalIgnoreCase));

    /// <summary>Bản sao để đưa ra ngoài sổ: luồng mạng thêm bài nộp vào bản gốc bất cứ lúc nào.</summary>
    internal AssignmentRecord Clone() => new()
    {
        Args = Args, GivenAt = GivenAt, ClassName = ClassName, ClassId = ClassId, Roster = Roster, Grades = Grades, RoomId = RoomId, CloseAtDue = CloseAtDue, ClosedAt = ClosedAt, DueNoticeFor = DueNoticeFor,
        Machines = [.. Machines], Submissions = [.. Submissions], Recipients = Recipients.Select(r => r.Clone()).ToList(),
    };
}

/// <summary>
/// Console: giữ danh sách bài đã giao và nhận bài nộp vào &lt;thư mục bài nộp&gt;\&lt;bài&gt;\&lt;máy&gt; - &lt;tên HS&gt;\ (<see cref="SubmissionFolders"/>).
/// Mỗi lần nộp lại tạo thư mục mới (không ghi đè bài cũ). An toàn đa luồng; mọi bản ghi trả ra là bản sao.
/// Hàm trả chuỗi: mã lỗi, null là thành công.
/// </summary>
public sealed class AssignmentBook
{
    /// <summary>Bài đã đóng vẫn nhận bài GV thu nếu GV yêu cầu thu trong khoảng này.</summary>
    public static readonly TimeSpan CollectWindow = TimeSpan.FromMinutes(10);
    /// <summary>Console mở lại sau hạn quá khoảng này thì không báo hết giờ bù.</summary>
    public static readonly TimeSpan DueNoticeWindow = TimeSpan.FromMinutes(2);

    /// <summary>Chặn số đếm máy HS gửi lên.</summary>
    private const int MaxCount = 100_000;

    private readonly string _stateDir;
    private readonly SubmissionFolders _folders;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private readonly Dictionary<string, AssignmentRecord> _records = new(StringComparer.Ordinal);

    /// <summary>Một thư mục bài nộp cố định, không nhớ thiết lập.</summary>
    public AssignmentBook(string stateDir, string submissionsRoot, TimeProvider? time = null)
        : this(stateDir, new SubmissionFolders(null, submissionsRoot, Path.Combine(stateDir, "bai-nop-tam"), time), time) { }

    public AssignmentBook(string stateDir, SubmissionFolders folders, TimeProvider? time = null)
    {
        _stateDir = stateDir;
        _folders = folders;
        _time = time ?? TimeProvider.System;
        Directory.CreateDirectory(stateDir);
        foreach (var file in Directory.EnumerateFiles(stateDir, "*.json"))
        {
            try
            {
                var record = JsonSerializer.Deserialize<AssignmentRecord>(File.ReadAllText(file), QlpmJson.Options);
                if (record?.Args.Validate() is null && record is not null)
                {
                    FillRecipients(record);
                    _records[record.Args.Id] = record;
                }
                else _broken.Add(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { _broken.Add(file); }
        }
    }

    private readonly List<string> _broken = [];

    /// <summary>File bài không đọc được lúc mở sổ. File vẫn còn trên đĩa.</summary>
    public IReadOnlyList<string> BrokenFiles => _broken;

    /// <summary>Bài từ bản 0.2.0 chỉ có tên máy: không biết đã nhận chưa, trừ máy đã nộp.</summary>
    private static void FillRecipients(AssignmentRecord record)
    {
        foreach (var machine in record.Machines.Concat(record.Submissions.Select(s => s.Machine)))
        {
            if (record.Recipient(machine) is not null) continue;
            bool submitted = record.Submissions.Any(s => string.Equals(s.Machine, machine, StringComparison.OrdinalIgnoreCase));
            AddRecipient(record, machine, submitted ? DeliveryStates.Delivered : DeliveryStates.Unknown);
        }
    }

    private static AssignmentRecipient AddRecipient(AssignmentRecord record, string machine, string state)
    {
        var recipient = new AssignmentRecipient { Machine = machine, Delivery = state };
        record.Recipients.Add(recipient);
        if (!record.Machines.Contains(machine, StringComparer.OrdinalIgnoreCase)) record.Machines.Add(machine);
        return recipient;
    }

    public event Action<AssignmentRecord, SubmissionRecord>? SubmissionAdded;

    /// <summary>Id bài vừa đổi (kể cả bị xóa). Bắn ở luồng bất kỳ, ngoài khóa.</summary>
    public event Action<string>? Changed;

    /// <summary>Các nơi chứa bài nộp.</summary>
    public SubmissionFolders Folders => _folders;

    public IReadOnlyList<AssignmentRecord> All
    {
        get { lock (_lock) return _records.Values.OrderByDescending(r => r.GivenAt).Select(r => r.Clone()).ToList(); }
    }

    public AssignmentRecord? Get(string id) { lock (_lock) return _records.GetValueOrDefault(id)?.Clone(); }

    private static string RelativeFolderOf(AssignmentArgs args, string? className)
    {
        string name = AssignmentLimits.SafeFolderName(args.Title, "Bai") + " (" + args.Id[..6] + ")";
        return string.IsNullOrWhiteSpace(className) ? name : Path.Combine(AssignmentLimits.SafeFolderName(className.Trim(), "Lop"), name);
    }

    /// <summary>Thư mục của bài ở nơi đang dùng. Chưa chắc đã có trên đĩa.</summary>
    public string FolderOf(AssignmentArgs args, string? className = null) => Path.Combine(_folders.Current, RelativeFolderOf(args, className));

    public string FolderOf(AssignmentRecord record) => FolderOf(record.Args, record.ClassName);

    /// <summary>
    /// Các thư mục đang có bài nộp của bài này và số lần nộp ở mỗi nơi, nhiều nhất trước (FR-043). Đọc ổ đĩa: gọi ở luồng nền.
    /// </summary>
    public IReadOnlyList<(string Folder, int Count)> PlacesOf(AssignmentRecord record) => record.Submissions
        .Select(s => _folders.Locate(s.Folder)).OfType<string>().Select(f => Path.GetDirectoryName(f)!)
        .GroupBy(f => f, StringComparer.OrdinalIgnoreCase).Select(g => (g.Key, g.Count())).OrderByDescending(p => p.Item2).ToList();

    // ───────────── Giao bài ─────────────

    public AssignmentRecord Add(AssignmentArgs args, IEnumerable<string> machines, string? className = null, string? roomId = null, bool closeAtDue = false,
        string? classId = null, IReadOnlyList<AssignmentStudent>? roster = null)
    {
        var record = new AssignmentRecord
        {
            Args = args, GivenAt = _time.GetUtcNow(), RoomId = roomId, CloseAtDue = closeAtDue && args.Due is not null,
            ClassName = string.IsNullOrWhiteSpace(className) ? null : className.Trim(), ClassId = classId, Roster = roster ?? [],
        };
        foreach (var machine in machines.Distinct(StringComparer.OrdinalIgnoreCase)) AddRecipient(record, machine, DeliveryStates.Pending);
        AssignmentRecord copy;
        lock (_lock)
        {
            Save(record);
            _records[args.Id] = record;
            copy = record.Clone();
        }
        Changed?.Invoke(args.Id);
        return copy;
    }

    private string FilesDir(string id) => Path.Combine(_stateDir, "files", id);

    private static string StoredName(int index, string name) => $"{index:00}-{name}";

    /// <summary>
    /// Chép file kèm vào kho riêng của bài, để GV sửa hay rút USB sau đó không ảnh hưởng việc giao và giao tiếp.
    /// Lỗi thì xóa phần đã chép rồi ném lại. Trả đường dẫn bản chép, cùng thứ tự.
    /// </summary>
    public IReadOnlyList<string> SaveFiles(string id, IReadOnlyList<(string Path, string Name)> files)
    {
        if (!StreamIds.IsValid(id)) throw new ArgumentException("id bài không hợp lệ", nameof(id));
        if (files.FirstOrDefault(f => !AssignmentLimits.IsSafeName(f.Name)) is { Name: not null } bad) throw new ArgumentException("tên file không hợp lệ: " + bad.Name, nameof(files));
        if (files.Count == 0) return [];
        string dir = FilesDir(id);
        try
        {
            Directory.CreateDirectory(dir);
            var saved = new List<string>();
            for (int i = 0; i < files.Count; i++)
            {
                string target = Path.Combine(dir, StoredName(i, files[i].Name));
                File.Copy(files[i].Path, target);
                File.SetAttributes(target, FileAttributes.Normal); // file gốc chỉ đọc thì bản chép vẫn xóa được
                saved.Add(target);
            }
            return saved;
        }
        catch { DiscardFiles(id); throw; }
    }

    /// <summary>Bỏ bản chép của một bài chưa tạo xong hoặc đã xóa.</summary>
    public void DiscardFiles(string id)
    {
        if (!StreamIds.IsValid(id)) return;
        try { if (Directory.Exists(FilesDir(id))) Directory.Delete(FilesDir(id), recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Bản chép file kèm theo thứ tự <c>Args.Files</c>. Null nếu thiếu file (bài từ bản cũ, hoặc kho bị xóa tay).</summary>
    public IReadOnlyList<string>? FilePaths(AssignmentRecord record)
    {
        var paths = record.Args.Files.Select((f, i) => Path.Combine(FilesDir(record.Args.Id), StoredName(i, f.Name))).ToList();
        return paths.All(File.Exists) ? paths : null;
    }

    public string? AddRecipients(string id, IEnumerable<string> machines) => Update(id, record =>
    {
        foreach (var machine in machines)
            if (record.Recipient(machine) is null) AddRecipient(record, machine, DeliveryStates.Pending);
        return null;
    });

    /// <summary>Máy đã nhận thì không bị hạ xuống lỗi: giao tiếp lỗi không làm mất bài đang có trên máy.</summary>
    public string? SetDelivery(string id, string machine, string state, string? error = null) => Update(id, record =>
    {
        if (record.Recipient(machine) is not { } r) return "unknown-machine";
        if (r.Delivery == DeliveryStates.Delivered) return null;
        r.Delivery = state;
        r.Error = state == DeliveryStates.Failed ? error ?? "send-failed" : null;
        if (state == DeliveryStates.Delivered) r.DeliveredAt = _time.GetUtcNow();
        return null;
    });

    // ───────────── Học sinh ─────────────

    /// <summary>Các em vừa chọn tên trên một máy. Máy không giữ bài này thì bỏ.</summary>
    public string? SetNames(string id, string machine, IReadOnlyList<Submitter>? names)
    {
        if (AssignmentRoster.Validate(names) is { } invalid) return invalid;
        if (Get(id) is not { } current) return "unknown-assignment";
        if (!AssignmentStatus.HasAssignment(current, machine)) return "unknown-machine";
        var matched = AssignmentRoster.Match(current.Roster, names!);
        if (current.Recipient(machine)!.Names.SequenceEqual(matched)) return null; // máy HS gửi lại sau mỗi lần kết nối
        return Update(id, record =>
        {
            if (record.Recipient(machine) is not { } r) return "unknown-machine";
            r.Names = matched;
            return null;
        });
    }

    /// <summary>GV gán một lần nộp cho một hoặc hai em. Thư mục đã lưu giữ tên cũ.</summary>
    public string? AssignSubmitters(string id, string submissionId, IReadOnlyList<int> nos) => Update(id, record =>
    {
        int index = record.Submissions.FindIndex(s => s.SubmissionId == submissionId);
        if (index < 0) return "unknown-submission";
        var people = nos.Distinct().Select(no => record.Roster.FirstOrDefault(s => s.No == no)).OfType<AssignmentStudent>().Select(s => new Submitter(s.FullName, s.No)).ToList();
        if (people.Count != nos.Count || people.Count is 0 or > AssignmentRoster.MaxSubmitters) return "bad-submitters";
        record.Submissions[index] = record.Submissions[index] with { Submitters = people, StudentName = AssignmentRoster.Join(people) };
        // Đã chấm lúc bài còn ngoài danh sách: điểm theo bài về các em, trừ em đã có điểm riêng
        if (record.Grade(AssignmentGrading.SubmissionKey(submissionId)) is { } grade)
        {
            record.Grades = record.Grades.Where(g => g.Key != grade.Key).ToList();
            foreach (var p in people)
                if (record.Grade(AssignmentGrading.StudentKey(p.No!.Value)) is null) Put(record, grade with { Key = AssignmentGrading.StudentKey(p.No!.Value) });
        }
        return null;
    });

    /// <summary>
    /// Người đứng tên một bài vừa tới. Bài GV thu thì đứng tên các em đã chọn tên trên máy mà chưa nộp (đều nộp rồi thì tất cả).
    /// Null: bài không có danh sách lớp và máy HS không gửi người nộp, chỉ có một tên như bản cũ.
    /// </summary>
    private static List<Submitter>? SubmittersOf(AssignmentRecord record, string machine, SubmitMessage message)
    {
        if (message.Collected && record.Recipient(machine)?.Names is { Count: > 0 } names)
        {
            var pending = names.Where(n => !AssignmentStatus.HasSubmitted(record, n)).ToList();
            return pending.Count > 0 ? pending : [.. names];
        }
        if (message.Submitters is { } people) return AssignmentRoster.Match(record.Roster, people);
        // Tên có dấu cộng hay dấu phẩy từ máy bản cũ không tự tách, vì dễ tách sai
        return record.Roster.Count == 0 ? null : AssignmentRoster.Match(record.Roster, [new Submitter(message.StudentName ?? "")]);
    }

    // ───────────── Chấm và trả bài ─────────────

    private string GradedDir(string id) => Path.Combine(_stateDir, "graded", id);

    public string GradedPath(string id, AssignmentFile file) => Path.Combine(GradedDir(id), file.TransferId + "-" + file.Name);

    private static void Put(AssignmentRecord record, AssignmentGrade grade) => record.Grades = [.. record.Grades.Where(g => g.Key != grade.Key), grade];

    /// <summary>
    /// Đổi kết quả của một đích chấm. Bạn nộp chung nhận cùng kết quả, trừ khi GV chấm riêng. Giá trị không đổi thì không ghi gì.
    /// </summary>
    private string? ChangeGrade(string id, string key, Func<AssignmentGrade, AssignmentGrade> change)
    {
        bool changed = false;
        if (Get(id) is not { } snapshot) return "unknown-assignment";
        if (Apply(snapshot) is { } error) return error;
        return changed ? Update(id, Apply) : null;

        string? Apply(AssignmentRecord record)
        {
            var now = _time.GetUtcNow();
            var target = AssignmentGrading.Targets(record, now).FirstOrDefault(t => t.Key == key);
            if (target is null) return "unknown-target";
            var next = change(target.Grade ?? new AssignmentGrade(key));
            var keys = new List<string> { key };
            if (target.Partner is { } partner && !next.Split && record.Grade(partner)?.Split != true) keys.Add(partner);
            foreach (string k in keys)
            {
                var old = record.Grade(k) ?? new AssignmentGrade(k);
                if (old.SameResult(next) && old.Split == next.Split) continue;
                changed = true;
                var updated = old with { Score = next.Score, Comment = next.Comment, Files = next.Files, Split = next.Split };
                if (!old.SameResult(next))
                    updated = updated with { Revision = old.Revision + 1, GradedAt = now, SubmissionId = AssignmentGrading.LastOf(record, k, now)?.SubmissionId, ReturnError = null };
                if (updated is { IsEmpty: true, ReturnedRevision: 0, Split: false }) record.Grades = record.Grades.Where(g => g.Key != k).ToList();
                else Put(record, updated);
            }
            return null;
        }
    }

    /// <summary>Điểm và nhận xét. Điểm sai hoặc nhận xét quá dài thì không đổi gì.</summary>
    public string? SetGrade(string id, string key, decimal? score, string? comment)
    {
        if (!AssignmentGrading.IsValidScore(score)) return "bad-score";
        comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
        if (comment?.Length > AssignmentGrading.MaxComment) return "bad-comment";
        return ChangeGrade(id, key, g => g with { Score = score, Comment = comment });
    }

    /// <summary>GV xem lại bài nộp mới và giữ điểm cũ: gắn kết quả với lần nộp mới nhất.</summary>
    public string? KeepGrade(string id, string key) => Update(id, record =>
    {
        if (record.Grade(key) is not { } grade) return "unknown-target";
        Put(record, grade with { SubmissionId = AssignmentGrading.LastOf(record, key, _time.GetUtcNow())?.SubmissionId });
        return null;
    });

    /// <summary>Chấm riêng hai em nộp chung, hoặc gộp lại theo kết quả của <paramref name="key"/>.</summary>
    public string? SplitGrade(string id, string key, bool split)
    {
        string? error = Update(id, record =>
        {
            var target = AssignmentGrading.Targets(record, _time.GetUtcNow()).FirstOrDefault(t => t.Key == key);
            if (target?.Partner is not { } partner) return "no-partner";
            foreach (string k in new[] { key, partner })
            {
                var grade = (record.Grade(k) ?? new AssignmentGrade(k)) with { Split = split };
                if (grade is { IsEmpty: true, ReturnedRevision: 0, Split: false }) record.Grades = record.Grades.Where(g => g.Key != k).ToList();
                else Put(record, grade);
            }
            return null;
        });
        if (error is not null || split) return error;
        // Gộp lại: chép kết quả của em đang chọn sang bạn, không tăng số lần sửa của em đang chọn
        return ChangeGrade(id, key, g => g);
    }

    /// <summary>Chép file đã chữa vào kho lúc GV chọn. Sai một file thì không thêm file nào.</summary>
    public string? AddGradedFiles(string id, string key, IReadOnlyList<(string Path, string Name)> files)
    {
        if (Get(id) is not { } record) return "unknown-assignment";
        var existing = AssignmentGrading.Targets(record, _time.GetUtcNow()).FirstOrDefault(t => t.Key == key)?.Grade?.Files ?? [];
        if (existing.Count + files.Count > AssignmentGrading.MaxFiles) return "too-many-files";
        if (existing.Sum(f => f.Size) + files.Sum(f => new FileInfo(f.Path).Length) > AssignmentGrading.MaxFileBytes) return "too-large";
        var added = new List<AssignmentFile>();
        string? error = null;
        try
        {
            Directory.CreateDirectory(GradedDir(id));
            foreach (var (path, name) in files)
            {
                var file = new AssignmentFile(StreamIds.New(), name, 0, new string('0', 64));
                if (AssignmentLimits.ValidateFiles([.. existing, .. added, file], AssignmentGrading.MaxFileBytes, allowEmpty: false) is { } bad) { error = bad; break; }
                string copy = GradedPath(id, file);
                added.Add(file);
                File.Copy(path, copy);
                File.SetAttributes(copy, FileAttributes.Normal);
                added[^1] = file with { Size = new FileInfo(copy).Length, Sha256 = Admin.DeployArgs.HashFile(copy) };
            }
            error ??= ChangeGrade(id, key, g => g with { Files = [.. g.Files, .. added] });
        }
        catch { Discard(); throw; }
        if (error is not null) Discard();
        return error;

        void Discard()
        {
            foreach (var file in added)
                try { File.Delete(GradedPath(id, file)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public string? RemoveGradedFile(string id, string key, string fileId)
    {
        var file = Get(id)?.Grade(key)?.Files.FirstOrDefault(f => f.TransferId == fileId);
        if (file is null) return "unknown-file";
        if (ChangeGrade(id, key, g => g with { Files = g.Files.Where(f => f.TransferId != fileId).ToList() }) is { } error) return error;
        // Bạn nộp chung có thể còn dùng cùng bản chép
        if (Get(id)?.Grades.Any(g => g.Files.Any(f => f.TransferId == fileId)) == false)
            try { File.Delete(GradedPath(id, file)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <param name="revision">Bản đã gửi. GV sửa điểm trong lúc gửi thì trạng thái thành "đã sửa, chưa trả lại".</param>
    public string? SetReturned(string id, string key, int revision, string machine) => Update(id, record =>
    {
        if (record.Grade(key) is not { } grade) return "unknown-target";
        Put(record, grade with { ReturnedRevision = revision, ReturnedAt = _time.GetUtcNow(), ReturnedMachine = machine, ReturnError = null });
        return null;
    });

    public string? SetReturnError(string id, string key, string error) => Update(id, record =>
    {
        if (record.Grade(key) is not { } grade) return "unknown-target";
        Put(record, grade with { ReturnError = error });
        return null;
    });

    // ───────────── Thu bài, đóng, hạn ─────────────

    public string? MarkCollect(string id, IEnumerable<string> machines) => Update(id, record =>
    {
        foreach (var machine in machines)
            if (record.Recipient(machine) is { } r) (r.CollectRequestedAt, r.CollectError) = (_time.GetUtcNow(), null);
        return null;
    });

    public string? SetCollectError(string id, string machine, string error) => Update(id, record =>
    {
        if (record.Recipient(machine) is not { } r) return "unknown-machine";
        r.CollectError = error;
        return null;
    });

    public string? Close(string id) => Update(id, record => { record.ClosedAt ??= _time.GetUtcNow(); return null; });

    /// <summary>Mở lại thì tắt tự đóng, nếu không bài quá hạn sẽ đóng lại ngay.</summary>
    public string? Reopen(string id) => Update(id, record => { (record.ClosedAt, record.CloseAtDue) = (null, false); return null; });

    /// <summary>Đặt lại hạn của bài đang nhận. Null là không hạn.</summary>
    public string? SetDue(string id, DateTimeOffset? due) => Update(id, record =>
    {
        var now = _time.GetUtcNow();
        if (record.IsClosed(now)) return "assignment-closed";
        if (due is { } d && d <= now) return "bad-due";
        record.Args = record.Args with { Due = due };
        if (due is null) record.CloseAtDue = false;
        return null;
    });

    /// <summary>
    /// Các bài của phòng vừa tới hạn cần báo hết giờ. Đánh dấu đã báo (và ghi xuống đĩa) trong cùng một lần khóa nên mỗi hạn chỉ trả một lần.
    /// Quá hạn lâu rồi (Console vừa mở lại) hoặc GV đã đóng thì chỉ đánh dấu.
    /// </summary>
    public IReadOnlyList<AssignmentRecord> TakeDueNotices(string roomId)
    {
        var now = _time.GetUtcNow();
        var due = new List<AssignmentRecord>();
        lock (_lock)
            foreach (var record in _records.Values)
            {
                if (record.Args.Due is not { } d || now < d || record.DueNoticeFor == d || !InRoom(record, roomId)) continue;
                record.DueNoticeFor = d;
                // Không ghi được thì vẫn giữ dấu trong bộ nhớ: báo thiếu một lần sau khi mở lại còn hơn nhắc học sinh mỗi 2 giây.
                try { Save(record); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                if (record.ClosedAt is null && now - d <= DueNoticeWindow) due.Add(record.Clone());
            }
        return due;
    }

    /// <summary>Bài cũ không ghi phòng thì coi như thuộc phòng đang mở.</summary>
    public static bool InRoom(AssignmentRecord record, string? roomId) =>
        roomId is not null && (record.RoomId is null || string.Equals(record.RoomId, roomId, StringComparison.OrdinalIgnoreCase));

    /// <summary>Chuyển bản ghi (cả điểm) và file đã chữa sang "deleted", bỏ bản chép file kèm. Thư mục bài nộp giữ nguyên.</summary>
    public string? Delete(string id)
    {
        lock (_lock)
        {
            if (!_records.TryGetValue(id, out var record)) return "unknown-assignment";
            if (AssignmentStatus.Rows(record, _time.GetUtcNow()).Any(r => r.Code == AssignmentStatus.Collecting)) return "collecting";
            string deleted = Path.Combine(_stateDir, "deleted");
            Directory.CreateDirectory(deleted);
            File.Move(Path.Combine(_stateDir, id + ".json"), Path.Combine(deleted, id + ".json"), overwrite: true);
            _records.Remove(id);
            try
            {
                string target = Path.Combine(deleted, "graded", id);
                if (Directory.Exists(GradedDir(id)) && !Directory.Exists(target))
                {
                    Directory.CreateDirectory(Path.Combine(deleted, "graded"));
                    Directory.Move(GradedDir(id), target);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // GV đang mở file chữa: để lại chỗ cũ, bài vẫn xóa được
        }
        DiscardFiles(id);
        Changed?.Invoke(id);
        return null;
    }

    /// <summary>Đổi một bản sao, ghi xuống đĩa rồi mới thay vào sổ: ghi lỗi thì sổ còn nguyên như trên đĩa.</summary>
    private string? Update(string id, Func<AssignmentRecord, string?> change)
    {
        lock (_lock)
        {
            if (!_records.TryGetValue(id, out var record)) return "unknown-assignment";
            var next = record.Clone();
            if (change(next) is { } error) return error;
            Save(next);
            _records[id] = next;
        }
        Changed?.Invoke(id);
        return null;
    }

    // ───────────── Nhận bài nộp ─────────────

    /// <summary>
    /// Lưu bài nộp. <paramref name="tempPaths"/> là file tạm đã kiểm SHA-256, cùng thứ tự với <c>message.Files</c>.
    /// Trả mã lỗi, hoặc null và bản ghi. Lỗi ghi đĩa thì xóa phần dở và ném lại.
    /// </summary>
    public (string? Error, SubmissionRecord? Record) Accept(string machine, SubmitMessage message, IReadOnlyList<string> tempPaths)
    {
        var record = Get(message.AssignmentId);
        if (record is null) return ("unknown-assignment", null);
        string? error = AssignmentLimits.ValidateFiles(message.Files, record.Args.MaxSubmitBytes, allowEmpty: false);
        if (error is not null) return (error, null);
        if (!StreamIds.IsValid(message.SubmissionId)) return ("bad-id", null);
        if (message.Submitters is not null && AssignmentRoster.Validate(message.Submitters) is { } badPeople) return (badPeople, null);
        var now = _time.GetUtcNow();
        if (record.IsClosed(now) && !(message.Collected && record.Recipient(machine)?.CollectRequestedAt is { } asked && now - asked <= CollectWindow))
            return ("assignment-closed", null);

        var submitters = SubmittersOf(record, machine, message);
        string studentName = submitters is null ? (message.StudentName ?? "").Trim() : AssignmentRoster.Join(submitters);
        string student = AssignmentLimits.SafeFolderName(submitters is null ? studentName : AssignmentRoster.FolderName(submitters), "(không tên)");
        if (record.Submissions.Any(s => s.SubmissionId == message.SubmissionId)) return ("bad-id", null); // cùng một lần nộp gửi lại
        string relative = Path.Combine(RelativeFolderOf(record.Args, record.ClassName),
            $"{AssignmentLimits.SafeFolderName(machine, "may")} - {student} - {now.ToLocalTime():yyyyMMdd-HHmmss}");
        string? folder = null;
        AssignmentRecord saved;
        SubmissionRecord submission;
        try
        {
            (folder, _) = Store(relative, message, tempPaths);
            if (folder is null) return ("bad-id", null);
            submission = new SubmissionRecord(message.SubmissionId, machine, studentName, now, folder,
                message.Files.Select(f => f.Name).ToList(), message.Files.Sum(f => f.Size),
                Receipt.Compute(message.AssignmentId, message.Files), message.Collected,
                Math.Clamp(message.Skipped, 0, MaxCount), message.WorkFiles is { } work ? Math.Clamp(work, 0, MaxCount) : null, submitters);
            lock (_lock)
            {
                if (!_records.TryGetValue(message.AssignmentId, out var current)) saved = null!; // GV vừa xóa bài
                else
                {
                    var next = current.Clone();
                    next.Submissions.Add(submission);
                    var recipient = next.Recipient(machine) ?? AddRecipient(next, machine, DeliveryStates.Delivered);
                    // Có bài nộp thì chắc chắn máy đã nhận bài, kể cả khi lúc giao bị coi là lỗi vì trả lời chậm
                    if (recipient.Delivery != DeliveryStates.Delivered) (recipient.Delivery, recipient.Error, recipient.DeliveredAt) = (DeliveryStates.Delivered, null, now);
                    recipient.CollectError = null;
                    Save(next);
                    _records[message.AssignmentId] = next;
                    saved = next.Clone();
                }
            }
        }
        catch (Exception ex)
        {
            if (folder is not null) SubmissionMover.TryDeleteFolder(folder);
            if (FolderCheck.IsWriteError(ex)) _folders.ReportRejected(machine);
            throw;
        }
        if (saved is null)
        {
            SubmissionMover.TryDeleteFolder(folder);
            return ("unknown-assignment", null);
        }
        _folders.ReportSaved(machine, FolderCheck.IsUnder(folder, _folders.Fallback));
        SubmissionAdded?.Invoke(saved, submission);
        Changed?.Invoke(message.AssignmentId);
        return (null, submission);
    }

    /// <summary>
    /// Lưu file vào thư mục đang dùng, không được thì vào nơi lưu tạm (specs/005-thu-muc-bai-nop, FR-030). Đang biết là hỏng thì vào thẳng nơi
    /// lưu tạm: ổ mạng treo sẽ làm cả lớp chờ. File tạm của phiên còn nguyên tới khi lưu xong, nên thử được hai nơi.
    /// Folder null: đã có thư mục của chính lần nộp này.
    /// </summary>
    private (string? Folder, bool Temporary) Store(string relative, SubmitMessage message, IReadOnlyList<string> tempPaths)
    {
        string current = _folders.Current;
        if (_folders.Problem is null)
        {
            try { return (StoreIn(current, relative, message, tempPaths), false); }
            // File tạm biến mất thì không phải lỗi của thư mục, lưu nơi khác cũng không được
            catch (Exception ex) when (FolderCheck.IsWriteError(ex) && tempPaths.All(File.Exists)) { _folders.ReportFailure(current, ex); }
        }
        return (StoreIn(_folders.Fallback, relative, message, tempPaths), true);
    }

    /// <summary>Chép vào thư mục tên tạm rồi đổi tên: mất điện giữa chừng không để lại thư mục trông như đã nộp đủ (FR-037).</summary>
    private static string? StoreIn(string root, string relative, SubmitMessage message, IReadOnlyList<string> tempPaths)
    {
        string folder = Path.Combine(root, relative);
        if (Directory.Exists(folder)) folder += "-" + message.SubmissionId[..8];
        if (Directory.Exists(folder)) return null;
        string part = Path.Combine(root, SubmissionMover.PartPrefix + message.SubmissionId);
        try
        {
            Directory.CreateDirectory(part);
            for (int i = 0; i < tempPaths.Count; i++) SubmissionMover.Copy(tempPaths[i], Path.Combine(part, message.Files[i].Name));
            Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
            SubmissionMover.MoveFolder(part, folder);
            return folder;
        }
        catch
        {
            SubmissionMover.TryDeleteFolder(part);
            throw;
        }
    }

    private void Save(AssignmentRecord record)
    {
        string path = Path.Combine(_stateDir, record.Args.Id + ".json");
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(record, QlpmJson.Options));
        File.Move(path + ".tmp", path, overwrite: true);
    }
}
