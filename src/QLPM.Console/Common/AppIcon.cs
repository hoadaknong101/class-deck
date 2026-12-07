using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace QLPM.Console.Common;

/// <summary>
/// Logo QLPM (assets\branding\qlpm.ico, nhúng làm Resource). File .ico có nhiều khung (16…256 px, khung 16 vẽ riêng):
/// chọn khung khớp cỡ hiển thị theo DPI thay vì để WPF thu nhỏ khung lớn.
/// </summary>
internal static class AppIcon
{
    public static readonly Uri Uri = new("pack://application:,,,/Assets/qlpm.ico");

    /// <summary>Khung nhỏ nhất không nhỏ hơn <paramref name="dips"/> × hệ số DPI (khung lớn nhất nếu không có).</summary>
    public static BitmapSource Frame(double dips, DpiScale dpi)
    {
        int want = (int)Math.Ceiling(dips * dpi.DpiScaleX);
        var frames = BitmapDecoder.Create(Uri, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames;
        return frames.Where(f => f.PixelWidth >= want).OrderBy(f => f.PixelWidth).FirstOrDefault()
            ?? frames.OrderBy(f => f.PixelWidth).Last();
    }
}
