using System.Windows;
using System.Windows.Controls;

namespace QLPM.Console.Common;

/// <summary>
/// Trang có bảng chiếm phần còn lại, trong cửa sổ thấp (FR-031): ẩn khối phụ trước, vẫn chưa đủ thì cả trang cuộn dọc,
/// để bảng và hàng nút dưới bảng không bao giờ bị ép mất.
/// </summary>
public static class PageFit
{
    private const double ExtraHeight = 100;

    /// <param name="scroll">Vùng cuộn bọc cả trang.</param>
    /// <param name="content">Nội dung trang; chiều cao do hàm này đặt.</param>
    /// <param name="extra">Khối phụ (thẻ thống kê): ẩn khi trang không đủ chỗ cho cả nó (chừa <see cref="ExtraHeight"/>).</param>
    /// <param name="needed">Chiều cao cần để dùng được trang khi đã ẩn khối phụ, theo chiều rộng của trang.</param>
    public static void Attach(ScrollViewer scroll, FrameworkElement content, UIElement extra, Func<double, double> needed)
    {
        scroll.SizeChanged += (_, e) =>
        {
            var (width, height) = (e.NewSize.Width, e.NewSize.Height);
            double min = needed(width);
            extra.Visibility = height < min + ExtraHeight ? Visibility.Collapsed : Visibility.Visible;
            bool scrolls = height < min;
            content.Height = scrolls ? min : height;
            // chừa chỗ cho thanh cuộn (thanh cuộn WPF-UI nổi đè lên nội dung)
            content.Margin = new Thickness(0, 0, scrolls ? 14 : 0, 0);
        };
    }
}
