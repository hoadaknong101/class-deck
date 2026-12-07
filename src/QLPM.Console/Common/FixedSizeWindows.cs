using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace QLPM.Console.Common;

/// <summary>
/// Giữ đúng ResizeMode="NoResize"/"CanMinimize" cho mọi cửa sổ.
/// WPF-UI (TitleBar.WindowResize, tới bản 4.3.0) tự trả HTLEFT/HTRIGHT/HTBOTTOM… cho dải ~2 px sát mép cửa sổ
/// mà không xem ResizeMode, nên hộp thoại cố định (StartWindow, RoomMoveWindow…) vẫn kéo mép đổi cỡ được.
/// Ở đây: gắn subclass vào cửa sổ (chạy trước WPF và WPF-UI), đổi kết quả "mép đổi cỡ" thành HTCLIENT;
/// lỡ bị phóng to (bấm đúp thanh tiêu đề) thì trả lại cỡ thường.
/// </summary>
internal static class FixedSizeWindows
{
    private const uint WM_NCHITTEST = 0x0084, WM_NCDESTROY = 0x0082;
    private const int HTCLIENT = 1, HTLEFT = 10, HTBOTTOMRIGHT = 17;

    private delegate IntPtr SubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr data);
    private static readonly SubclassProc Proc = WndProc; // giữ tham chiếu để GC không thu delegate

    /// <summary>Gọi một lần khi khởi động: áp cho mọi Window được tạo về sau.</summary>
    public static void Register() =>
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnLoaded));

    private static bool IsFixed(Window w) => w.ResizeMode is ResizeMode.NoResize or ResizeMode.CanMinimize;

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Window window || !ReferenceEquals(e.OriginalSource, window)) return;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || !SetWindowSubclass(hwnd, Proc, UIntPtr.Zero, IntPtr.Zero)) return;
        window.StateChanged += (_, _) =>
        {
            if (IsFixed(window) && window.WindowState == WindowState.Maximized) window.WindowState = WindowState.Normal;
        };
    }

    private static IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr data)
    {
        if (msg == WM_NCDESTROY) RemoveWindowSubclass(hwnd, Proc, UIntPtr.Zero);
        var result = DefSubclassProc(hwnd, msg, wParam, lParam);
        if (msg == WM_NCHITTEST && (long)result is >= HTLEFT and <= HTBOTTOMRIGHT
            && HwndSource.FromHwnd(hwnd)?.RootVisual is Window w && IsFixed(w))
            return HTCLIENT;
        return result;
    }

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, IntPtr data);

    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
}
