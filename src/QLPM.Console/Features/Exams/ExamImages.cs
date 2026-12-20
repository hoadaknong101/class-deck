using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QLPM.Core.Classroom;

namespace QLPM.Console.Features.Exams;

/// <summary>Ảnh của câu hỏi: đọc thành ảnh hiển thị, chuẩn hóa ảnh dán/chọn về PNG/JPEG không quá 2 MB.</summary>
public static class ExamImages
{
    /// <summary>Ảnh hiển thị từ byte (null nếu hỏng).</summary>
    public static BitmapSource? ToSource(byte[]? bytes, int decodeWidth = 0)
    {
        if (bytes is not { Length: > 0 }) return null;
        try
        {
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            if (decodeWidth > 0) img.DecodePixelWidth = decodeWidth;
            img.StreamSource = new MemoryStream(bytes);
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or IOException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Ảnh từ bộ nhớ tạm / tệp → byte lưu trong đề: giữ nguyên nếu là PNG/JPEG/GIF/BMP ≤ 2 MB; lớn hơn thì thu nhỏ (cạnh dài ≤ 1600 px)
    /// và lưu JPEG. Null nếu không đọc được ảnh.
    /// </summary>
    public static byte[]? Normalize(byte[] bytes)
    {
        if (bytes.Length <= ExamText.MaxImageBytes && ExamText.IsImage(bytes) && ToSource(bytes) is not null) return bytes;
        var source = ToSource(bytes);
        return source is null ? null : Encode(source);
    }

    public static byte[]? Encode(BitmapSource source)
    {
        try
        {
            // PNG trước (ảnh chụp màn hình thường nhỏ, nét); lớn quá thì thu nhỏ + JPEG
            byte[] png = Save(new PngBitmapEncoder(), source);
            if (png.Length <= ExamText.MaxImageBytes) return png;
            double scale = Math.Min(1, 1600.0 / Math.Max(source.PixelWidth, source.PixelHeight));
            BitmapSource scaled = scale < 1 ? new TransformedBitmap(source, new ScaleTransform(scale, scale)) : source;
            foreach (int quality in new[] { 90, 80, 65, 50 })
            {
                byte[] jpg = Save(new JpegBitmapEncoder { QualityLevel = quality }, ToOpaque(scaled));
                if (jpg.Length <= ExamText.MaxImageBytes) return jpg;
            }
            return null;
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or ArgumentException or IOException)
        {
            return null;
        }
    }

    private static byte[] Save(BitmapEncoder encoder, BitmapSource source)
    {
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    /// <summary>JPEG không có kênh trong suốt: vẽ lên nền trắng.</summary>
    private static BitmapSource ToOpaque(BitmapSource source)
    {
        var visual = new DrawingVisual();
        using (var ctx = visual.RenderOpen())
        {
            var rect = new System.Windows.Rect(0, 0, source.PixelWidth, source.PixelHeight);
            ctx.DrawRectangle(Brushes.White, null, rect);
            ctx.DrawImage(source, rect);
        }
        var bmp = new RenderTargetBitmap(source.PixelWidth, source.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        return bmp;
    }

    public static string SizeText(int bytes) => bytes >= 1024 * 1024 ? $"{bytes / 1024.0 / 1024:0.0} MB" : $"{Math.Max(1, bytes / 1024)} KB";
}
