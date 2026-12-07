using System.IO;
using System.Windows.Media.Imaging;

namespace QLPM.Console.Common;

internal static class ImageDecode
{
    /// <summary>Giải mã JPEG base64 thành ảnh đã đóng băng (dùng được chéo luồng). Null nếu ảnh hỏng.</summary>
    public static BitmapImage? TryJpeg(string? base64)
    {
        if (string.IsNullOrEmpty(base64)) return null;
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = new MemoryStream(Convert.FromBase64String(base64));
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException or IOException)
        {
            return null;
        }
    }
}
