using System.Runtime.InteropServices;

namespace QLPM.Core.Agent;

/// <summary>Hình chữ nhật theo điểm ảnh thật trên màn hình ảo (có thể âm khi màn hình phụ nằm bên trái).</summary>
public readonly record struct ScreenRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
}

/// <summary>Một màn hình của máy. <see cref="Id"/> là tên thiết bị Windows (vd. \\.\DISPLAY2), ổn định hơn số thứ tự.</summary>
public sealed record DisplayInfo(string Id, int X, int Y, int Width, int Height, bool Primary)
{
    public ScreenRect Bounds => new(X, Y, Width, Height);
}

/// <summary>Liệt kê màn hình, chọn màn hình theo id, đổi tọa độ chuột từ vùng chụp sang toàn màn hình ảo.</summary>
public static class Displays
{
    /// <summary>Giá trị chọn màn hình: "primary" = màn hình chính, "all" = toàn bộ (mọi màn hình ghép lại).</summary>
    public const string Primary = "primary", All = "all";

    /// <summary>Màn hình chính trước, sau đó trái sang phải, trên xuống dưới (khớp số "Màn hình 1, 2…" trên giao diện).</summary>
    public static IReadOnlyList<DisplayInfo> Sort(IEnumerable<DisplayInfo> displays) =>
        displays.OrderByDescending(d => d.Primary).ThenBy(d => d.X).ThenBy(d => d.Y).ToList();

    /// <summary>
    /// Chọn màn hình theo <paramref name="id"/>: null/"" hoặc "primary" → màn hình chính; "all" → null (cả màn hình ảo);
    /// id không còn (rút màn hình) → màn hình chính. Danh sách rỗng → null.
    /// </summary>
    public static DisplayInfo? Resolve(IReadOnlyList<DisplayInfo> displays, string? id)
    {
        if (displays.Count == 0 || string.Equals(id, All, StringComparison.OrdinalIgnoreCase)) return null;
        if (!string.IsNullOrEmpty(id) && !string.Equals(id, Primary, StringComparison.OrdinalIgnoreCase))
        {
            var match = displays.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match;
        }
        return displays.FirstOrDefault(d => d.Primary) ?? displays[0];
    }

    /// <summary>Hình bao mọi màn hình (màn hình ảo của Windows).</summary>
    public static ScreenRect VirtualBounds(IReadOnlyList<DisplayInfo> displays)
    {
        if (displays.Count == 0) return default;
        int left = displays.Min(d => d.X), top = displays.Min(d => d.Y);
        int right = displays.Max(d => d.X + d.Width), bottom = displays.Max(d => d.Y + d.Height);
        return new ScreenRect(left, top, right - left, bottom - top);
    }

    /// <summary>
    /// Tọa độ chuẩn hóa 0..65535 trên ảnh của vùng <paramref name="region"/> → 0..65535 trên màn hình ảo
    /// <paramref name="virtualScreen"/> (đơn vị của SendInput với MOUSEEVENTF_VIRTUALDESK).
    /// </summary>
    public static (int X, int Y) MapToVirtualDesk(int x, int y, ScreenRect region, ScreenRect virtualScreen)
    {
        if (virtualScreen.Width <= 0 || virtualScreen.Height <= 0) return (x, y);
        // Windows đổi tọa độ tuyệt đối theo điểm ảnh = giá trị × kích thước / 65536.
        double px = region.X + x / 65536.0 * region.Width;
        double py = region.Y + y / 65536.0 * region.Height;
        int vx = (int)Math.Round((px - virtualScreen.X) * 65536.0 / virtualScreen.Width);
        int vy = (int)Math.Round((py - virtualScreen.Y) * 65536.0 / virtualScreen.Height);
        return (Math.Clamp(vx, 0, 65535), Math.Clamp(vy, 0, 65535));
    }

    /// <summary>Nhãn cho người dùng: "Màn hình 2 · 1920×1080" (+ " · chính").</summary>
    public static string Label(DisplayInfo display, int index) =>
        $"Màn hình {index + 1} · {display.Width}×{display.Height}" + (display.Primary ? " · chính" : "");

    /// <summary>Màn hình thật của máy này (Win32). Lỗi → danh sách rỗng.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static IReadOnlyList<DisplayInfo> Enumerate()
    {
        var list = new List<DisplayInfo>();
        try
        {
            MonitorEnumProc callback = (IntPtr monitor, IntPtr hdc, ref RECT rect, IntPtr data) =>
            {
                var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                if (GetMonitorInfo(monitor, ref info))
                {
                    var r = info.rcMonitor;
                    list.Add(new DisplayInfo(info.szDevice, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, (info.dwFlags & MONITORINFOF_PRIMARY) != 0));
                }
                return true;
            };
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
            GC.KeepAlive(callback);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return [];
        }
        return Sort(list);
    }

    private const int MONITORINFOF_PRIMARY = 1;

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref RECT rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor, rcWork;
        public int dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFOEX info);
}
