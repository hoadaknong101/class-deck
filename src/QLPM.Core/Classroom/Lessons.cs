using System.IO.Compression;
using System.Text.Json;
using QLPM.Core.Protocol;

namespace QLPM.Core.Classroom;

/// <summary>
/// lesson.open: mở bài giảng / game HTML trên máy HS. Gói là một file .html hoặc .zip (có index.html), gửi trước qua blob.
/// Máy HS giải nén vào thư mục riêng và mở bằng WebView2 với tên miền ảo https://lesson.qlpm/ (không cần máy chủ web,
/// không ra Internet). Trang báo kết quả về GV bằng <c>qlpm.report({...})</c>.
/// </summary>
public sealed record LessonArgs(string Id, string Title, AssignmentFile Package, string Entry = "index.html", bool Fullscreen = false)
{
    public const long MaxPackageBytes = 300L << 20;

    public string? Validate()
    {
        if (!StreamIds.IsValid(Id)) return "bad-id";
        if (string.IsNullOrWhiteSpace(Title) || Title.Length > 100) return "bad-title";
        if (Package is null) return "bad-package";
        string ext = Path.GetExtension(Package.Name).ToLowerInvariant();
        if (ext is not (".zip" or ".html" or ".htm")) return "bad-package";
        string? error = AssignmentLimits.ValidateFiles([Package], MaxPackageBytes, allowEmpty: false);
        if (error is not null) return error;
        return LessonPackage.IsSafeRelativePath(Entry) ? null : "bad-entry";
    }
}

public sealed record LessonCloseArgs(string Id);

/// <summary>Agent → Console: dữ liệu trang bài giảng/game gửi về (điểm, tiến độ…), JSON ≤ 4 KB.</summary>
public sealed record LessonReportMessage(string LessonId, string StudentName, JsonElement Data) : Message
{
    public const int MaxBytes = 4096;
}

public static class LessonPackage
{
    public const int MaxEntries = 5000;
    public const long MaxExtractedBytes = 1L << 30;

    /// <summary>Đường dẫn tương đối trong gói: a/b/c.html, không "..", không gốc, không ký tự cấm.</summary>
    public static bool IsSafeRelativePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 260) return false;
        var parts = path.Replace('\\', '/').Split('/');
        return parts.All(p => p.Length > 0 && p is not "." and not ".." && p.IndexOfAny(Path.GetInvalidFileNameChars()) < 0);
    }

    /// <summary>
    /// Giải nén an toàn (chặn zip-slip, giới hạn số file và dung lượng sau giải nén). Gói .html thì chép thành index.html.
    /// Trả đường dẫn trang mở đầu, hoặc ném <see cref="InvalidDataException"/>.
    /// </summary>
    public static string Extract(string packagePath, string packageName, string entry, string targetDir)
    {
        if (Directory.Exists(targetDir)) Directory.Delete(targetDir, recursive: true);
        Directory.CreateDirectory(targetDir);
        string root = Path.GetFullPath(targetDir) + Path.DirectorySeparatorChar;
        if (!packageName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(packagePath, Path.Combine(targetDir, "index.html"));
            return "index.html";
        }
        using var zip = ZipFile.OpenRead(packagePath);
        if (zip.Entries.Count > MaxEntries) throw new InvalidDataException("too-many-entries");
        long total = 0;
        foreach (var e in zip.Entries)
        {
            if (e.FullName.EndsWith('/') || e.FullName.EndsWith('\\')) continue; // thư mục
            if (!IsSafeRelativePath(e.FullName)) throw new InvalidDataException("bad-entry-name");
            string dest = Path.GetFullPath(Path.Combine(targetDir, e.FullName));
            if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("zip-slip");
            total += e.Length;
            if (total > MaxExtractedBytes) throw new InvalidDataException("too-large");
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            e.ExtractToFile(dest, overwrite: true);
        }
        string normalized = entry.Replace('\\', '/');
        if (File.Exists(Path.Combine(targetDir, normalized))) return normalized;
        // Gói nén cả thư mục ngoài: tìm index.html nông nhất
        var found = Directory.EnumerateFiles(targetDir, Path.GetFileName(normalized), SearchOption.AllDirectories)
            .OrderBy(p => p.Count(c => c == Path.DirectorySeparatorChar)).FirstOrDefault()
            ?? throw new InvalidDataException("no-entry");
        return Path.GetRelativePath(targetDir, found).Replace('\\', '/');
    }
}

/// <summary>Console: báo cáo gần nhất của từng máy cho mỗi bài giảng đang mở.</summary>
public sealed class LessonBoard
{
    private readonly object _lock = new();
    private readonly Dictionary<string, (LessonArgs Args, DateTimeOffset OpenedAt, List<string> Machines, Dictionary<string, (string Student, JsonElement Data, DateTimeOffset At, int Count)> Reports)> _lessons = new();

    public event Action<string, string>? ReportReceived; // lessonId, machine

    public void Open(LessonArgs args, IEnumerable<string> machines)
    {
        lock (_lock) _lessons[args.Id] = (args, DateTimeOffset.UtcNow, machines.ToList(), new(StringComparer.OrdinalIgnoreCase));
    }

    public bool Accept(string machine, LessonReportMessage message)
    {
        if (message.Data.ValueKind != JsonValueKind.Object || message.Data.GetRawText().Length > LessonReportMessage.MaxBytes) return false;
        lock (_lock)
        {
            if (!_lessons.TryGetValue(message.LessonId ?? "", out var lesson)) return false;
            string name = (message.StudentName ?? "").Trim();
            if (name.Length > 80) name = name[..80];
            int count = lesson.Reports.TryGetValue(machine, out var old) ? old.Count + 1 : 1;
            lesson.Reports[machine] = (name, message.Data.Clone(), DateTimeOffset.UtcNow, count);
        }
        ReportReceived?.Invoke(message.LessonId!, machine);
        return true;
    }

    public IReadOnlyList<(LessonArgs Args, DateTimeOffset OpenedAt)> All
    {
        get { lock (_lock) return _lessons.Values.OrderByDescending(l => l.OpenedAt).Select(l => (l.Args, l.OpenedAt)).ToList(); }
    }

    public IReadOnlyList<(string Machine, string Student, string Data, DateTimeOffset? At, int Count)> Rows(string lessonId)
    {
        lock (_lock)
        {
            if (!_lessons.TryGetValue(lessonId, out var l)) return [];
            return l.Machines.Concat(l.Reports.Keys).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(m => m, StringComparer.OrdinalIgnoreCase)
                .Select(m => l.Reports.TryGetValue(m, out var r)
                    ? (m, r.Student, r.Data.GetRawText(), (DateTimeOffset?)r.At, r.Count)
                    : (m, "", "", null, 0))
                .ToList();
        }
    }
}
