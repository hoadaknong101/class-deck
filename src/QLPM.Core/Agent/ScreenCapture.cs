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
    /// <summary>Điểm ảnh BGRA 32 bit, dòng liền nhau (stride = Width × 4), để nén video. Null nếu không hỗ trợ.</summary>
    byte[]? GetBgra() => null;
}

public interface IScreenCapturer
{
    /// <summary>Chụp toàn màn hình và thu nhỏ về rộng tối đa <paramref name="maxWidth"/>. Null nếu không chụp được (màn hình khóa…).</summary>
    IScreenFrame? Capture(int maxWidth);

    /// <summary>Chụp riêng vùng <paramref name="region"/> (một màn hình); null = toàn màn hình ảo.</summary>
    IScreenFrame? Capture(int maxWidth, ScreenRect? region) => Capture(maxWidth);
}

/// <summary>
/// Chụp bằng GDI (BitBlt) trong phiên người dùng. Không thấy secure desktop (UAC, màn hình khóa):
/// khi đó trả về null. DXGI/Windows.Graphics.Capture để dành cho stream điều khiển (M2).
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class GdiScreenCapturer : IScreenCapturer
{
    public IScreenFrame? Capture(int maxWidth) => Capture(maxWidth, null);

    public IScreenFrame? Capture(int maxWidth, ScreenRect? region)
    {
        var r = region ?? VirtualScreen();
        int left = r.X, top = r.Y, width = r.Width, height = r.Height;
        if (width <= 0 || height <= 0) return null;

        Bitmap? full = null;
        try
        {
            full = new Bitmap(width, height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(full))
            {
                g.CopyFromScreen(left, top, 0, 0, new Size(width, height), CopyPixelOperation.SourceCopy);
                DrawCursor(g, left, top); // BitBlt không chụp con trỏ; GV cần thấy chuột khi điều khiển
            }

            double scale = Math.Min(1.0, (double)maxWidth / width);
            int w = Math.Max(1, (int)(width * scale)), h = Math.Max(1, (int)(height * scale));
            if (w == width && h == height)
            {
                var frame = new GdiFrame(full); // đúng kích thước: khỏi thu nhỏ (nhanh hơn ở mức chất lượng cao)
                full = null;
                return frame;
            }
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
        finally
        {
            full?.Dispose();
        }
    }

    /// <summary>Toàn màn hình ảo (mọi màn hình ghép lại).</summary>
    public static ScreenRect VirtualScreen() => new(
        GetSystemMetrics(SM_XVIRTUALSCREEN), GetSystemMetrics(SM_YVIRTUALSCREEN),
        GetSystemMetrics(SM_CXVIRTUALSCREEN), GetSystemMetrics(SM_CYVIRTUALSCREEN));

    /// <summary>Khung từ một Bitmap 24 bit (giữ quyền sở hữu Bitmap).</summary>
    public sealed class GdiFrame : IScreenFrame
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

        public byte[]? GetBgra()
        {
            var data = _bitmap.LockBits(new Rectangle(0, 0, _bitmap.Width, _bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int row = _bitmap.Width * 4;
                var bytes = new byte[row * _bitmap.Height];
                for (int y = 0; y < _bitmap.Height; y++)
                    Marshal.Copy(data.Scan0 + y * data.Stride, bytes, y * row, row);
                return bytes;
            }
            finally
            {
                _bitmap.UnlockBits(data);
            }
        }

        public void Dispose() => _bitmap.Dispose();
    }

    private static void DrawCursor(Graphics g, int left, int top)
    {
        var info = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref info) || (info.flags & CURSOR_SHOWING) == 0 || info.hCursor == IntPtr.Zero) return;
        int hotX = 0, hotY = 0;
        if (GetIconInfo(info.hCursor, out var icon))
        {
            hotX = icon.xHotspot;
            hotY = icon.yHotspot;
            if (icon.hbmMask != IntPtr.Zero) DeleteObject(icon.hbmMask);
            if (icon.hbmColor != IntPtr.Zero) DeleteObject(icon.hbmColor);
        }
        IntPtr hdc = g.GetHdc();
        try { DrawIconEx(hdc, info.x - left - hotX, info.y - top - hotY, info.hCursor, 0, 0, 0, IntPtr.Zero, DI_NORMAL); }
        finally { g.ReleaseHdc(hdc); }
    }

    private const int CURSOR_SHOWING = 1, DI_NORMAL = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO { public int cbSize, flags; public IntPtr hCursor; public int x, y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO { public bool fIcon; public int xHotspot, yHotspot; public IntPtr hbmMask, hbmColor; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(ref CURSORINFO info);

    [DllImport("user32.dll")]
    private static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO info);

    [DllImport("user32.dll")]
    private static extern bool DrawIconEx(IntPtr hdc, int x, int y, IntPtr hIcon, int cx, int cy, int step, IntPtr brush, int flags);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    private const int SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77, SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
