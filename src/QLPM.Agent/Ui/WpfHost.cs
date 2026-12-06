using System.Windows.Forms.Integration;
using System.Windows.Interop;
using System.Windows.Media;

namespace QLPM.Agent;

/// <summary>
/// Agent chạy vòng lặp WinForms (icon khay, lớp khóa màn hình). Các cửa sổ học sinh là WPF + WPF-UI để cùng giao diện với Console:
/// tạo một Application WPF (không Run) chỉ để giữ tài nguyên giao diện, và bật chuyển phím cho cửa sổ WPF không modal.
/// </summary>
internal static class WpfHost
{
    public static void Init()
    {
        if (System.Windows.Application.Current is not null) return;
        var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ThemesDictionary { Theme = Wpf.Ui.Appearance.ApplicationTheme.Light });
        app.Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ControlsDictionary());
        app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/QLPM.Agent;component/Ui/Theme.xaml"),
        });
        // Như Console: chữ/icon trên nền màu nhấn (nút xanh) là màu trắng ở giao diện sáng
        foreach (var key in new[] { "AccentButtonForeground", "AccentButtonForegroundPointerOver", "AccentButtonForegroundPressed",
                                    "TextOnAccentFillColorPrimaryBrush", "ToggleButtonForegroundChecked",
                                    "ToggleButtonForegroundCheckedPointerOver", "ToggleButtonForegroundCheckedPressed" })
            app.Resources[key] = System.Windows.Media.Brushes.White;
    }

    /// <summary>Hiện cửa sổ không modal, đưa lên trước (kể cả khi Agent được chạy với cờ ẩn cửa sổ).</summary>
    public static void Show(System.Windows.Window window)
    {
        ElementHost.EnableModelessKeyboardInterop(window);
        window.Show();
        NativeShow.Force(new WindowInteropHelper(window).Handle, NativeShow.SW_SHOW);
        if (window.WindowState == System.Windows.WindowState.Minimized) window.WindowState = System.Windows.WindowState.Normal;
        window.Activate();
    }

    public static System.Windows.Media.Imaging.BitmapSource Logo(double dips, System.Windows.Media.Visual visual)
    {
        var dpi = VisualTreeHelper.GetDpi(visual);
        int want = (int)Math.Ceiling(dips * dpi.DpiScaleX);
        var frames = System.Windows.Media.Imaging.BitmapDecoder.Create(new Uri("pack://application:,,,/QLPM.Agent;component/Assets/qlpm.ico"),
            System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames;
        return frames.Where(f => f.PixelWidth >= want).OrderBy(f => f.PixelWidth).FirstOrDefault() ?? frames.OrderBy(f => f.PixelWidth).Last();
    }
}
