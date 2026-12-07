using System.Diagnostics;

namespace QLPM.Agent;

internal static class FolderOpener
{
    public static void Open(string folder)
    {
        if (folder == QLPM.Core.QlpmPaths.ClassFilesDir)
        {
            try { Directory.CreateDirectory(folder); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        if (Directory.Exists(folder)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }
}

internal static class SubmitErrors
{
    public static string Text(string? error, int maxMb) => error switch
    {
        "too-large" => $"tổng dung lượng vượt {maxMb} MB.",
        "too-many-files" => "quá 20 file, hãy nén lại thành một file .zip.",
        "bad-file-name" => "tên file không hợp lệ hoặc trùng nhau.",
        "offline" => "mất kết nối với máy giáo viên.",
        "no-ack" => "máy giáo viên không trả lời, thử lại.",
        "unknown-assignment" => "giáo viên không còn nhận bài này.",
        "hash-mismatch" or "file-incomplete" => "file bị lỗi khi gửi, thử lại.",
        "no-file" => "không đọc được file (file đang mở trong chương trình khác?).",
        _ => error ?? "lỗi không rõ.",
    };
}
