using System.Drawing;
using System.Drawing.Imaging;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text.Json;
using QLPM.Core.Protocol;

namespace QLPM.Core.Agent;

/// <summary>Desktop đang nhận chuột/phím của phiên này.</summary>
[SupportedOSPlatform("windows")]
public static class InputDesktop
{
    public const string Default = "Default";

    /// <summary>
    /// Tên desktop đang nhận input ("Default", "Winlogon"…). Null khi tiến trình không mở được nó, tức là đang ở
    /// desktop bảo mật (UAC, màn hình khóa, Ctrl+Alt+Del) mà chỉ SYSTEM mới vào được.
    /// </summary>
    public static string? CurrentName()
    {
        IntPtr desktop = OpenInputDesktop(0, false, 0x0001 /*DESKTOP_READOBJECTS*/);
        if (desktop == IntPtr.Zero) return null;
        try
        {
            var buffer = new char[256];
            return GetUserObjectInformation(desktop, 2 /*UOI_NAME*/, buffer, buffer.Length * 2, out int needed)
                ? new string(buffer, 0, Math.Max(0, needed / 2 - 1))
                : null;
        }
        finally { CloseDesktop(desktop); }
    }

    public static bool IsSecure(string? name) => !string.Equals(name, Default, StringComparison.OrdinalIgnoreCase);

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetUserObjectInformation(IntPtr obj, int index, [Out] char[] info, int length, out int needed);
}

public static class ScreenProxyNames
{
    /// <summary>Pipe chụp màn hình của bộ phát quyền SYSTEM trong phiên <paramref name="sessionId"/>.</summary>
    public static string Pipe(int sessionId) => $"QLPM.ScreenProxy.s{sessionId}";
    /// <summary>Khung lớn nhất (BGRA): đủ cho màn hình ảo 8K.</summary>
    public const int MaxFrameBytes = 8192 * 4320 * 4;
}

public sealed record ScreenProxyRequest(int MaxWidth, ScreenRect? Region);
/// <summary>Sau trả lời Ok là một khung nữa: điểm ảnh BGRA, stride = Width × 4.</summary>
public sealed record ScreenProxyReply(bool Ok, int Width, int Height, string? Desktop);

/// <summary>
/// Đóng gói trả lời của bộ phát SYSTEM (dùng chung cho Helper và Agent). Khung điểm ảnh BGRA lớn hơn giới hạn frame
/// thường của <see cref="FrameIO"/> (1920×1080 đã ~8 MB), nên dùng giới hạn riêng <see cref="ScreenProxyNames.MaxFrameBytes"/>.
/// </summary>
public static class ScreenProxyWire
{
    public static async Task WriteReplyAsync(Stream stream, ScreenProxyReply reply, byte[]? pixels, CancellationToken ct)
    {
        if (reply.Ok && (pixels is null || pixels.Length != reply.Width * reply.Height * 4))
            throw new ArgumentException("Số điểm ảnh không khớp kích thước khung.", nameof(pixels));
        await FrameIO.WriteAsync(stream, JsonSerializer.SerializeToUtf8Bytes(reply, QlpmJson.Options), ct).ConfigureAwait(false);
        if (reply.Ok) await FrameIO.WriteAsync(stream, pixels, ct, ScreenProxyNames.MaxFrameBytes).ConfigureAwait(false);
    }

    /// <returns>null khi đầu kia đóng; (trả lời, điểm ảnh hoặc null nếu không Ok).</returns>
    public static async Task<(ScreenProxyReply Reply, byte[]? Pixels)?> ReadReplyAsync(Stream stream, CancellationToken ct)
    {
        var head = await FrameIO.ReadAsync(stream, ct, 4096).ConfigureAwait(false);
        if (head is null) return null;
        var reply = JsonSerializer.Deserialize<ScreenProxyReply>(head, QlpmJson.Options) ?? throw new InvalidDataException("Trả lời rỗng.");
        if (!reply.Ok) return (reply, null);
        var pixels = await FrameIO.ReadAsync(stream, ct, ScreenProxyNames.MaxFrameBytes).ConfigureAwait(false)
                     ?? throw new EndOfStreamException("Thiếu khung điểm ảnh.");
        if (pixels.Length != reply.Width * reply.Height * 4) throw new InvalidDataException("Khung điểm ảnh sai kích thước.");
        return (reply, pixels);
    }
}

/// <summary>
/// Hỏi bộ phát quyền SYSTEM (chỉ chạy khi GV bật "Quyền SYSTEM") chụp desktop đang nhận input, kể cả desktop bảo mật
/// mà Agent quyền HS không chụp được. Chỉ dùng pipe do SYSTEM tạo.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ScreenProxyClient : IDisposable
{
    private readonly string _pipeName = ScreenProxyNames.Pipe(System.Diagnostics.Process.GetCurrentProcess().SessionId);
    private readonly object _lock = new();
    private NamedPipeClientStream? _pipe;
    private long _nextAttempt;

    public IScreenFrame? TryCapture(int maxWidth, ScreenRect? region)
    {
        lock (_lock)
        {
            if (_pipe is null && !TryConnect()) return null;
            try
            {
                FrameIO.WriteAsync(_pipe!, JsonSerializer.SerializeToUtf8Bytes(new ScreenProxyRequest(maxWidth, region), QlpmJson.Options), CancellationToken.None).GetAwaiter().GetResult();
                var got = ScreenProxyWire.ReadReplyAsync(_pipe!, CancellationToken.None).GetAwaiter().GetResult();
                if (got is null) { Close(); return null; }
                var (reply, pixels) = got.Value;
                return pixels is null ? null : SecureDesktopCapturer.FromBgra(pixels, reply.Width, reply.Height);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or JsonException or InvalidDataException or ArgumentException)
            {
                Close();
                return null;
            }
        }
    }

    private bool TryConnect()
    {
        long now = Environment.TickCount64;
        if (now < _nextAttempt) return false;
        _nextAttempt = now + 2000;
        var pipe = new NamedPipeClientStream(".", _pipeName,
            PipeAccessRights.ReadData | PipeAccessRights.WriteData | PipeAccessRights.ReadAttributes | PipeAccessRights.ReadPermissions,
            PipeOptions.None, TokenImpersonationLevel.Identification, HandleInheritability.None);
        try
        {
            pipe.Connect(30);
            var owner = pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            if (owner is null || !owner.IsWellKnown(WellKnownSidType.LocalSystemSid)) { pipe.Dispose(); return false; }
            _pipe = pipe;
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            pipe.Dispose();
            return false;
        }
    }

    private void Close() { _pipe?.Dispose(); _pipe = null; }

    public void Dispose() { lock (_lock) Close(); }
}

/// <summary>
/// Chụp màn hình biết desktop bảo mật: desktop thường thì chụp như cũ; đang ở UAC / màn hình khóa / Ctrl+Alt+Del thì
/// nhờ bộ phát SYSTEM, không có thì trả một khung thông báo (thay vì hình đứng yên hay màn đen khó hiểu).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SecureDesktopCapturer(IScreenCapturer inner, Func<ScreenRect?, int, IScreenFrame?> viaSystem, Func<string?> desktopName) : IScreenCapturer
{
    public const string Notice = "Máy đang ở màn hình bảo mật của Windows (UAC, khóa máy hoặc Ctrl+Alt+Del).\n"
                                 + "Bật \"Quyền SYSTEM\" trong cửa sổ điều khiển để xem và thao tác.";

    public static SecureDesktopCapturer Create()
    {
        var proxy = new ScreenProxyClient();
        return new(new GdiScreenCapturer(), (region, width) => proxy.TryCapture(width, region), InputDesktop.CurrentName);
    }

    public IScreenFrame? Capture(int maxWidth) => Capture(maxWidth, null);

    public IScreenFrame? Capture(int maxWidth, ScreenRect? region)
    {
        string? desktop = desktopName();
        if (!InputDesktop.IsSecure(desktop) && inner.Capture(maxWidth, region) is { } frame) return frame;
        if (viaSystem(region, maxWidth) is { } system) return system;
        if (!InputDesktop.IsSecure(desktop)) return null; // desktop thường mà chụp lỗi: như cũ
        var r = region ?? GdiScreenCapturer.VirtualScreen();
        return Placeholder(Math.Min(maxWidth, Math.Max(320, r.Width)), r.Width, r.Height);
    }

    /// <summary>Khung xám có dòng thông báo, cùng tỉ lệ màn hình.</summary>
    public static IScreenFrame Placeholder(int width, int screenWidth, int screenHeight)
    {
        width = Math.Max(320, width);
        int height = Math.Max(180, (int)((long)width * Math.Max(1, screenHeight) / Math.Max(1, screenWidth)));
        var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.FromArgb(32, 38, 46));
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using var font = new Font("Segoe UI", Math.Max(9f, width / 60f));
            using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(Notice, font, Brushes.White, new RectangleF(width * 0.05f, 0, width * 0.9f, height), format);
        }
        return new GdiScreenCapturer.GdiFrame(bitmap);
    }

    public static IScreenFrame FromBgra(byte[] pixels, int width, int height)
    {
        if (width <= 0 || height <= 0 || (long)width * height * 4 != pixels.Length) throw new InvalidDataException("Khung sai kích thước.");
        using var source = new Bitmap(width, height, PixelFormat.Format32bppRgb);
        var data = source.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        try
        {
            for (int y = 0; y < height; y++) Marshal.Copy(pixels, y * width * 4, data.Scan0 + y * data.Stride, width * 4);
        }
        finally { source.UnlockBits(data); }
        var rgb = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(rgb)) g.DrawImageUnscaled(source, 0, 0);
        return new GdiScreenCapturer.GdiFrame(rgb);
    }
}
