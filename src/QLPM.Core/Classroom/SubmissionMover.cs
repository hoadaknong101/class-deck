using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace QLPM.Core.Classroom;

public sealed record MoveProgress(int Done, int Total);

/// <param name="Moved">Số file đã sang thư mục mới.</param>
/// <param name="Conflicts">Để nguyên vì thư mục mới có bản trùng tên khác nội dung.</param>
/// <param name="Failed">Để nguyên vì không đọc hoặc không xóa được (đang mở trong Word…).</param>
/// <param name="Cancelled">GV bấm Hủy: phần đã chuyển nằm ở thư mục mới, phần còn lại ở chỗ cũ.</param>
public sealed record MoveResult(int Moved, IReadOnlyList<string> Conflicts, IReadOnlyList<string> Failed, bool Cancelled);

/// <summary>
/// Chép file bài nộp vào chỗ mới và chuyển bài giữa các thư mục (specs/005-thu-muc-bai-nop, FR-033, FR-037, FR-044, FR-045).
/// Một lần nộp được chuyển trọn: chép sang tên tạm, đối chiếu SHA-256, đổi tên, rồi mới xóa bản cũ. Dừng ở đâu cũng còn đủ file
/// ở ít nhất một nơi, và chạy lại thì làm tiếp.
/// </summary>
public static partial class SubmissionMover
{
    /// <summary>Thư mục đang chép dở. Không phải một lần nộp.</summary>
    public const string PartPrefix = "~dang-nhan-";
    /// <summary>Bản cũ đã có đủ ở chỗ mới, đang xóa.</summary>
    public const string MovedPrefix = "~da-chuyen-";

    // "PC01 - Nguyễn Văn An - 20261228-093000" hoặc thêm "-1a2b3c4d"
    [GeneratedRegex(@" - \d{8}-\d{6}(-[0-9A-Za-z]{8})?$")]
    private static partial Regex SubmissionName();

    public static bool IsWorkFolder(string name) =>
        name.StartsWith(PartPrefix, StringComparison.OrdinalIgnoreCase) || name.StartsWith(MovedPrefix, StringComparison.OrdinalIgnoreCase);

    // ───────────── Chép ─────────────

    /// <summary>Chép và đẩy hẳn xuống đĩa: mất điện ngay sau khi trả mã kiểm tra thì file vẫn còn nội dung. Trả SHA-256 của bản gốc.</summary>
    internal static string Copy(string from, string to, CancellationToken cancel = default)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using (var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var target = new FileStream(to, FileMode.CreateNew, FileAccess.Write))
        {
            byte[] buffer = new byte[128 * 1024];
            for (int read; (read = source.Read(buffer)) > 0;)
            {
                cancel.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, read);
                target.Write(buffer, 0, read);
            }
            target.Flush(flushToDisk: true);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void CopyVerified(string from, string to, CancellationToken cancel)
    {
        if (Copy(from, to, cancel) != Hash(to)) throw new IOException($"Chép \"{Path.GetFileName(from)}\" không khớp nội dung.");
        File.SetLastWriteTimeUtc(to, File.GetLastWriteTimeUtc(from));
    }

    private static string Hash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    /// <summary>Đổi tên thư mục, thử lại khoảng một giây: phần mềm diệt virus hay giữ file vừa ghi.</summary>
    internal static void MoveFolder(string from, string to)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { Directory.Move(from, to); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 6 && Directory.Exists(from) && !Directory.Exists(to)) { Thread.Sleep(200); }
        }
    }

    internal static void TryDeleteFolder(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (Exception ex) when (FolderCheck.IsWriteError(ex)) { }
    }

    // ───────────── Liệt kê ─────────────

    private sealed record Unit(string Path, string Relative, bool IsFolder, IReadOnlyList<string> Files);

    /// <summary>Mỗi lần nộp là một mục. File GV để ngoài các thư mục lần nộp thì mỗi file một mục.</summary>
    private static List<Unit> Units(string root, List<string>? unreadable = null)
    {
        var units = new List<Unit>();
        void Walk(string dir)
        {
            try
            {
                foreach (var item in new DirectoryInfo(dir).EnumerateFileSystemInfos().OrderBy(i => i.Name, StringComparer.Ordinal))
                {
                    string relative = Path.GetRelativePath(root, item.FullName);
                    if (item.LinkTarget is not null) unreadable?.Add(item.FullName);
                    else if (item is not DirectoryInfo) units.Add(new Unit(item.FullName, relative, false, [item.FullName]));
                    else if (IsWorkFolder(item.Name)) continue;
                    else if (SubmissionName().IsMatch(item.Name))
                        units.Add(new Unit(item.FullName, relative, true, Directory.GetFiles(item.FullName, "*", SearchOption.AllDirectories)));
                    else Walk(item.FullName);
                }
            }
            catch (DirectoryNotFoundException) { }
            catch (Exception ex) when (FolderCheck.IsWriteError(ex)) { unreadable?.Add(dir); }
        }
        if (Directory.Exists(root)) Walk(root);
        return units;
    }

    public static int CountSubmissions(string root) => Units(root).Count(u => u.IsFolder);

    public static bool HasFiles(string root) => Units(root).Count > 0;

    /// <summary>Số file và dung lượng sẽ chuyển.</summary>
    public static (int Files, long Bytes) Measure(IEnumerable<string> roots)
    {
        int files = 0;
        long bytes = 0;
        foreach (string file in roots.SelectMany(r => Units(r)).SelectMany(u => u.Files))
        {
            files++;
            try { bytes += new FileInfo(file).Length; } catch (Exception ex) when (FolderCheck.IsWriteError(ex)) { }
        }
        return (files, bytes);
    }

    // ───────────── Chuyển ─────────────

    /// <param name="step">Test: gọi trước mỗi bước đổi đĩa, ném lỗi để giả mất điện.</param>
    public static MoveResult Move(IReadOnlyList<string> from, string to, IProgress<MoveProgress>? progress = null, CancellationToken cancel = default, Action<string>? step = null)
    {
        List<string> conflicts = [], failed = [];
        int moved = 0, done = 0;
        var work = from.Where(r => !FolderCheck.Same(r, to)).SelectMany(r => Units(r, failed)).ToList();
        int total = work.Sum(u => u.Files.Count);
        try
        {
            foreach (var unit in work)
            {
                cancel.ThrowIfCancellationRequested();
                progress?.Report(new MoveProgress(done, total));
                try
                {
                    string target = Path.Combine(to, unit.Relative);
                    if (unit.IsFolder ? MoveOne(unit, target, to, cancel, step) : MoveLoose(unit.Path, target, cancel, step)) moved += unit.Files.Count;
                    else conflicts.Add(unit.Path);
                }
                catch (Exception ex) when (FolderCheck.IsWriteError(ex))
                {
                    if ((ex.HResult & 0xFFFF) is 0x70 or 0x27) throw; // ổ đích đầy: các bài sau cũng sẽ lỗi
                    failed.Add(unit.Path);
                }
                done += unit.Files.Count;
            }
            foreach (string root in from.Where(r => !FolderCheck.Same(r, to))) RemoveEmptyFolders(root);
            return new MoveResult(moved, conflicts, failed, false);
        }
        catch (OperationCanceledException) { return new MoveResult(moved, conflicts, failed, true); }
    }

    /// <returns>false khi chỗ mới có thư mục cùng tên khác nội dung.</returns>
    private static bool MoveOne(Unit unit, string target, string root, CancellationToken cancel, Action<string>? step)
    {
        bool copied = false;
        if (Directory.Exists(target))
        {
            if (!SameTree(unit.Path, target)) return false;
        }
        else
        {
            string part = Path.Combine(root, PartPrefix + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(part);
                foreach (string dir in Directory.GetDirectories(unit.Path, "*", SearchOption.AllDirectories))
                    Directory.CreateDirectory(Path.Combine(part, Path.GetRelativePath(unit.Path, dir)));
                foreach (string file in unit.Files)
                {
                    step?.Invoke("copy");
                    CopyVerified(file, Path.Combine(part, Path.GetRelativePath(unit.Path, file)), cancel);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                step?.Invoke("rename");
                MoveFolder(part, target);
                copied = true;
            }
            catch (Exception ex) when (FolderCheck.IsWriteError(ex) || ex is OperationCanceledException)
            {
                TryDeleteFolder(part);
                throw;
            }
        }
        // Đổi tên bản cũ trước khi xóa: có file đang mở thì Windows không cho đổi, khi đó còn nguyên cả thư mục thay vì mất một nửa
        string aside = Path.Combine(Path.GetDirectoryName(unit.Path)!, MovedPrefix + Guid.NewGuid().ToString("N"));
        try
        {
            step?.Invoke("aside");
            MoveFolder(unit.Path, aside);
        }
        catch (Exception ex) when (FolderCheck.IsWriteError(ex))
        {
            if (copied) TryDeleteFolder(target); // giữ một bản duy nhất ở chỗ cũ
            throw;
        }
        step?.Invoke("delete");
        TryDeleteFolder(aside);
        return true;
    }

    private static bool MoveLoose(string file, string target, CancellationToken cancel, Action<string>? step)
    {
        bool copied = false;
        if (File.Exists(target))
        {
            if (Hash(file) != Hash(target)) return false;
        }
        else
        {
            string part = target + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            try
            {
                step?.Invoke("copy");
                CopyVerified(file, part, cancel);
                step?.Invoke("rename");
                File.Move(part, target);
                copied = true;
            }
            catch (Exception ex) when (FolderCheck.IsWriteError(ex) || ex is OperationCanceledException)
            {
                try { File.Delete(part); } catch (Exception e) when (FolderCheck.IsWriteError(e)) { }
                throw;
            }
        }
        try
        {
            step?.Invoke("delete");
            File.Delete(file);
        }
        catch (Exception ex) when (FolderCheck.IsWriteError(ex))
        {
            if (copied) File.Delete(target);
            throw;
        }
        return true;
    }

    private static bool SameTree(string a, string b)
    {
        static Dictionary<string, string> Files(string root) =>
            Directory.GetFiles(root, "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(root, f), StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> x = Files(a), y = Files(b);
        return x.Count == y.Count && x.All(f => y.TryGetValue(f.Key, out string? other) && new FileInfo(f.Value).Length == new FileInfo(other).Length && Hash(f.Value) == Hash(other));
    }

    /// <summary>Xóa thư mục rỗng bên trong, giữ thư mục gốc. Phần "đã chuyển" còn sót từ lần trước cũng được dọn.</summary>
    private static void RemoveEmptyFolders(string root)
    {
        if (!Directory.Exists(root)) return;
        try
        {
            foreach (string dir in Directory.GetDirectories(root, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
            {
                if (!Directory.Exists(dir) || new DirectoryInfo(dir).LinkTarget is not null) continue;
                if (Path.GetFileName(dir).StartsWith(MovedPrefix, StringComparison.OrdinalIgnoreCase)) TryDeleteFolder(dir);
                else if (!SubmissionName().IsMatch(Path.GetFileName(dir)) && !Path.GetFileName(dir).StartsWith(PartPrefix, StringComparison.OrdinalIgnoreCase)
                         && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
            }
        }
        catch (Exception ex) when (FolderCheck.IsWriteError(ex)) { }
    }
}
