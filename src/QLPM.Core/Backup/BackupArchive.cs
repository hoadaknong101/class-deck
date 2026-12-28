using System.Buffers;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using QLPM.Core.Admin;
using QLPM.Core.Classroom;

namespace QLPM.Core.Backup;

/// <summary>Lỗi sao lưu, khôi phục có câu báo cho GV.</summary>
public sealed class BackupException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Hai thư mục gốc chứa dữ liệu của GV.</summary>
public sealed record BackupRoots(string DataDir, string FilesDir)
{
    public static BackupRoots Default => new(QlpmPaths.UserDataDir, QlpmPaths.ClassFilesDir) { SubmissionDirs = SubmissionFolders.Load().All };

    /// <summary>Các nơi chứa bài nộp, nơi đang dùng đứng đầu. Null là chỉ có thư mục mặc định trong <see cref="FilesDir"/>.</summary>
    public IReadOnlyList<string>? SubmissionDirs { get; init; }

    public IReadOnlyList<string> AllSubmissionDirs => SubmissionDirs ?? [Under(DataDir, FilesDir, BackupArchive.SubmissionsUnit)];

    /// <summary>Nơi để bản tự lưu trước khi khôi phục.</summary>
    public string BackupsDir => Path.Combine(DataDir, "backups");

    /// <summary>Đường dẫn trong file sao lưu ("data/…", "files/…") → đường dẫn trên máy.</summary>
    public string Resolve(string path) =>
        path == BackupArchive.SubmissionsUnit ? AllSubmissionDirs[0]
        : path.StartsWith(BackupArchive.SubmissionsUnit + "/", StringComparison.Ordinal)
            ? Path.Combine(AllSubmissionDirs[0], path[(BackupArchive.SubmissionsUnit.Length + 1)..].Replace('/', Path.DirectorySeparatorChar))
        : Under(DataDir, FilesDir, path);

    internal static string Under(string dataDir, string filesDir, string path)
    {
        int slash = path.IndexOf('/');
        string root = path[..slash] == "data" ? dataDir : filesDir;
        return Path.Combine(root, path[(slash + 1)..].Replace('/', Path.DirectorySeparatorChar));
    }
}

public sealed record BackupFile(string Path, long Size, string Sha256);

public sealed record BackupCounts(int Classes, int Students, int Exams, int Quizzes, int Assignments);

/// <summary>manifest.json trong file sao lưu.</summary>
public sealed record BackupManifest
{
    public int Format { get; init; }
    public string AppVersion { get; init; } = "";
    public DateTimeOffset CreatedAt { get; init; }
    public string Computer { get; init; } = "";
    /// <summary>Các mục có mặt lúc sao lưu, kể cả mục trống.</summary>
    public IReadOnlyList<string> Units { get; init; } = [];
    public BackupCounts Counts { get; init; } = new(0, 0, 0, 0, 0);
    public IReadOnlyList<BackupFile> Files { get; init; } = [];

    [System.Text.Json.Serialization.JsonIgnore] public bool HasSubmissions => Units.Contains(BackupArchive.SubmissionsUnit);
}

/// <param name="Skipped">File không đọc được, không có trong bản sao lưu.</param>
public sealed record BackupResult(string Path, BackupManifest Manifest, IReadOnlyList<string> Skipped);

public sealed record BackupProgress(string Stage, int Done, int Total);

/// <summary>Lần sao lưu gần nhất do GV bấm.</summary>
public sealed record LastBackup(DateTimeOffset At, string Path)
{
    public static readonly TimeSpan RemindAfter = TimeSpan.FromDays(30);

    private static string PathIn(BackupRoots roots) => System.IO.Path.Combine(roots.BackupsDir, "last.json");
    public static LastBackup? Load(BackupRoots roots) => RoomFiles.Load<LastBackup>(PathIn(roots));
    public void Save(BackupRoots roots) => RoomFiles.Save(PathIn(roots), this);
}

/// <summary>
/// File sao lưu .qlpmbackup: zip gồm manifest.json và dữ liệu GV (specs/003-sao-luu/data-model.md).
/// Không có khóa GV, khóa API, nhật ký hoạt động.
/// </summary>
public static class BackupArchive
{
    public const int Format = 1;
    public const string Extension = ".qlpmbackup";
    public const string SubmissionsUnit = "files/Bài nộp";
    public const string SettingsUnit = "data/teacher.json";
    private const string ManifestName = "manifest.json";
    private const long MaxManifestBytes = 64L << 20;

    /// <summary>Các mục được thay khi khôi phục. Mục cuối "teacher.json" là file, còn lại là thư mục.</summary>
    public static readonly IReadOnlyList<string> ReplacedUnits =
        ["data/classes", "data/assignments", "data/quizzes", "data/rooms", "files/Đề thi", "files/Bài mẫu", "files/Bài giảng AI", SettingsUnit];

    // ───────────── Tạo ─────────────

    /// <summary>Tạo file sao lưu rồi đọc lại để kiểm. Hủy hoặc lỗi thì không để lại file dở, file cũ cùng tên còn nguyên.</summary>
    public static BackupResult Create(string target, BackupRoots roots, bool includeSubmissions, DateTimeOffset now,
        IProgress<BackupProgress>? progress = null, CancellationToken cancel = default)
    {
        target = Path.GetFullPath(target);
        string temp = target + ".tmp";
        var units = includeSubmissions ? ReplacedUnits.Append(SubmissionsUnit).ToList() : ReplacedUnits.ToList();
        var skipped = new List<string>();
        try
        {
            var sources = new List<(string Entry, string Path)>();
            foreach (string unit in units.Where(u => u != SubmissionsUnit)) Collect(unit, roots.Resolve(unit), sources, skipped);
            if (includeSubmissions) CollectSubmissions(roots.AllSubmissionDirs, sources, skipped);
            sources.RemoveAll(s => string.Equals(s.Path, target, StringComparison.OrdinalIgnoreCase));

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var files = new List<BackupFile>();
            BackupManifest manifest;
            using (var zip = new ZipArchive(new FileStream(temp, FileMode.Create, FileAccess.ReadWrite), ZipArchiveMode.Create))
            {
                for (int i = 0; i < sources.Count; i++)
                {
                    cancel.ThrowIfCancellationRequested();
                    progress?.Report(new BackupProgress("Đang sao lưu", i, sources.Count));
                    FileStream source;
                    try { source = new FileStream(sources[i].Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Console vừa thay file bằng bản mới hoặc GV vừa xóa: không còn thì không phải là thiếu
                        if (File.Exists(sources[i].Path)) skipped.Add(sources[i].Path);
                        continue;
                    }
                    using (source)
                    using (var entry = zip.CreateEntry(sources[i].Entry, CompressionLevel.Fastest).Open())
                    {
                        var (size, hash) = CopyHashed(source, entry, long.MaxValue, cancel);
                        files.Add(new BackupFile(sources[i].Entry, size, hash));
                    }
                }
                manifest = new BackupManifest
                {
                    Format = Format, AppVersion = QlpmPaths.ProductVersion, CreatedAt = now, Computer = Environment.MachineName,
                    Units = units.Where(u => u != SettingsUnit || files.Any(f => f.Path == SettingsUnit)).ToList(),
                    Counts = Count(roots, files), Files = files,
                };
                using var stream = zip.CreateEntry(ManifestName, CompressionLevel.Fastest).Open();
                JsonSerializer.Serialize(stream, manifest, RoomFiles.Json);
            }
            Verify(temp, progress, cancel);
            File.Move(temp, target, overwrite: true);
            return new BackupResult(target, manifest, skipped);
        }
        catch
        {
            try { File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>Gộp bài nộp ở mọi nơi vào một mục. Ổ không tới được thì báo thiếu; thư mục không còn trên ổ vẫn đọc được thì coi như không có bài.</summary>
    private static void CollectSubmissions(IReadOnlyList<string> dirs, List<(string Entry, string Path)> found, List<string> skipped)
    {
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string dir in dirs)
        {
            if (!Directory.Exists(dir) && Path.GetPathRoot(dir) is { Length: > 0 } root && !Directory.Exists(root)) { skipped.Add(dir); continue; }
            var here = new List<(string Entry, string Path)>();
            Collect(SubmissionsUnit, dir, here, skipped);
            foreach (var item in here)
            {
                if (seen.TryAdd(item.Entry, item.Path)) found.Add(item);
                else if (!SameContent(item.Path, seen[item.Entry])) skipped.Add(item.Path);
            }
        }
    }

    /// <summary>Không đọc được thì coi là khác.</summary>
    internal static bool SameContent(string a, string b)
    {
        try
        {
            if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
            using FileStream x = Open(a), y = Open(b);
            return SHA256.HashData(x).AsSpan().SequenceEqual(SHA256.HashData(y));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }

        static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    }

    private static void Collect(string entry, string path, List<(string, string)> found, List<string> skipped)
    {
        if (File.Exists(path)) { found.Add((entry, path)); return; }
        var dir = new DirectoryInfo(path);
        if (!dir.Exists) return;
        try
        {
            foreach (var item in dir.EnumerateFileSystemInfos().OrderBy(i => i.Name, StringComparer.Ordinal))
            {
                bool isDir = item is DirectoryInfo;
                if (!isDir && (item.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || item.Name.StartsWith("~$", StringComparison.Ordinal))) continue;
                if (isDir && SubmissionMover.IsWorkFolder(item.Name)) continue;
                string child = entry + "/" + item.Name;
                if (!IsSafePath(child) || item.LinkTarget is not null) skipped.Add(item.FullName);
                else if (isDir) Collect(child, item.FullName, found, skipped);
                else found.Add((child, item.FullName));
            }
        }
        catch (DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped.Add(path); }
    }

    private static BackupCounts Count(BackupRoots roots, List<BackupFile> files)
    {
        int In(string unit, string extension) => files.Count(f => f.Path.StartsWith(unit + "/", StringComparison.Ordinal)
            && f.Path.IndexOf('/', unit.Length + 1) < 0 && f.Path.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
        var classes = new ClassBook(Path.Combine(roots.Resolve("data/classes"), "classes.json")).Classes;
        return new BackupCounts(classes.Count, classes.Sum(c => c.Students.Count), In("files/Đề thi", ExamPaper.FileExtension),
            In("data/quizzes", ".json"), In("data/assignments", ".json"));
    }

    // ───────────── Đọc và kiểm ─────────────

    /// <summary>Đọc manifest và kiểm mọi đường dẫn. File không dùng được thì ném <see cref="BackupException"/>.</summary>
    public static BackupManifest ReadManifest(string path) => Guard(() =>
    {
        using var zip = ZipFile.OpenRead(path);
        return ReadManifest(zip);
    });

    /// <summary>Đọc lại từng file trong bản sao lưu, đối chiếu dung lượng và SHA-256.</summary>
    public static BackupManifest Verify(string path, IProgress<BackupProgress>? progress = null, CancellationToken cancel = default) =>
        Read(path, _ => Stream.Null, "Đang kiểm tra file", _ => true, progress, cancel);

    /// <summary>Đọc và kiểm từng file, ghi ra luồng do <paramref name="open"/> mở. File sai thì ném <see cref="BackupException"/>.</summary>
    internal static BackupManifest Read(string path, Func<BackupFile, Stream> open, string stage, Func<BackupFile, bool> wanted,
        IProgress<BackupProgress>? progress, CancellationToken cancel) => Guard(() =>
    {
        using var zip = ZipFile.OpenRead(path);
        var manifest = ReadManifest(zip);
        for (int i = 0; i < manifest.Files.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var file = manifest.Files[i];
            if (!wanted(file)) continue;
            progress?.Report(new BackupProgress(stage, i, manifest.Files.Count));
            var entry = zip.GetEntry(file.Path) ?? throw Broken($"thiếu \"{file.Path}\"");
            using var from = entry.Open();
            using var to = open(file);
            var (size, hash) = CopyHashed(from, to, file.Size, cancel);
            if (size != file.Size || !string.Equals(hash, file.Sha256, StringComparison.OrdinalIgnoreCase)) throw Broken($"\"{file.Path}\" không khớp");
        }
        return manifest;
    });

    private static BackupManifest ReadManifest(ZipArchive zip)
    {
        var entry = zip.GetEntry(ManifestName) ?? throw new BackupException("Đây không phải file sao lưu của QLPM.");
        if (entry.Length > MaxManifestBytes) throw Broken("phần mô tả quá lớn");
        BackupManifest manifest;
        using (var stream = entry.Open())
            manifest = JsonSerializer.Deserialize<BackupManifest>(stream, RoomFiles.Json) ?? throw Broken("phần mô tả trống");
        if (manifest.Format < 1) throw new BackupException("Đây không phải file sao lưu của QLPM.");
        if (manifest.Format > Format || !Version.TryParse(manifest.AppVersion, out var version) || version > Version.Parse(QlpmPaths.ProductVersion))
            throw new BackupException($"File này do QLPM bản {manifest.AppVersion} tạo, mới hơn bản đang dùng ({QlpmPaths.ProductVersion}). Hãy cập nhật QLPM rồi thử lại.");
        if (manifest.Units is null || manifest.Files is null || manifest.Counts is null || manifest.Units.Any(u => u != SubmissionsUnit && !ReplacedUnits.Contains(u)))
            throw Broken("có mục lạ");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in manifest.Files)
        {
            if (file?.Path is null || file.Sha256 is null || file.Size < 0 || !IsSafePath(file.Path) || !seen.Add(file.Path)
                || !manifest.Units.Any(u => u == SettingsUnit ? file.Path == u : file.Path.StartsWith(u + "/", StringComparison.Ordinal)))
                throw Broken("có đường dẫn không hợp lệ");
        }
        return manifest;
    }

    private static readonly HashSet<string> DeviceNames = new(
        new[] { "CON", "PRN", "AUX", "NUL" }.Concat(Enumerable.Range(0, 10).SelectMany(i => new[] { "COM" + i, "LPT" + i })), StringComparer.OrdinalIgnoreCase);

    /// <summary>Đường dẫn chỉ gồm tên file, thư mục bình thường của Windows, không thoát ra ngoài được.</summary>
    internal static bool IsSafePath(string path) => path.Split('/').All(part =>
        part.Length > 0 && part[^1] is not ('.' or ' ') && !part.Any(c => c < 32 || "<>:\"|?*\\".Contains(c)) && !DeviceNames.Contains(part.Split('.')[0].TrimEnd()));

    /// <summary>Chép và tính SHA-256. Quá <paramref name="limit"/> thì dừng, để file giả không làm đầy ổ.</summary>
    private static (long Size, string Hash) CopyHashed(Stream from, Stream to, long limit, CancellationToken cancel)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            long size = 0;
            for (int read; (read = from.Read(buffer)) > 0;)
            {
                cancel.ThrowIfCancellationRequested();
                size += read;
                if (size > limit) break;
                sha.AppendData(buffer, 0, read);
                to.Write(buffer, 0, read);
            }
            return (size, Convert.ToHexString(sha.GetHashAndReset()));
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static BackupException Broken(string why) => new($"File sao lưu bị hỏng hoặc đã bị sửa ({why}).");

    private static T Guard<T>(Func<T> read)
    {
        try { return read(); }
        catch (InvalidDataException ex) { throw new BackupException("File sao lưu bị hỏng, hoặc không phải file sao lưu của QLPM.", ex); }
        catch (JsonException ex) { throw new BackupException("File sao lưu bị hỏng, hoặc không phải file sao lưu của QLPM.", ex); }
    }
}
