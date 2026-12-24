namespace QLPM.Core;

/// <summary>
/// Đường dẫn dữ liệu chuẩn. Biến môi trường QLPM_DATA_DIR ghi đè mọi thư mục
/// (dùng khi dev/test để không đụng vào ProgramData/LocalAppData thật).
/// </summary>
public static class QlpmPaths
{
    public const string DefaultHelperPipeName = "QLPM.Helper.v1";
    public const string HelperServiceName = "QLPMHelper";

    private static string? Override => Environment.GetEnvironmentVariable("QLPM_DATA_DIR") is { Length: > 0 } d ? d : null;

    /// <summary>Dữ liệu cấp máy (student.json, log Helper). Mặc định %ProgramData%\QLPM.</summary>
    public static string MachineDataDir => Override ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "QLPM");

    /// <summary>Dữ liệu theo người dùng (khóa GV, audit Console, log Agent). Mặc định %LocalAppData%\QLPM.</summary>
    public static string UserDataDir => Override ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QLPM");

    public static string StudentConfigPath => Path.Combine(MachineDataDir, "student.json");

    /// <summary>
    /// Thư mục tệp của lớp học: bài được giao, tệp GV gửi (máy HS) và bài nộp (máy GV). Mặc định &lt;ổ hệ thống&gt;\QLPM.
    /// Không dùng Documents/Desktop: hai thư mục này hay bị OneDrive chuyển hướng và được Controlled Folder Access
    /// (Windows Security) bảo vệ, khi đó Agent bị chặn ghi mà HS (tài khoản thường) không bấm "Cho phép" được.
    /// Trình cài tạo sẵn thư mục này (Users được ghi) và lối tắt trên Desktop.
    /// </summary>
    public static string ClassFilesDir => Override is { } dev ? Path.Combine(dev, "files") : Path.Combine(
        Path.GetPathRoot(Environment.SystemDirectory) is { Length: > 0 } root ? root : @"C:\", "QLPM");

    /// <summary>Máy HS: bài GV giao, mỗi bài một thư mục con.</summary>
    public static string AssignmentsDir => Path.Combine(ClassFilesDir, "Bài tập");

    /// <summary>Máy HS: tệp GV gửi (nút Gửi tệp).</summary>
    public static string TeacherFilesDir => Path.Combine(ClassFilesDir, "Tệp từ giáo viên");

    /// <summary>Máy GV: bài HS nộp.</summary>
    public static string SubmissionsDir => Path.Combine(ClassFilesDir, "Bài nộp");

    /// <summary>Máy GV: kho bài mẫu của trang Giao bài.</summary>
    public static string TemplatesDir => Path.Combine(ClassFilesDir, "Bài mẫu");

    /// <summary>Máy GV: bài giảng HTML do trợ lý AI tạo.</summary>
    public static string AiLessonsDir => Path.Combine(ClassFilesDir, "Bài giảng AI");

    /// <summary>
    /// Đường dẫn có nằm trong thư mục mà Controlled Folder Access bảo vệ mặc định (Documents, Desktop, Pictures,
    /// Videos, Music, Favorites, kể cả bản Public) hoặc thư mục OneDrive hay không. Ghi vào đó có thể bị Windows chặn.
    /// </summary>
    public static bool IsInProtectedFolder(string path)
    {
        string full = Path.GetFullPath(path);
        foreach (string folder in ProtectedFolders())
            if (IsUnder(full, folder)) return true;
        return false;
    }

    private static IEnumerable<string> ProtectedFolders()
    {
        Environment.SpecialFolder[] special =
        [
            Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.CommonDocuments,
            Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.CommonDesktopDirectory,
            Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.CommonPictures,
            Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.CommonVideos,
            Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.CommonMusic,
            Environment.SpecialFolder.Favorites,
        ];
        foreach (var f in special)
            if (Environment.GetFolderPath(f) is { Length: > 0 } p) yield return p;
        foreach (string v in new[] { "OneDrive", "OneDriveCommercial", "OneDriveConsumer" })
            if (Environment.GetEnvironmentVariable(v) is { Length: > 0 } p) yield return p;
    }

    private static bool IsUnder(string path, string folder)
    {
        string f = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return path.Equals(f, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(f + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    public static string HelperPipeName =>
        Environment.GetEnvironmentVariable("QLPM_HELPER_PIPE") is { Length: > 0 } p ? p : DefaultHelperPipeName;

    public static string ProductVersion =>
        typeof(QlpmPaths).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
}
