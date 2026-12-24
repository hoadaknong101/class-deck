using System.Text.Json;
using QLPM.Core.Admin;
using QLPM.Core.Protocol;

namespace QLPM.Core.Classroom;

/// <summary>Bài mẫu: chỉ nội dung bài. Không có lớp, máy, học sinh, bài nộp hay điểm.</summary>
public sealed record AssignmentTemplate(string Id, string Title, string Instructions, List<AssignmentFile> Files, int MaxSubmitMB,
    int? DueMinutes, string? Grade, string? Subject, DateTimeOffset UpdatedAt, int Version = 1)
{
    internal bool IsReadable => StreamIds.IsValid(Id) && !string.IsNullOrWhiteSpace(Title) && Title.Length <= AssignmentLimits.MaxTitle && Instructions is not null
        && MaxSubmitMB is >= 1 and <= AssignmentLimits.MaxSubmitMBLimit && AssignmentLimits.ValidateFiles(Files, AssignmentLimits.MaxGiveBytes, allowEmpty: true) is null;
}

/// <summary>Một mục trong kho. <see cref="Problem"/> khác null là chưa dùng được, ví dụ "Thiếu file: de.docx".</summary>
public sealed record TemplateEntry(AssignmentTemplate Template, string Folder, string? Problem, bool Readable = true)
{
    public string Id => Template.Id;
    public long Size => Template.Files.Sum(f => f.Size);
    public string FilePath(int index) => Path.Combine(Folder, "files", $"{index:00}-{Template.Files[index].Name}");
    public IReadOnlyList<(string Path, string Name)> Files => Template.Files.Select((f, i) => (FilePath(i), f.Name)).ToList();
}

/// <summary>Nội dung để cất hoặc sửa một bài mẫu.</summary>
public sealed record AssignmentTemplateContent(string Title, string Instructions, int MaxSubmitMB, int? DueMinutes, string? Grade, string? Subject);

/// <summary>
/// Kho bài mẫu: mỗi bài một thư mục có <c>bai-mau.json</c> và bản chép file kèm. GV chép cả thư mục sang máy khác được.
/// Dựng xong ở thư mục tạm rồi mới đổi tên, nên lỗi giữa chừng không để lại bài dở. An toàn đa luồng.
/// </summary>
public sealed class AssignmentTemplateLibrary
{
    public const int MaxCount = 1000;
    private const string InfoFile = "bai-mau.json", TempPrefix = ".tam-", OldPrefix = ".cu-", DeletedName = "Đã xóa";

    private readonly string _root;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private readonly HashSet<string> _badHash = new(StringComparer.OrdinalIgnoreCase); // file sai SHA-256, chỉ biết sau khi Verify

    public AssignmentTemplateLibrary(string root, TimeProvider? time = null)
    {
        (_root, _time) = (root, time ?? TimeProvider.System);
        try { Recover(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // thư mục đang mở: lần sau dọn tiếp
    }

    private string DeletedDir => Path.Combine(_root, DeletedName);

    /// <summary>Console tắt giữa lúc cất hoặc sửa: bỏ bản dở, đưa bản cũ về chỗ nếu bản mới chưa vào.</summary>
    private void Recover()
    {
        if (!Directory.Exists(_root)) return;
        foreach (string dir in Directory.GetDirectories(_root, TempPrefix + "*")) Directory.Delete(dir, recursive: true);
        foreach (string dir in Directory.GetDirectories(_root, OldPrefix + "*"))
        {
            string id = Path.GetFileName(dir)[OldPrefix.Length..];
            if (Read(_root).Any(e => e.Id == id)) Directory.Delete(dir, recursive: true);
            else if (Load(dir) is { Readable: true } old) Directory.Move(dir, Path.Combine(_root, FolderName(old.Template)));
        }
    }

    /// <summary>Mọi bài mẫu, xếp theo tên. Chỉ kiểm file còn và đúng cỡ; SHA-256 kiểm khi dùng (<see cref="Verify"/>).</summary>
    public IReadOnlyList<TemplateEntry> All { get { lock (_lock) return Read(_root); } }

    public IReadOnlyList<TemplateEntry> Deleted { get { lock (_lock) return Read(DeletedDir); } }

    public TemplateEntry? Get(string id) => All.FirstOrDefault(e => e.Id == id);

    /// <summary>Bài mẫu trùng tên, không phân biệt hoa thường.</summary>
    public TemplateEntry? FindTitle(string title) => All.FirstOrDefault(e => e.Readable && Same(e.Template.Title, title));

    /// <summary>"Bài 3", đã có thì "Bài 3 (2)".</summary>
    public string UniqueTitle(string title)
    {
        var taken = All.Select(e => e.Template.Title).ToList();
        string result = title.Trim();
        for (int n = 2; taken.Any(t => Same(t, result)); n++)
        {
            string suffix = $" ({n})";
            result = title.Trim()[..Math.Min(title.Trim().Length, AssignmentLimits.MaxTitle - suffix.Length)] + suffix;
        }
        return result;
    }

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.CurrentCultureIgnoreCase);

    private List<TemplateEntry> Read(string dir) => !Directory.Exists(dir) ? [] : Directory.GetDirectories(dir)
        .Where(d => !Path.GetFileName(d).StartsWith('.') && !string.Equals(Path.GetFileName(d), DeletedName, StringComparison.OrdinalIgnoreCase))
        .Select(Load).OfType<TemplateEntry>().OrderBy(e => e.Template.Title, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>Null: thư mục không phải bài mẫu.</summary>
    private TemplateEntry? Load(string folder)
    {
        string info = Path.Combine(folder, InfoFile);
        if (!File.Exists(info)) return null;
        AssignmentTemplate? template = null;
        try { template = JsonSerializer.Deserialize<AssignmentTemplate>(File.ReadAllText(info), QlpmJson.Options); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }
        if (template is not { IsReadable: true })
            return new TemplateEntry(new AssignmentTemplate("hong:" + Path.GetFileName(folder), Path.GetFileName(folder), "", [], 50, null, null, null, Directory.GetLastWriteTimeUtc(folder)), folder, "Không đọc được bài mẫu này", Readable: false);
        var entry = new TemplateEntry(template, folder, null);
        for (int i = 0; i < template.Files.Count; i++)
        {
            var file = new FileInfo(entry.FilePath(i));
            if (!file.Exists) return entry with { Problem = "Thiếu file: " + template.Files[i].Name };
            if (file.Length != template.Files[i].Size || _badHash.Contains(file.FullName)) return entry with { Problem = "File bị thay đổi: " + template.Files[i].Name };
        }
        return entry;
    }

    /// <summary>Kiểm SHA-256 trước khi dùng. Trả mục với <c>Problem</c> khác null nếu hỏng; null là không còn bài mẫu này.</summary>
    public TemplateEntry? Verify(string id)
    {
        if (Get(id) is not { Readable: true, Problem: null } entry) return Get(id);
        for (int i = 0; i < entry.Template.Files.Count; i++)
            if (!string.Equals(DeployArgs.HashFile(entry.FilePath(i)), entry.Template.Files[i].Sha256, StringComparison.OrdinalIgnoreCase))
                lock (_lock) _badHash.Add(new FileInfo(entry.FilePath(i)).FullName);
        return Get(id);
    }

    private static string FolderName(AssignmentTemplate t) => AssignmentLimits.SafeFolderName(t.Title, "Bài mẫu") + " (" + t.Id[..6] + ")";

    /// <summary>Cất bài mẫu mới. <paramref name="replaceId"/>: bản cùng tên bị thay, chuyển vào "Đã xóa".</summary>
    public (string? Error, AssignmentTemplate? Template) Save(AssignmentTemplateContent content, IReadOnlyList<(string Path, string Name)> files, string? replaceId = null)
    {
        lock (_lock)
        {
            if (replaceId is null && Read(_root).Count >= MaxCount) return ("too-many", null);
            var replaced = replaceId is null ? null : Read(_root).FirstOrDefault(e => e.Id == replaceId);
            return Build(StreamIds.New(), content, files, temp =>
            {
                if (replaced is null) return;
                Directory.CreateDirectory(DeletedDir);
                Directory.Move(replaced.Folder, Path.Combine(DeletedDir, Path.GetFileName(replaced.Folder)));
            }, () =>
            {
                if (replaced is not null) Directory.Move(Path.Combine(DeletedDir, Path.GetFileName(replaced.Folder)), replaced.Folder);
            });
        }
    }

    /// <summary>Cất từ bài đã giao. Hạn thành số phút làm bài, chỉ lấy khi từ 1 đến 1440.</summary>
    public static AssignmentTemplateContent ContentOf(AssignmentRecord record, string title, string? grade, string? subject) =>
        new(title, record.Args.Instructions ?? "", record.Args.MaxSubmitMB,
            record.Args.Due is { } due && (int)Math.Round((due - record.GivenAt).TotalMinutes) is >= 1 and <= AssignmentDue.MaxMinutes and var minutes ? minutes : null, grade, subject);

    /// <summary>Sửa tại chỗ, giữ id. <paramref name="files"/> có thể trỏ vào chính bản đang sửa.</summary>
    public (string? Error, AssignmentTemplate? Template) Update(string id, AssignmentTemplateContent content, IReadOnlyList<(string Path, string Name)> files)
    {
        lock (_lock)
        {
            if (Read(_root).FirstOrDefault(e => e.Id == id) is not { Readable: true } old) return ("unknown-template", null);
            string aside = Path.Combine(_root, OldPrefix + id);
            var result = Build(id, content, files, _ => Directory.Move(old.Folder, aside), () => Directory.Move(aside, old.Folder));
            if (result.Error is null)
            {
                try { Directory.Delete(aside, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // Recover dọn lần sau
                _badHash.Clear();
            }
            return result;
        }
    }

    /// <param name="before">Dọn chỗ ngay trước khi đưa bản mới vào.</param>
    /// <param name="undo">Trả lại như cũ nếu không đưa được bản mới vào.</param>
    private (string? Error, AssignmentTemplate? Template) Build(string id, AssignmentTemplateContent content, IReadOnlyList<(string Path, string Name)> files, Action<string> before, Action undo)
    {
        string title = content.Title.Trim();
        if (title.Length is 0 or > AssignmentLimits.MaxTitle) return ("bad-title", null);
        if (content.MaxSubmitMB is < 1 or > AssignmentLimits.MaxSubmitMBLimit) return ("bad-size", null);
        var planned = files.Select(f => new AssignmentFile(StreamIds.New(), f.Name, new FileInfo(f.Path) is { Exists: true } info ? info.Length : -1, new string('0', 64))).ToList();
        if (planned.Any(f => f.Size < 0)) return ("missing-files", null);
        if (AssignmentLimits.ValidateFiles(planned, AssignmentLimits.MaxGiveBytes, allowEmpty: true) is { } bad) return (bad, null);

        string temp = Path.Combine(_root, TempPrefix + id);
        try
        {
            Directory.CreateDirectory(Path.Combine(temp, "files"));
            var stored = new List<AssignmentFile>();
            for (int i = 0; i < files.Count; i++)
            {
                string copy = Path.Combine(temp, "files", $"{i:00}-{files[i].Name}");
                File.Copy(files[i].Path, copy, overwrite: true);
                File.SetAttributes(copy, FileAttributes.Normal);
                stored.Add(planned[i] with { Size = new FileInfo(copy).Length, Sha256 = DeployArgs.HashFile(copy) });
            }
            var template = new AssignmentTemplate(id, title, content.Instructions.Trim(), stored, content.MaxSubmitMB, content.DueMinutes, Clean(content.Grade), Clean(content.Subject), _time.GetUtcNow());
            File.WriteAllText(Path.Combine(temp, InfoFile), JsonSerializer.Serialize(template, QlpmJson.Pretty));
            before(temp);
            try { Directory.Move(temp, Path.Combine(_root, FolderName(template))); }
            catch { undo(); throw; }
            return (null, template);
        }
        catch
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }

        static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    /// <summary>Chuyển vào "Đã xóa".</summary>
    public string? Delete(string id) => Move(id, _root, DeletedDir);

    public string? Restore(string id) => Move(id, DeletedDir, _root);

    private string? Move(string id, string from, string to)
    {
        lock (_lock)
        {
            if (Read(from).FirstOrDefault(e => e.Id == id) is not { } entry) return "unknown-template";
            Directory.CreateDirectory(to);
            string target = Path.Combine(to, Path.GetFileName(entry.Folder));
            if (Directory.Exists(target)) return "already-there"; // GV đã chép tay một bản cùng tên vào đó
            Directory.Move(entry.Folder, target);
            return null;
        }
    }
}
