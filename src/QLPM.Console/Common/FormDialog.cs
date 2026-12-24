using System.Windows;
using System.Windows.Controls;

namespace QLPM.Console.Common;

/// <summary>
/// Hộp thoại nhập liệu dựng bằng mã (cùng dáng RoomMoveWindow / PasswordWindow): nhãn + ô nhập xếp dọc, dòng lỗi, nút chính + Hủy.
/// Dùng cho các form ngắn (lớp, học sinh, khối, thêm nhanh).
/// </summary>
public sealed class FormDialog : Wpf.Ui.Controls.FluentWindow
{
    private readonly StackPanel _fields = new();
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private Control? _firstInput;

    /// <param name="enterConfirms">Đặt false khi nút chính gửi tới máy học sinh, để gõ Enter không gửi nhầm.</param>
    public FormDialog(Window? owner, string title, string okText, double width = 480, bool enterConfirms = true)
    {
        Owner = owner;
        Title = title;
        Width = width;
        MinHeight = 0;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        FontSize = 15;
        ExtendsContentIntoTitleBar = true;
        WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.Mica;
        WindowCornerPreference = Wpf.Ui.Controls.WindowCornerPreference.Round;
        _error.SetResourceReference(StyleProperty, "ErrorText");

        var panel = new StackPanel { Margin = new Thickness(20, 0, 20, 20) };
        panel.Children.Add(_fields);
        panel.Children.Add(_error);
        var ok = new Wpf.Ui.Controls.Button { Content = okText, Style = (Style)System.Windows.Application.Current.FindResource("PrimaryButton"), MinWidth = 96, IsDefault = enterConfirms };
        ok.Click += (_, _) =>
        {
            string? error = Validate?.Invoke();
            if (error is not null) { _error.Text = error; return; }
            DialogResult = true;
        };
        var cancel = new Button { Content = "Hủy", IsCancel = true };
        cancel.SetResourceReference(StyleProperty, "DialogButton");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);

        var root = new DockPanel();
        var bar = new Wpf.Ui.Controls.TitleBar { Title = title, ShowMaximize = false, ShowMinimize = false };
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(panel);
        Content = root;
        Loaded += (_, _) => _firstInput?.Focus();
    }

    /// <summary>Kiểm tra khi bấm nút chính: trả lỗi để giữ hộp thoại mở.</summary>
    public Func<string?>? Validate { get; set; }

    public void AddText(string text, bool hint = false)
    {
        var tb = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        if (hint) tb.SetResourceReference(StyleProperty, "HintText");
        _fields.Children.Add(tb);
    }

    private void Label(string label) =>
        _fields.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 4) });

    public Wpf.Ui.Controls.TextBox AddTextBox(string label, string? value, string? placeholder = null, int maxLength = 100)
    {
        Label(label);
        var box = new Wpf.Ui.Controls.TextBox { Text = value ?? "", PlaceholderText = placeholder ?? "", MaxLength = maxLength };
        System.Windows.Automation.AutomationProperties.SetName(box, label);
        _fields.Children.Add(box);
        _firstInput ??= box;
        return box;
    }

    public TextBox AddMultiline(string label, string? value, double height = 220)
    {
        Label(label);
        var box = new TextBox
        {
            Text = value ?? "", AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.NoWrap, Height = height,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 13,
        };
        System.Windows.Automation.AutomationProperties.SetName(box, label);
        _fields.Children.Add(box);
        _firstInput ??= box;
        return box;
    }

    public ComboBox AddCombo(string label, IEnumerable<string> items, string? value, bool editable)
    {
        Label(label);
        var combo = new ComboBox { IsEditable = editable };
        foreach (var i in items) combo.Items.Add(i);
        if (editable) combo.Text = value ?? "";
        else combo.SelectedItem = value is not null && combo.Items.Contains(value) ? value : combo.Items.Count > 0 ? combo.Items[0] : null;
        System.Windows.Automation.AutomationProperties.SetName(combo, label);
        _fields.Children.Add(combo);
        _firstInput ??= combo;
        return combo;
    }

    /// <summary>Hai ô cạnh nhau (vd. Ngày sinh | Giới tính).</summary>
    public (T1 Left, T2 Right) AddPair<T1, T2>(string leftLabel, T1 left, string rightLabel, T2 right) where T1 : FrameworkElement where T2 : FrameworkElement
    {
        var grid = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        StackPanel Col(string label, FrameworkElement el, int column)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
            sp.Children.Add(el);
            System.Windows.Automation.AutomationProperties.SetName(el, label);
            Grid.SetColumn(sp, column);
            return sp;
        }
        grid.Children.Add(Col(leftLabel, left, 0));
        grid.Children.Add(Col(rightLabel, right, 2));
        _fields.Children.Add(grid);
        if (left is Control c) _firstInput ??= c;
        return (left, right);
    }

    /// <summary>Thêm một khối tự dựng (vd. ô chọn hạn nộp). <paramref name="focus"/> nhận con trỏ khi mở.</summary>
    public void AddElement(FrameworkElement element, Control? focus = null)
    {
        _fields.Children.Add(element);
        _firstInput ??= focus;
    }

    public void ShowError(string text) => _error.Text = text;
}
