using System.Security.Cryptography;
using QLPM.Core.Admin;
using QLPM.Core.Classroom;

namespace QLPM.Core.Backup;

/// <summary>Lần khôi phục đang chờ (restore\pending.json).</summary>
public sealed record PendingRestore
{
    public const string Ready = "ready", Swapping = "swapping";

    public string State { get; init; } = Ready;
    public DateTimeOffset PreparedAt { get; init; }
    public DateTimeOffset BackupCreatedAt { get; init; }
    public IReadOnlyList<string> Units { get; init; } = [];
    /// <summary>Bản tự lưu dữ liệu cũ, có từ lúc chuyển sang <see cref="Swapping"/>.</summary>
    public string? SafetyFile { get; init; }
}

/// <param name="Error">Null là đã khôi phục xong.</param>
/// <param name="Unfinished">Dữ liệu đang nửa cũ nửa mới, chưa lùi lại được: không được mở Console, lần sau làm tiếp.</param>
/// <param name="SubmissionsKept">Bài nộp trùng tên khác nội dung: giữ bản đang có trên máy.</param>
/// <param name="SubmissionsFailed">Bài nộp không chép được.</param>
public sealed record RestoreOutcome(string? Error, bool Unfinished, DateTimeOffset BackupCreatedAt, string? SafetyFile,
    int SubmissionsAdded = 0, int SubmissionsKept = 0, int SubmissionsFailed = 0);

/// <summary>
/// Khôi phục hai bước (specs/003-sao-luu/data-model.md mục 3): <see cref="Prepare"/> chép và kiểm ra chỗ tạm khi Console đang chạy,
/// <see cref="Apply"/> đổi dữ liệu lúc Console mở lại, trước khi sổ nào được đọc.
/// </summary>
public sealed class RestoreJob(BackupRoots roots, TimeProvider? time = null)
{
    public static readonly TimeSpan ReadyFor = TimeSpan.FromMinutes(30);
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Test: gọi trước mỗi lần đổi tên, ném lỗi để giả mất điện hoặc file bị khóa.</summary>
    internal Action<string>? BeforeMove { get; set; }
    internal int MoveAttempts { get; set; } = 20;

    private string DataWork => Path.Combine(roots.DataDir, "restore");
    private string FilesWork => Path.Combine(roots.FilesDir, ".khoi-phuc");
    private string PendingPath => Path.Combine(DataWork, "pending.json");
    private string New(string path) => BackupRoots.Under(Path.Combine(DataWork, "new"), Path.Combine(FilesWork, "new"), path);
    private string Old(string path) => BackupRoots.Under(Path.Combine(DataWork, "old"), Path.Combine(FilesWork, "old"), path);

    public bool IsPending => File.Exists(PendingPath);

    /// <summary>Chép bản sao lưu ra chỗ tạm và kiểm từng file. Chưa đổi gì trong dữ liệu đang dùng. Lỗi thì dọn chỗ tạm rồi ném.</summary>
    public BackupManifest Prepare(string archive, IProgress<BackupProgress>? progress = null, CancellationToken cancel = default)
    {
        if (RoomFiles.Load<PendingRestore>(PendingPath) is { State: PendingRestore.Swapping })
            throw new BackupException("Lần khôi phục trước chưa xong. Hãy đóng rồi mở lại QLPM để làm tiếp.");
        Clean();
        try
        {
            var manifest = BackupArchive.ReadManifest(archive);
            CheckSpace(manifest);
            BackupArchive.Read(archive, file =>
            {
                string path = New(file.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                return new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            }, "Đang chuẩn bị", _ => true, progress, cancel);
            foreach (string unit in manifest.Units.Where(u => u != BackupArchive.SettingsUnit)) Directory.CreateDirectory(New(unit));
            RoomFiles.Save(PendingPath, new PendingRestore { PreparedAt = _time.GetUtcNow(), BackupCreatedAt = manifest.CreatedAt, Units = manifest.Units });
            return manifest;
        }
        catch
        {
            Clean();
            throw;
        }
    }

    /// <summary>Bỏ lần khôi phục vừa chuẩn bị (GV đổi ý, hoặc không đóng được phòng).</summary>
    public void Discard()
    {
        if (RoomFiles.Load<PendingRestore>(PendingPath) is not { State: PendingRestore.Swapping }) Clean();
    }

    /// <summary>Đủ chỗ cho bản mới và bản tự lưu. Hai thư mục gốc thường cùng ổ nên tính gộp.</summary>
    private void CheckSpace(BackupManifest manifest)
    {
        long current = BackupArchive.ReplacedUnits.Sum(u => SizeOf(roots.Resolve(u)));
        long need = manifest.Files.Sum(f => f.Size) + current + (50L << 20);
        foreach (string dir in new[] { roots.DataDir, roots.FilesDir })
        {
            try
            {
                Directory.CreateDirectory(dir);
                if (new DriveInfo(Path.GetFullPath(dir)).AvailableFreeSpace < need)
                    throw new BackupException($"Ổ đĩa chứa \"{dir}\" không đủ chỗ trống, cần khoảng {need >> 20} MB.");
            }
            catch (ArgumentException) { } // thư mục mạng: không hỏi được chỗ trống, hết chỗ thì bước chép sẽ báo
        }
        if (!manifest.HasSubmissions) return;
        string submissions = roots.AllSubmissionDirs[0];
        if (FolderCheck.TryWrite(submissions) is { } problem)
            throw new BackupException($"File này có bài nộp nhưng không ghi được vào thư mục bài nộp \"{submissions}\": {problem.Detail}. Hãy đổi thư mục bài nộp trong Cài đặt rồi thử lại.");
        long bytes = manifest.Files.Where(f => f.Path.StartsWith(BackupArchive.SubmissionsUnit + "/", StringComparison.Ordinal)).Sum(f => f.Size);
        if (!string.Equals(Path.GetPathRoot(submissions), Path.GetPathRoot(roots.FilesDir), StringComparison.OrdinalIgnoreCase)
            && FolderCheck.FreeSpace(submissions) is { } free && free < bytes + (50L << 20))
            throw new BackupException($"Ổ đĩa chứa \"{submissions}\" không đủ chỗ trống, cần khoảng {(bytes >> 20) + 50} MB.");
    }

    private static long SizeOf(string path) => File.Exists(path) ? new FileInfo(path).Length
        : Directory.Exists(path) ? new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0;

    /// <summary>Làm lần khôi phục đang chờ. Null là không có gì chờ.</summary>
    public RestoreOutcome? Apply(IProgress<BackupProgress>? progress = null)
    {
        if (!IsPending)
        {
            if (Directory.Exists(DataWork) || Directory.Exists(FilesWork)) Clean(); // chuẩn bị dở thì tắt
            return null;
        }
        var pending = RoomFiles.Load<PendingRestore>(PendingPath);
        if (pending is null || pending.Units.Any(u => u != BackupArchive.SubmissionsUnit && !BackupArchive.ReplacedUnits.Contains(u)))
            return new RestoreOutcome($"Không đọc được \"{PendingPath}\".", true, default, null);

        if (pending.State != PendingRestore.Swapping)
        {
            var now = _time.GetUtcNow();
            if (now - pending.PreparedAt > ReadyFor)
            {
                Clean();
                return new RestoreOutcome("Lần khôi phục đã chuẩn bị quá lâu mà chưa chạy nên bị bỏ. Hãy chọn lại file sao lưu.", false, pending.BackupCreatedAt, null);
            }
            try
            {
                string safety = Path.Combine(roots.BackupsDir, $"truoc-khi-khoi-phuc-{now.ToLocalTime():yyyyMMdd-HHmmss}{BackupArchive.Extension}");
                var saved = BackupArchive.Create(safety, roots, includeSubmissions: false, now, progress);
                if (saved.Skipped.Count > 0) throw new BackupException("Không đọc được " + string.Join(", ", saved.Skipped.Take(5)) + ".");
                pending = pending with { State = PendingRestore.Swapping, SafetyFile = safety };
                RoomFiles.Save(PendingPath, pending);
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                Clean();
                return new RestoreOutcome("Không tự lưu được dữ liệu hiện tại: " + ex.Message, false, pending.BackupCreatedAt, null);
            }
        }

        progress?.Report(new BackupProgress("Đang thay dữ liệu", 0, 0));
        var units = pending.Units.Where(u => u != BackupArchive.SubmissionsUnit).ToList();
        try
        {
            foreach (string unit in units) Swap(unit);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            try
            {
                foreach (string unit in units) Undo(unit);
                Clean();
                return new RestoreOutcome(ex.Message, false, pending.BackupCreatedAt, pending.SafetyFile);
            }
            catch (Exception undo) when (IsExpected(undo))
            {
                return new RestoreOutcome(undo.Message, true, pending.BackupCreatedAt, pending.SafetyFile);
            }
        }
        var (added, kept, failed) = pending.Units.Contains(BackupArchive.SubmissionsUnit) ? AddSubmissions(progress) : default;
        try { Clean(); }
        catch (Exception ex) when (IsExpected(ex)) { } // chạy lại cũng không đổi gì nữa: mọi mục đã xong
        return new RestoreOutcome(null, false, pending.BackupCreatedAt, pending.SafetyFile, added, kept, failed);
    }

    /// <summary>Bản mới không còn ở chỗ tạm nghĩa là mục này đã đổi xong, nên gọi lại không sao.</summary>
    private void Swap(string unit)
    {
        string current = roots.Resolve(unit), next = New(unit), old = Old(unit);
        if (!Exists(next)) return;
        if (Exists(current)) Move(current, old);
        Move(next, current);
    }

    private void Undo(string unit)
    {
        string current = roots.Resolve(unit), next = New(unit), old = Old(unit);
        if (!Exists(next)) Move(current, next);
        if (Exists(old)) Move(old, current);
    }

    /// <summary>Chỉ thêm bài nộp còn thiếu. Không ghi đè, không xóa.</summary>
    private (int Added, int Kept, int Failed) AddSubmissions(IProgress<BackupProgress>? progress)
    {
        string from = New(BackupArchive.SubmissionsUnit);
        var dirs = roots.AllSubmissionDirs;
        if (!Directory.Exists(from)) return default;
        int added = 0, kept = 0, failed = 0, done = 0;
        var files = Directory.GetFiles(from, "*", SearchOption.AllDirectories);
        foreach (string file in files)
        {
            progress?.Report(new BackupProgress("Đang thêm bài nộp", done++, files.Length));
            string relative = Path.GetRelativePath(from, file), target = Path.Combine(dirs[0], relative);
            try
            {
                // Bài có sẵn ở thư mục từng dùng hoặc nơi lưu tạm cũng là đang có trên máy
                var existing = dirs.Select(d => Path.Combine(d, relative)).Where(File.Exists).ToList();
                if (existing.Count > 0) { if (!existing.Any(e => BackupArchive.SameContent(file, e))) kept++; continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (string.Equals(Path.GetPathRoot(file), Path.GetPathRoot(target), StringComparison.OrdinalIgnoreCase)) File.Move(file, target);
                else
                {
                    // Sang ổ khác là chép: tắt máy giữa chừng thì lần chạy lại không được nhầm file dở là bài đang có
                    File.Copy(file, target + ".tmp", overwrite: true);
                    File.Move(target + ".tmp", target);
                }
                added++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed++; }
        }
        return (added, kept, failed);
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    /// <summary>Đổi tên, thử lại khoảng 5 giây: phần mềm diệt virus hay giữ file vừa ghi.</summary>
    private void Move(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                BeforeMove?.Invoke(from);
                if (Directory.Exists(from)) Directory.Move(from, to); else File.Move(from, to);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < MoveAttempts) { Thread.Sleep(250); }
        }
    }

    /// <summary>Xóa pending.json trước: từ đó phần còn lại chỉ là rác, lần mở sau dọn tiếp được.</summary>
    private void Clean()
    {
        if (File.Exists(PendingPath)) File.Delete(PendingPath);
        foreach (string dir in new[] { DataWork, FilesWork })
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static bool IsExpected(Exception ex) => ex is IOException or UnauthorizedAccessException or BackupException;
}
