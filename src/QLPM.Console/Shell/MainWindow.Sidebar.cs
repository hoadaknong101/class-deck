using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace QLPM.Console.Shell;

/// <summary>
/// Menu bên trái thu gọn / mở rộng. Thu gọn: chỉ còn icon (rộng 64 px), tiêu đề nhóm thành vạch ngăn, rê chuột vào icon hiện
/// tooltip riêng (thẻ màu nhấn, tên mục chữ to + mô tả) ngay bên phải. Trạng thái nhớ trong teacher.json.
/// </summary>
public partial class MainWindow
{
    private const double SidebarWide = 264, SidebarNarrow = 64;
    private readonly List<(Button Button, string Title, string? Description)> _navItems = [];
    private readonly List<(TextBlock Header, Border Divider)> _navHeaders = [];
    private bool _sidebarCollapsed;
    private int _sidebarAnimation;

    private void InitSidebar()
    {
        foreach (var child in NavPanel.Children.OfType<FrameworkElement>().ToList())
        {
            if (child is TextBlock header)
            {
                var divider = new Border { Height = 1, Margin = new Thickness(10, 10, 10, 6), Visibility = Visibility.Collapsed };
                divider.SetResourceReference(Border.BackgroundProperty, "DividerStrokeColorDefaultBrush");
                NavPanel.Children.Insert(NavPanel.Children.IndexOf(header) + 1, divider);
                _navHeaders.Add((header, divider));
            }
            else if (child is Button button) AddNavItem(button);
        }
        AddNavItem(SettingsNav);
        AddNavItem(SidebarToggle);
    }

    private void AddNavItem(Button button) =>
        _navItems.Add((button, AutomationProperties.GetName(button), button.ToolTip as string));

    private void SidebarToggle_Click(object sender, RoutedEventArgs e)
    {
        ApplySidebar(!_sidebarCollapsed, animate: true);
        bool collapsed = _sidebarCollapsed;
        SaveSetting(s => s.SidebarCollapsed = collapsed);
    }

    private void ApplySidebar(bool collapsed, bool animate)
    {
        _sidebarCollapsed = collapsed;
        SidebarToggleIcon.Symbol = collapsed ? Wpf.Ui.Controls.SymbolRegular.PanelLeftExpand24 : Wpf.Ui.Controls.SymbolRegular.PanelLeftContract24;
        AutomationProperties.SetName(SidebarToggle, collapsed ? "Mở rộng menu" : "Thu gọn menu");
        if (SidebarToggle.Content is StackPanel { Children.Count: > 1 } tp && tp.Children[1] is TextBlock tl) tl.Text = collapsed ? "Mở rộng menu" : "Thu gọn menu";
        foreach (var (button, title, description) in _navItems)
        {
            string name = button == SidebarToggle ? (collapsed ? "Mở rộng menu" : "Thu gọn menu") : title;
            string? desc = button == SidebarToggle ? (collapsed ? "Hiện lại tên các mục menu" : description) : description;
            button.ToolTip = NavToolTip(name, desc, collapsed);
            ToolTipService.SetInitialShowDelay(button, collapsed ? 150 : 700);
            ToolTipService.SetBetweenShowDelay(button, 0);
            ToolTipService.SetShowOnDisabled(button, true);
        }

        // thanh cuộn đè lên icon khi menu hẹp: ẩn đi (vẫn cuộn bằng con lăn chuột)
        if (NavPanel.Parent is ScrollViewer scroller)
            scroller.VerticalScrollBarVisibility = collapsed ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto;
        double target = collapsed ? SidebarNarrow : SidebarWide;
        int token = ++_sidebarAnimation;
        if (collapsed) SetNavLabels(false); // chữ ẩn trước khi thu lại để khỏi bị cắt giữa chừng
        if (!animate)
        {
            Sidebar.BeginAnimation(WidthProperty, null);
            Sidebar.Width = target;
            SetNavLabels(!collapsed);
            return;
        }
        var anim = new DoubleAnimation(target, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        anim.Completed += (_, _) =>
        {
            if (token != _sidebarAnimation) return; // đã bấm lại giữa chừng
            Sidebar.BeginAnimation(WidthProperty, null);
            Sidebar.Width = target;
            if (!collapsed) SetNavLabels(true);
        };
        Sidebar.BeginAnimation(WidthProperty, anim);
    }

    /// <summary>Hiện/ẩn chữ của các mục và tiêu đề nhóm; ẩn thì icon vào giữa, số trên Nhật ký thành chấm nhỏ ở góc icon.</summary>
    private void SetNavLabels(bool show)
    {
        foreach (var (button, _, _) in _navItems)
        {
            if (button.Content is not StackPanel panel || panel.Children.Count == 0) continue;
            panel.HorizontalAlignment = show ? HorizontalAlignment.Left : HorizontalAlignment.Center;
            if (panel.Children[0] is FrameworkElement icon) icon.Margin = show ? new Thickness(0, 0, 12, 0) : new Thickness(0);
            foreach (var child in panel.Children.OfType<FrameworkElement>().Skip(1))
            {
                if (child == LogBadge || child == FolderBadge)
                {
                    child.Margin = show ? new Thickness(8, 0, 0, 0) : new Thickness(-10, -14, 0, 0);
                    child.VerticalAlignment = show ? VerticalAlignment.Center : VerticalAlignment.Top;
                    continue; // tự ẩn/hiện theo số cảnh báo, tình trạng thư mục
                }
                child.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        foreach (var (header, divider) in _navHeaders)
        {
            header.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            divider.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private ToolTip NavToolTip(string title, string? description, bool collapsed)
    {
        var panel = new StackPanel();
        // menu mở rộng thì tên mục đã hiện sẵn: tooltip chỉ cần mô tả
        if (collapsed || description is null)
            panel.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold });
        if (description is not null)
            panel.Children.Add(new TextBlock
            {
                Text = description, FontSize = 13, TextWrapping = TextWrapping.Wrap, Opacity = collapsed ? 0.9 : 1,
                Margin = new Thickness(0, collapsed ? 3 : 0, 0, 0),
            });
        // TextBlock của WPF-UI tự đặt màu chữ: gán thẳng màu chữ trên nền nhấn (đổi theo giao diện sáng/tối)
        foreach (var text in panel.Children.OfType<TextBlock>()) text.SetResourceReference(TextBlock.ForegroundProperty, "TextOnAccentFillColorPrimaryBrush");
        var tip = new ToolTip { Content = panel };
        tip.SetResourceReference(StyleProperty, "NavToolTip");
        return tip;
    }
}
