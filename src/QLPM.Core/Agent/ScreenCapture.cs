using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO.Hashing;
using System.Runtime.InteropServices;

namespace QLPM.Core.Agent;

/// <summary>Một khung hình đã thu nhỏ, chưa nén.</summary>
public interface IScreenFrame : IDisposable
{
    int Width { get; }
    int Height { get; }
    /// <summary>Hash nội dung điểm ảnh, để bỏ qua khung không đổi.</summary>
    ulong ContentHash { get; }
    byte[] EncodeJpeg(int quality);
}

public interface IScreenCapturer
{
    /// <summary>Chụp toàn màn hình và thu nhỏ về rộng tối đa <paramref name="maxWidth"/>. Null nếu không chụp được (màn hình khóa…).</summary>
    IScreenFrame? Capture(int maxWidth);
}

/// <summary>
/// Chụp bằng GDI (BitBlt) trong phiên người dùng. Không thấy secure desktop (UAC, màn hình khóa):
/// khi đó trả về null. DXGI/Windows.Graphics.Capture để dành cho stream điều khiển (M2).
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class GdiScreenCapturer : IScreenCapturer
{
    public IScreenFrame? Capture(int maxWidth)
    {
        int left = GetSystemMetrics(SM_XVIRTUALSCREEN), top = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int width = GetSystemMetrics(SM_CXVIRTUALSCREEN), height = GetSystemMetrics(SM_CYVIRTUALSCREEN);
        if (width <= 0 || height <= 0) return null;

        try
        {
            using var full = new Bitmap(width, height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(full))
                g.CopyFromScreen(left, top, 0, 0, new Size(width, height), CopyPixelOperation.SourceCopy);

            double scale = Math.Min(1.0, (double)maxWidth / width);
            int w = Math.Max(1, (int)(width * scale)), h = Math.Max(1, (int)(height * scale));
            var small = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(full, 0, 0, w, h);
            }
            return new GdiFrame(small);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or ExternalException or ArgumentException)
        {
            return null; // desktop không truy cập được (khóa máy, chuyển phiên, UAC)
        }
    }

    private sealed class GdiFrame : IScreenFrame
    {
        private static readonly ImageCodecInfo JpegCodec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        private readonly Bitmap _bitmap;

        public GdiFrame(Bitmap bitmap)
        {
            _bitmap = bitmap;
            var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                var bytes = new byte[Math.Abs(data.Stride) * data.Height];
                Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
                ContentHash = XxHash64.HashToUInt64(bytes);
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
        }

        public int Width => _bitmap.Width;
        public int Height => _bitmap.Height;
        public ulong ContentHash { get; }

        public byte[] EncodeJpeg(int quality)
        {
            using var ms = new MemoryStream();
            using var parameters = new EncoderParameters(1);
            parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)Math.Clamp(quality, 1, 100));
            _bitmap.Save(ms, JpegCodec, parameters);
            return ms.ToArray();
        }

        public void Dispose() => _bitmap.Dispose();
    }

    private const int SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77, SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
