using System.Windows.Media;
using Wpf.Ui.Appearance;

namespace QLPM.Console.Common;

/// <summary>
/// Màu nhấn (nút lọc đang chọn, công tắc, ô đánh dấu, vạch menu, chữ nhấn) cố định xanh QLPM, không theo màu Windows của từng máy.
/// Mỗi lần đổi giao diện gọi <see cref="Apply"/>. Màu tương phản cao thì theo Windows, vì người dùng chọn để đọc được chữ.
/// </summary>
public static class AccentTheme
{
    private static readonly Color Blue = Rgb(0x1D4ED8);

    // Sáng: nền nhấn dùng sắc đầu, chữ nhấn dùng sắc giữa. Tối: cả hai dùng sắc giữa (chữ trên nền nhấn màu đen).
    private static readonly (Color Primary, Color Secondary, Color Tertiary) Light = (Rgb(0x1D4ED8), Rgb(0x1E40AF), Rgb(0x1E3A8A));
    private static readonly (Color Primary, Color Secondary, Color Tertiary) Dark = (Rgb(0x60A5FA), Rgb(0x93C5FD), Rgb(0xBFDBFE));

    public static void Apply(ApplicationTheme theme)
    {
        if (theme == ApplicationTheme.HighContrast)
        {
            ApplicationAccentColorManager.ApplySystemAccent();
            return;
        }
        var (primary, secondary, tertiary) = theme == ApplicationTheme.Dark ? Dark : Light;
        ApplicationAccentColorManager.Apply(Blue, primary, secondary, tertiary);
    }

    private static Color Rgb(int v) => Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
}
