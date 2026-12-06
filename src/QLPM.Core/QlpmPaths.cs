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

    public static string HelperPipeName =>
        Environment.GetEnvironmentVariable("QLPM_HELPER_PIPE") is { Length: > 0 } p ? p : DefaultHelperPipeName;

    public static string ProductVersion =>
        typeof(QlpmPaths).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
}
