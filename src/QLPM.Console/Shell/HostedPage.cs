using System.Windows;
using System.Windows.Controls;

namespace QLPM.Console.Shell;

/// <summary>
/// Một chức năng (Internet, IP/DNS, cài phần mềm, giao bài, thi…) hiển thị thành tab trong cửa sổ chính.
/// Trang kiểu hộp thoại báo xong bằng <see cref="Finish"/>; cửa sổ chính đóng tab và đọc kết quả.
/// </summary>
public class HostedPage : UserControl
{
    /// <summary>true = người dùng bấm nút chính (Áp dụng, Cài đặt…), false = Hủy.</summary>
    public event Action<bool>? Finished;

    /// <summary>Tab chứa trang đã đóng: gỡ các đăng ký sự kiện, dừng timer.</summary>
    public event EventHandler? Closed;

    protected void Finish(bool ok) => Finished?.Invoke(ok);

    protected void Cancel_Click(object sender, RoutedEventArgs e) => Finish(false);

    internal void RaiseClosed() => Closed?.Invoke(this, EventArgs.Empty);

    /// <summary>Cửa sổ chủ cho hộp thoại chọn file và MessageBox.</summary>
    protected Window? OwnerWindow => Window.GetWindow(this);
}
