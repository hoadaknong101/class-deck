using System.Diagnostics.CodeAnalysis;

namespace QLPM.Core.Classroom;

/// <param name="Detail">Vì sao, bằng chữ cho GV (vd. "ổ đĩa đầy"). Rỗng khi mã đã nói đủ.</param>
public sealed record FolderProblem(string Code, string Detail = "");

/// <summary>Kiểm thư mục lưu bài nộp (specs/005-thu-muc-bai-nop, FR-008 và FR-020 đến FR-022).</summary>
public static class FolderCheck
{
    public const string NotAbsolute = "not-absolute", TooLong = "too-long", SystemFolder = "system-folder", Nested = "nested",
        CannotCreate = "cannot-create", CannotWrite = "cannot-write";
    public const string PersonalFolder = "personal-folder", Removable = "removable", Network = "network", LowSpace = "low-space";

    /// <summary>Chừa chỗ cho lớp, tên bài, máy, tên học sinh và tên file: Explorer và Word không mở được đường dẫn quá 260 ký tự.</summary>
    public const int MaxLength = 100;
    public const long LowSpaceBytes = 2L << 30;
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>Bỏ khoảng trắng, dấu \ cuối. Gốc một ổ thì thêm QLPM\Bài nộp. Đường dẫn không đầy đủ thì trả nguyên chữ đã nhập.</summary>
    public static string Normalize(string? path)
    {
        string text = (path ?? "").Trim().Trim('"').Trim();
        if (!IsFull(text)) return text;
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(text));
        return string.Equals(full, Path.GetPathRoot(full), StringComparison.OrdinalIgnoreCase) ? Path.Combine(full, "QLPM", "Bài nộp") : full;
    }

    private static bool IsFull([NotNullWhen(true)] string? path) =>
        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\?\", StringComparison.Ordinal)
        && !path.StartsWith(@"\\.\", StringComparison.Ordinal) && !path.Contains('\0');

    /// <summary>
    /// Mã từ chối dựa trên vị trí, chưa ghi gì. <paramref name="others"/>: các nơi khác đang chứa bài nộp; lồng vào nhau thì chuyển bài và sao lưu
    /// sẽ gặp cùng một file hai lần.
    /// </summary>
    public static string? Refuse(string path, IEnumerable<string>? others = null, IEnumerable<string>? forbidden = null)
    {
        if (!IsFull(path)) return NotAbsolute;
        string full;
        try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return NotAbsolute; }
        if (full.Length > MaxLength) return TooLong;
        string real = ResolveLinks(full);
        foreach (string place in new[] { full, real }.Distinct())
        {
            if (string.Equals(place, Path.TrimEndingDirectorySeparator(Path.GetFullPath(QlpmPaths.SubmissionsDir)), StringComparison.OrdinalIgnoreCase)) continue;
            if ((forbidden ?? SystemFolders()).Any(f => IsUnder(place, f))) return SystemFolder;
        }
        foreach (string other in others ?? [])
            if (!Same(full, other) && (IsUnder(full, other) || IsUnder(other, full))) return Nested;
        return null;
    }

    /// <summary>Mã cảnh báo, GV vẫn chọn được.</summary>
    public static IReadOnlyList<string> Warnings(string path)
    {
        var list = new List<string>();
        if (QlpmPaths.IsInProtectedFolder(path)) list.Add(PersonalFolder);
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) { list.Add(Network); return list; }
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!);
            if (drive.DriveType == DriveType.Removable) list.Add(Removable);
            if (drive.DriveType == DriveType.Network) list.Add(Network);
            if (drive.AvailableFreeSpace < LowSpaceBytes) list.Add(LowSpace);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        return list;
    }

    public static long? FreeSpace(string path)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// <summary>Tạo thư mục rồi ghi, đọc lại, đổi tên, xóa một file thử. Lỗi thì gỡ những thư mục vừa tạo.</summary>
    public static FolderProblem? TryWrite(string path)
    {
        var made = new List<string>();
        for (string? p = path; p is not null && !Directory.Exists(p); p = Path.GetDirectoryName(p)) made.Add(p);
        try { Directory.CreateDirectory(path); }
        catch (Exception ex) when (IsWriteError(ex))
        {
            RemoveEmpty(made);
            return new FolderProblem(CannotCreate, Explain(ex));
        }
        string probe = Path.Combine(path, $"~ghi-thu-{Guid.NewGuid():N}.tmp"), renamed = probe + "2";
        try
        {
            byte[] data = Guid.NewGuid().ToByteArray();
            File.WriteAllBytes(probe, data);
            if (!File.ReadAllBytes(probe).AsSpan().SequenceEqual(data)) throw new IOException("đọc lại không khớp");
            File.Move(probe, renamed);
            File.Delete(renamed);
            return null;
        }
        catch (Exception ex) when (IsWriteError(ex))
        {
            foreach (string f in new[] { probe, renamed })
                try { File.Delete(f); } catch (Exception e) when (IsWriteError(e)) { }
            RemoveEmpty(made);
            return new FolderProblem(CannotWrite, Explain(ex));
        }
    }

    /// <summary>Ổ mạng mất kết nối có thể treo rất lâu: chạy ở luồng nền và chỉ chờ <see cref="Timeout"/>.</summary>
    public static async Task<FolderProblem?> TryWriteAsync(string path, TimeSpan? timeout = null, Func<string, FolderProblem?>? probe = null)
    {
        var work = Task.Run(() => (probe ?? TryWrite)(path));
        try { return await work.WaitAsync(timeout ?? Timeout).ConfigureAwait(false); }
        catch (TimeoutException) { return new FolderProblem(CannotWrite, "ổ đĩa không trả lời"); }
    }

    public static bool IsWriteError(Exception ex) => ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException;

    /// <summary>Lý do ghi lỗi, bằng chữ cho GV.</summary>
    public static string Explain(Exception ex) => ex switch
    {
        // Controlled Folder Access chặn thì Windows có khi trả "không tìm thấy file" cho chính file đang tạo
        UnauthorizedAccessException or System.Security.SecurityException or FileNotFoundException => "Windows hoặc phần mềm diệt virus không cho ghi",
        DirectoryNotFoundException or DriveNotFoundException => "không tìm thấy ổ đĩa hoặc thư mục",
        IOException when (ex.HResult & 0xFFFF) is 0x70 or 0x27 => "ổ đĩa đầy",
        PathTooLongException => "đường dẫn quá dài",
        IOException when (ex.HResult & 0xFFFF) is 0x35 or 0x40 or 0x43 or 0x15 => "mất kết nối với ổ đĩa",
        _ => "lỗi đọc, ghi ổ đĩa",
    };

    /// <summary>Chữ cho GV (specs/005-thu-muc-bai-nop/contracts/giao-dien.md mục 1).</summary>
    public static string Text(FolderProblem problem, string path) => problem.Code switch
    {
        NotAbsolute => @"Đường dẫn không hợp lệ. Hãy chọn một thư mục trên máy, ví dụ D:\QLPM\Bài nộp.",
        TooLong => $"Đường dẫn dài quá {MaxLength} ký tự. Hãy chọn thư mục gần gốc ổ hơn.",
        SystemFolder => "Đây là thư mục của Windows hoặc của phần mềm. Hãy chọn thư mục khác.",
        Nested => "Thư mục này nằm trong, hoặc chứa, một thư mục bài nộp khác. Hãy chọn thư mục tách riêng.",
        CannotCreate => $"Không tạo được thư mục \"{path}\": {problem.Detail}. Hãy chọn ổ hoặc thư mục khác.",
        CannotWrite => $"Không ghi được vào \"{path}\": {problem.Detail}. Hãy chọn thư mục khác.",
        PersonalFolder => @"Windows hay chặn ghi vào Documents, Desktop và OneDrive. Nên chọn thư mục khác, ví dụ D:\QLPM\Bài nộp.",
        Removable => "Đây là ổ tháo được. Rút ra giữa giờ thì bài mới được lưu tạm trên máy này.",
        Network => "Đây là ổ mạng. Mất mạng thì bài mới được lưu tạm trên máy này. Người khác mở được ổ này sẽ thấy tên và bài của học sinh.",
        LowSpace => $"Ổ này chỉ còn {Gb(FreeSpace(path) ?? 0)} trống.",
        _ => problem.Code,
    };

    public static string Gb(long bytes) => (bytes / (double)(1L << 30)).ToString(bytes >= 10L << 30 ? "0" : "0.#", System.Globalization.CultureInfo.GetCultureInfo("vi-VN")) + " GB";

    public static bool Same(string a, string b) => string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    /// <summary><paramref name="path"/> là chính <paramref name="folder"/> hoặc nằm trong nó.</summary>
    public static bool IsUnder(string path, string folder)
    {
        string f = Path.TrimEndingDirectorySeparator(folder);
        return Same(path, f) || path.StartsWith(Path.EndsInDirectorySeparator(f) ? f : f + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> SystemFolders()
    {
        Environment.SpecialFolder[] special =
        [
            Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
        ];
        return special.Select(Environment.GetFolderPath).Append(QlpmPaths.ClassFilesDir).Append(QlpmPaths.UserDataDir).Append(QlpmPaths.MachineDataDir)
            .Where(p => p.Length > 0).Select(Path.GetFullPath);
    }

    /// <summary>Đường dẫn thật khi có thư mục cha là liên kết (junction, symlink).</summary>
    private static string ResolveLinks(string full)
    {
        string root = Path.GetPathRoot(full)!, current = root;
        // Liên kết nằm trên ổ mạng không trỏ vào ổ của máy này được, còn hỏi máy chủ đang tắt thì treo hàng chục giây
        if (root.StartsWith(@"\\", StringComparison.Ordinal)) return full;
        try { if (new DriveInfo(root).DriveType == DriveType.Network) return full; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        foreach (string part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            try
            {
                if (Directory.Exists(current) && new DirectoryInfo(current).ResolveLinkTarget(returnFinalTarget: true) is { } target) current = target.FullName;
            }
            catch (Exception ex) when (IsWriteError(ex)) { }
        }
        return Path.TrimEndingDirectorySeparator(current);
    }

    private static void RemoveEmpty(List<string> folders)
    {
        foreach (string f in folders) // trong ra ngoài
            try { if (Directory.Exists(f)) Directory.Delete(f); } catch (Exception ex) when (IsWriteError(ex)) { return; }
    }
}
