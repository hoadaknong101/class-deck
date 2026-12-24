using System.IO;
using System.Windows;
using Microsoft.Win32;
using QLPM.Core.Ai;

namespace QLPM.Console.Features.Ai;

/// <summary>Chọn tệp gửi kèm cho AI (dùng chung cho chat và tạo bài giảng).</summary>
internal static class AttachmentPicker
{
    public const long MaxFileBytes = 20_000_000;

    public const string Filter =
        "Tài liệu và ảnh|*.pdf;*.docx;*.pptx;*.xlsx;*.doc;*.xls;*.txt;*.md;*.csv;*.html;*.htm;*.json;*.xml;*.png;*.jpg;*.jpeg;*.gif;*.webp|Mọi file|*.*";

    /// <summary>Hộp thoại chọn tệp; tệp lỗi/quá lớn được báo trong <paramref name="errors"/>.</summary>
    public static List<AiAttachment> Pick(Window? owner, out List<string> errors)
    {
        errors = [];
        var dialog = new OpenFileDialog { Filter = Filter, Multiselect = true };
        if (dialog.ShowDialog(owner) != true) return [];
        var list = new List<AiAttachment>();
        foreach (string path in dialog.FileNames)
        {
            try
            {
                var info = new FileInfo(path);
                if (info.Length > MaxFileBytes) { errors.Add($"{info.Name}: lớn hơn 20 MB."); continue; }
                list.Add(new AiAttachment(info.Name, File.ReadAllBytes(path)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors.Add($"{Path.GetFileName(path)}: {ex.Message}"); }
        }
        return list;
    }
}
