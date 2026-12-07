using System.IO;
using System.Windows;
using QLPM.Core;
using QLPM.Console.Common;

namespace QLPM.Console.Shell;

/// <summary>
/// Cửa sổ vào phòng (giống màn hình đăng nhập): phải chọn phòng và mở phòng thành công mới vào màn hình chính.
/// Đóng cửa sổ này khi chưa vào phòng thì thoát ứng dụng.
/// </summary>
public partial class StartWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly MainWindow _main;
    private bool _entered;

    public StartWindow(MainWindow main, string room, string? error)
    {
        InitializeComponent();
        _main = main;
        LogoImage.Source = AppIcon.Frame(72, System.Windows.Media.VisualTreeHelper.GetDpi(this));
        foreach (var r in SavedRooms(room)) RoomBox.Items.Add(r);
        RoomBox.Text = room;
        ShowError(error);
        Loaded += (_, _) => RoomBox.Focus();
        Closed += (_, _) => { if (!_entered) Application.Current.Shutdown(); };
    }

    /// <summary>Các phòng đã từng mở (mỗi phòng một file danh sách máy) và phòng đang dùng.</summary>
    internal static IEnumerable<string> SavedRooms(string current)
    {
        string dir = Path.Combine(QlpmPaths.UserDataDir, "rooms");
        var rooms = Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.json").Select(Path.GetFileNameWithoutExtension).OfType<string>()
            .Where(QLPM.Core.Config.StudentConfig.IsValidRoomId) : []; // bỏ các file phụ như PHONG.layout.json
        return rooms.Append(current).Where(r => r.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);
    }

    private void ShowError(string? error)
    {
        ErrorLine.Text = error ?? "";
        ErrorLine.Visibility = string.IsNullOrEmpty(error) ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        ShowError(null);
        StartButton.IsEnabled = false;
        RoomBox.IsEnabled = false;
        StartButton.Content = "Đang mở phòng…";
        string? error = await _main.StartRoomAsync(RoomBox.Text);
        if (error is null)
        {
            _entered = true;
            _main.Show();
            _main.Activate();
            Close();
            return;
        }
        ShowError(error);
        StartButton.Content = "Vào phòng";
        StartButton.IsEnabled = true;
        RoomBox.IsEnabled = true;
    }
}
