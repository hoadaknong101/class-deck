using System.Windows;
using System.Windows.Controls;

namespace QLPM.Console.Shell;

/// <summary>Hỏi mật khẩu cho file khóa GV (.pfx). confirm = true: nhập hai lần và đòi độ dài tối thiểu (khi xuất).</summary>
public sealed class PasswordWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly PasswordBox _first = new() { Margin = new Thickness(0, 4, 0, 0) };
    private readonly PasswordBox _second = new() { Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly bool _confirm;
    private readonly int _minLength;

    public PasswordWindow(string title, string message, bool confirm, int minLength = 0)
    {
        _confirm = confirm;
        _minLength = minLength;
        Title = title;
        Width = 460;
        MinHeight = 0;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        FontSize = 15;
        ExtendsContentIntoTitleBar = true;
        WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.Mica;
        WindowCornerPreference = Wpf.Ui.Controls.WindowCornerPreference.Round;
        _error.SetResourceReference(StyleProperty, "ErrorText");

        var panel = new StackPanel { Margin = new Thickness(20, 8, 20, 20) };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = "Mật khẩu", Margin = new Thickness(0, 12, 0, 0) });
        panel.Children.Add(_first);
        System.Windows.Automation.AutomationProperties.SetName(_first, "Mật khẩu");
        System.Windows.Automation.AutomationProperties.SetName(_second, "Nhập lại mật khẩu");
        if (confirm)
        {
            panel.Children.Add(new TextBlock { Text = "Nhập lại mật khẩu", Margin = new Thickness(0, 8, 0, 0) });
            panel.Children.Add(_second);
        }
        panel.Children.Add(_error);
        var ok = new Wpf.Ui.Controls.Button { Content = "Đồng ý", Style = (Style)System.Windows.Application.Current.FindResource("PrimaryButton"), MinWidth = 96, IsDefault = true };
        ok.Click += Ok_Click;
        var cancel = new Button { Content = "Hủy", IsCancel = true };
        cancel.SetResourceReference(StyleProperty, "DialogButton");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);

        var root = new DockPanel();
        var bar = new Wpf.Ui.Controls.TitleBar { Title = title, ShowMaximize = false, ShowMinimize = false };
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(panel);
        Content = root;
        Loaded += (_, _) => _first.Focus();
    }

    public string? Password { get; private set; }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        string p = _first.Password;
        if (p.Length == 0) { _error.Text = "Chưa nhập mật khẩu."; return; }
        if (_confirm && p.Length < _minLength) { _error.Text = $"Mật khẩu phải có ít nhất {_minLength} ký tự."; return; }
        if (_confirm && p != _second.Password) { _error.Text = "Hai lần nhập không khớp."; return; }
        Password = p;
        DialogResult = true;
    }
}
