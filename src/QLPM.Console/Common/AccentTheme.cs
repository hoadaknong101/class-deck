using System.Windows;
using System.Windows.Media;
using Wpf.Ui.Appearance;

namespace QLPM.Console.Common;

/// <summary>
/// Màu nhấn (nút lọc đang chọn, công tắc, ô đánh dấu, vạch menu, chữ nhấn) cố định xanh QLPM, không theo màu Windows của từng máy.
/// Mỗi lần đổi giao diện gọi <see cref="Apply"/>. Màu tương phản cao thì theo Windows, vì người dùng chọn để đọc được chữ.
/// </summary>
public static class AccentTheme
{
    private const string PrimaryBrushKey = "SystemAccentColorPrimaryBrush";
    private const string SelectedItemTextKey = "ListBoxItemSelectedForegroundThemeBrush";
    private static readonly Color Blue = Rgb(0x1D4ED8);

    // Sáng: nền nhấn dùng sắc đầu, chữ nhấn dùng sắc giữa. Tối: cả hai dùng sắc giữa (chữ trên nền nhấn màu đen).
    private static readonly (Color Primary, Color Secondary, Color Tertiary) Light = (Rgb(0x1D4ED8), Rgb(0x1E40AF), Rgb(0x1E3A8A));
    private static readonly (Color Primary, Color Secondary, Color Tertiary) Dark = (Rgb(0x60A5FA), Rgb(0x93C5FD), Rgb(0xBFDBFE));

    public static void Apply(ApplicationTheme theme)
    {
        if (theme == ApplicationTheme.HighContrast)
        {
            Application.Current.Resources.Remove(PrimaryBrushKey);
            Application.Current.Resources.Remove(SelectedItemTextKey);
            ApplicationAccentColorManager.ApplySystemAccent();
        }
        else
        {
            var (primary, secondary, tertiary) = theme == ApplicationTheme.Dark ? Dark : Light;
            ApplicationAccentColorManager.Apply(Blue, primary, secondary, tertiary);
            // WPF-UI không đổi bút này theo màu nhấn (vạch menu, viền máy đang chọn dùng nó)
            var brush = new SolidColorBrush(primary);
            brush.Freeze();
            Application.Current.Resources[PrimaryBrushKey] = brush;
            // dòng đang chọn trong danh sách: WPF-UI để chữ trắng ở cả hai giao diện, khó đọc trên nền nhấn sáng của giao diện tối
            Application.Current.Resources[SelectedItemTextKey] = theme == ApplicationTheme.Dark ? Brushes.Black : Brushes.White;
        }
        ReloadThemeDictionary();
    }

    /// <summary>
    /// Bút của công tắc, nút tròn trong từ điển giao diện WPF-UI lấy màu nhấn một lần lúc nạp rồi giữ nguyên. WPF-UI nạp từ điển
    /// trước khi báo đổi giao diện, nên đặt màu nhấn xong phải nạp lại để các bút đó nhận màu mới (kể cả khi Windows tự đổi sáng/tối).
    /// </summary>
    private static void ReloadThemeDictionary()
    {
        var merged = Application.Current.Resources.MergedDictionaries;
        for (int i = 0; i < merged.Count; i++)
        {
            if (merged[i].Source is not { } source || !source.ToString().Contains("Wpf.Ui;component/Resources/Theme/", StringComparison.OrdinalIgnoreCase)) continue;
            merged[i] = new ResourceDictionary { Source = source };
            return;
        }
    }

    private static Color Rgb(int v) => Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
}
