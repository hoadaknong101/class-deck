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
        "assignment-closed" or "unknown-assignment" => "giáo viên không còn nhận bài này.",
        "hash-mismatch" => "file bị lỗi khi gửi, thử lại.",
        "no-file" => "không tìm thấy file (đã bị xóa hoặc đổi tên?).",
        "file-locked" => "không đọc được file. Hãy lưu và đóng file (Word, Excel…) rồi nộp lại.",
        "empty-folder" => "chưa có file nào trong thư mục bài.",
        "no-folder" => "không còn thư mục bài.",
        "io-error" => "không đọc/ghi được file bài làm, thử lại.",
        "not-approved" => "máy này chưa được giáo viên duyệt vào lớp.",
        "bad-student-name" or "bad-submitters" => "họ tên không hợp lệ (tối đa 80 ký tự).",
        "too-many-transfers" or "file-incomplete" => "file bị lỗi khi gửi, thử lại.",
        _ => error ?? "lỗi không rõ.",
    };
}
