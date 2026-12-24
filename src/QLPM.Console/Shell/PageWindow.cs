using System.Windows;
using System.Windows.Controls;
using Wpf.Ui.Controls;

namespace QLPM.Console.Shell;

/// <summary>
/// Cửa sổ hộp thoại cố định kích thước (không kéo to/thu nhỏ) chứa một <see cref="HostedPage"/>:
/// dùng cho chức năng thao tác trên máy cụ thể (Cài phần mềm, Đổi IP/DNS).
/// </summary>
public sealed class PageWindow : FluentWindow
{
    private PageWindow(string title, SymbolRegular icon, HostedPage page, double width)
    {
        Title = title;
        Width = width;
        MinHeight = 0;
        SizeToContent = SizeToContent.Height;
        MaxHeight = SystemParameters.WorkArea.Height - 40;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontSize = 15;
        ExtendsContentIntoTitleBar = true;
        WindowBackdropType = WindowBackdropType.Mica;
        WindowCornerPreference = WindowCornerPreference.Round;

        var bar = new TitleBar { Title = title, Icon = new SymbolIcon(icon), ShowMaximize = false, ShowMinimize = false };
        var dock = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        dock.Children.Add(bar);
        dock.Children.Add(page);
        Content = dock;

        page.Finished += ok => DialogResult = ok;
        Closed += (_, _) => page.RaiseClosed();
    }

    /// <summary>Mở hộp thoại; true khi người dùng bấm nút chính của trang.</summary>
    public static bool Show(Window owner, string title, SymbolRegular icon, HostedPage page, double width) =>
        new PageWindow(title, icon, page, width) { Owner = owner }.ShowDialog() == true;
}
