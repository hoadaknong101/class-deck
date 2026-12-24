using System.Windows;
using System.Windows.Controls;

namespace QLPM.Console.Common;

/// <summary>
/// Giữ cột <c>Width="Auto"</c> đủ rộng cho nội dung. Bảng có cột <c>*</c> mà thiếu chỗ thì WPF ép cột Auto về tận MinWidth, chữ bị cắt
/// thay vì hiện thanh cuộn ngang; ở đây nâng MinWidth theo bề rộng nội dung đã đo, nên bảng cuộn ngang. Gắn sẵn cho mọi bảng trong App.xaml.
/// </summary>
public static class TableFit
{
    // chặn trên: nội dung lấy bề rộng theo cột (thanh tỉ lệ) sẽ làm cột rộng thêm sau mỗi lượt bố cục, không bao giờ dừng
    private const double MaxKept = 480;

    public static readonly DependencyProperty KeepAutoProperty =
        DependencyProperty.RegisterAttached("KeepAuto", typeof(bool), typeof(TableFit), new PropertyMetadata(false, Changed));

    public static bool GetKeepAuto(DataGrid grid) => (bool)grid.GetValue(KeepAutoProperty);
    public static void SetKeepAuto(DataGrid grid, bool value) => grid.SetValue(KeepAutoProperty, value);

    private static void Changed(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid grid || !(bool)e.NewValue) return;
        // LayoutUpdated không cho biết phần tử nào, nên bắt theo từng bảng; chỉ nâng MinWidth, không hạ, nên dừng sau một lượt
        grid.LayoutUpdated += (_, _) => Keep(grid);
    }

    private static void Keep(DataGrid grid)
    {
        if (!grid.IsVisible) return;
        foreach (var column in grid.Columns)
        {
            if (!column.Width.IsAuto || column.Visibility != Visibility.Visible) continue;
            double wanted = Math.Min(Math.Ceiling(column.Width.DesiredValue), Math.Min(column.MaxWidth, MaxKept));
            if (wanted > column.MinWidth) column.MinWidth = wanted; // NaN khi chưa đo: so sánh cho kết quả sai, bỏ qua
        }
    }
}
