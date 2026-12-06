using System.Runtime.InteropServices;

namespace QLPM.Agent;

internal static class NativeShow
{
    public const int SW_SHOW = 5, SW_SHOWNA = 8;

    /// <summary>
    /// Ép hiện cửa sổ bằng ShowWindow trực tiếp. Nếu Agent được khởi chạy với cờ ẩn cửa sổ (STARTUPINFO SW_HIDE),
    /// Windows có thể ẩn các form đầu tiên; chỉ báo "GV đang xem" và tin nhắn không được phép bị ẩn như vậy.
    /// </summary>
    public static void Force(Form form, int command) => ShowWindow(form.Handle, command);

    public static void Force(IntPtr handle, int command) => ShowWindow(handle, command);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
}
