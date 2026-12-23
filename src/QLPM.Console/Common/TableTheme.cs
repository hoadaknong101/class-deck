using System.Windows;
using System.Windows.Media;

namespace QLPM.Console.Common;

/// <summary>
/// Màu bảng (DataGrid) theo giao diện sáng/tối. Các bút vẽ nằm trong tài nguyên ứng dụng với khóa Table*,
/// App.xaml dùng chúng qua DynamicResource; mỗi lần đổi giao diện (kể cả Windows tự đổi) gọi <see cref="Apply"/> để thay màu.
/// Đặt màu tường minh cho nền, chữ, dòng xen kẽ, dòng chọn để bảng không bị nền trắng chữ đen khi ở giao diện tối.
/// </summary>
public static class TableTheme
{
    private static readonly (string Key, uint Light, uint Dark)[] Palette =
    [
        // Tiêu đề cột: xanh đậm ở cả hai giao diện (giao diện tối dịu hơn một chút)
        ("TableHeaderBrush",        0xFF1E3A8A, 0xFF1E3A70),
        ("TableHeaderLineBrush",    0xFF3B5BB5, 0xFF34508F),
        ("TableHeaderTextBrush",    0xFFFFFFFF, 0xFFF1F5F9),
        // Thân bảng
        ("TableRowBrush",           0xFFFFFFFF, 0xFF1F232B),
        ("TableAltRowBrush",        0xFFEFF4FF, 0xFF262C38),
        ("TableHoverBrush",         0xFFE0EAFF, 0xFF2E3647),
        ("TableSelectedBrush",      0xFFC7D7FE, 0xFF29437A),
        ("TableTextBrush",          0xFF1F2937, 0xFFE5E7EB),
        ("TableLineBrush",          0xFFE5E7EB, 0xFF343B48),
        // Nhãn Khối / Lớp / Môn: nền nhạt chữ đậm (sáng), nền đậm chữ nhạt (tối)
        ("TagGradeBrush",           0xFFEDE9FE, 0xFF3B2F6B),
        ("TagGradeTextBrush",       0xFF5B21B6, 0xFFDDD6FE),
        ("TagClassBrush",           0xFFDBEAFE, 0xFF1E3A5F),
        ("TagClassTextBrush",       0xFF1E40AF, 0xFFBFDBFE),
        ("TagSubjectBrush",         0xFFDCFCE7, 0xFF1A4330),
        ("TagSubjectTextBrush",     0xFF166534, 0xFFBBF7D0),
        // Nhãn trạng thái: cần để ý / lỗi, vi phạm / chưa bắt đầu, đã đóng
        ("TagWarnBrush",            0xFFFEF3C7, 0xFF4A3410),
        ("TagWarnTextBrush",        0xFF92400E, 0xFFFDE68A),
        ("TagErrorBrush",           0xFFFEE2E2, 0xFF551F1F),
        ("TagErrorTextBrush",       0xFF991B1B, 0xFFFECACA),
        ("TagNeutralBrush",         0xFFE2E8F0, 0xFF374151),
        ("TagNeutralTextBrush",     0xFF334155, 0xFFE2E8F0),
    ];

    public static void Apply(Wpf.Ui.Appearance.ApplicationTheme theme)
    {
        bool dark = theme is Wpf.Ui.Appearance.ApplicationTheme.Dark or Wpf.Ui.Appearance.ApplicationTheme.HighContrast;
        var resources = Application.Current.Resources;
        foreach (var (key, light, darkColor) in Palette)
        {
            uint v = dark ? darkColor : light;
            var brush = new SolidColorBrush(Color.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v));
            brush.Freeze();
            resources[key] = brush;
        }
    }
}
