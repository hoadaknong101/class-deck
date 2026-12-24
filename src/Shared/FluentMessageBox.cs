using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;
using MessageBoxResult = System.Windows.MessageBoxResult;
using Orientation = System.Windows.Controls.Orientation;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;
using TextBlock = System.Windows.Controls.TextBlock;

namespace QLPM.Ui;

/// <summary>
/// Hộp thoại thông báo / xác nhận kiểu Fluent, dùng chung cho Console và máy học sinh thay cho MessageBox mặc định của Windows.
/// Theo giao diện sáng/tối của ứng dụng (màu lấy từ tài nguyên WPF-UI). Bố cục: ô icon màu, nội dung, danh sách chi tiết
/// (cuộn được, mỗi mục một dòng), hàng nút bên phải trên dải nền riêng. Esc = Hủy/Không, Enter = nút mặc định.
/// </summary>
public sealed class FluentMessageBox : Wpf.Ui.Controls.FluentWindow
{
    private MessageBoxResult _result;
    private readonly MessageBoxResult _closeResult;
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };

    /// <summary>Kiểu nút chính: thường (xanh dương), xóa (đỏ) hoặc thêm (xanh lá).</summary>
    public enum Kind { Primary, Danger, Success }

    private FluentMessageBox(Window? owner, string caption, string text, MessageBoxImage image, IReadOnlyList<string>? details, MessageBoxResult closeResult)
    {
        _closeResult = _result = closeResult;
        owner ??= ActiveOwner();
        if (owner is not null && owner.IsVisible) Owner = owner; else Topmost = true;
        Title = caption;
        Width = 520;
        MinHeight = 0;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = Owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = Owner is null;
        FontSize = 14;
        ExtendsContentIntoTitleBar = true;
        WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.Mica;
        WindowCornerPreference = Wpf.Ui.Controls.WindowCornerPreference.Round;

        // Ô icon theo loại thông báo
        var (symbol, color) = image switch
        {
            MessageBoxImage.Error => (SymbolRegular.ErrorCircle24, Color.FromRgb(0xDC, 0x26, 0x26)),
            MessageBoxImage.Warning => (SymbolRegular.Warning24, Color.FromRgb(0xD9, 0x77, 0x06)),
            MessageBoxImage.Question => (SymbolRegular.QuestionCircle24, Color.FromRgb(0x25, 0x63, 0xEB)),
            _ => (SymbolRegular.Info24, Color.FromRgb(0x08, 0x91, 0xB2)),
        };
        var tile = new Border
        {
            Width = 44, Height = 44, CornerRadius = new CornerRadius(10), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 16, 0),
            Background = new SolidColorBrush(Color.FromArgb(0x30, color.R, color.G, color.B)),
            Child = new Wpf.Ui.Controls.SymbolIcon { Symbol = symbol, Filled = true, FontSize = 26, Foreground = new SolidColorBrush(color),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };

        var body = new StackPanel();
        // Đoạn đầu là câu hỏi/ý chính (đậm hơn), các đoạn sau là giải thích
        var paragraphs = text.Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < paragraphs.Length; i++)
        {
            var tb = new TextBlock { Text = paragraphs[i].Trim('\n'), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, i == 0 ? 0 : 10, 0, 0) };
            if (i == 0 && paragraphs.Length > 1) { tb.FontWeight = FontWeights.SemiBold; tb.FontSize = 15; }
            if (i > 0) tb.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            else tb.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            body.Children.Add(tb);
        }
        if (details is { Count: > 0 }) body.Children.Add(DetailList(details));

        var content = new DockPanel { Margin = new Thickness(24, 8, 24, 20) };
        DockPanel.SetDock(tile, Dock.Left);
        content.Children.Add(tile);
        content.Children.Add(new ScrollViewer { Content = body, MaxHeight = 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });

        // Dải nút dưới cùng (như ContentDialog của Windows 11)
        var footer = new Border { Padding = new Thickness(24, 14, 24, 14), BorderThickness = new Thickness(0, 1, 0, 0), Child = _buttons };
        footer.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        footer.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");

        var root = new DockPanel();
        var bar = new Wpf.Ui.Controls.TitleBar { Title = caption, ShowMaximize = false, ShowMinimize = false };
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(bar);
        root.Children.Add(footer);
        root.Children.Add(content);
        Content = root;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { _result = _closeResult; Close(); e.Handled = true; }
        };
        ContentRendered += (_, _) =>
        {
            if (image is MessageBoxImage.Error or MessageBoxImage.Warning) System.Media.SystemSounds.Exclamation.Play();
            else if (image == MessageBoxImage.Question) System.Media.SystemSounds.Question.Play();
        };
    }

    private static FrameworkElement DetailList(IReadOnlyList<string> details)
    {
        var list = new StackPanel();
        for (int i = 0; i < details.Count; i++)
        {
            var row = new Border { Padding = new Thickness(10, 6, 10, 6) };
            if (i % 2 == 1) row.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
            var tb = new TextBlock { Text = details[i], TextWrapping = TextWrapping.Wrap };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            row.Child = tb;
            list.Children.Add(row);
        }
        var box = new Border
        {
            Margin = new Thickness(0, 12, 0, 0), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
            Child = new ScrollViewer { Content = list, MaxHeight = 280, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        };
        box.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        box.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        return box;
    }

    private void AddButton(string text, MessageBoxResult result, Kind? kind, bool isDefault, bool isCancel)
    {
        var button = new Wpf.Ui.Controls.Button { Content = text, MinWidth = 104, Padding = new Thickness(16, 7, 16, 7),
            Margin = new Thickness(_buttons.Children.Count == 0 ? 0 : 8, 0, 0, 0), IsDefault = isDefault, IsCancel = isCancel };
        if (kind is { } k)
        {
            // Kiểu nút theo vai trò có ở App.xaml (Console) và Ui/Theme.xaml (máy HS); thiếu thì dùng màu của WPF-UI
            string key = k switch { Kind.Danger => "DangerButton", Kind.Success => "SuccessButton", _ => "PrimaryButton" };
            if (TryFindResource(key) is Style style) button.Style = style;
            else button.Appearance = k switch
            {
                Kind.Danger => Wpf.Ui.Controls.ControlAppearance.Danger,
                Kind.Success => Wpf.Ui.Controls.ControlAppearance.Success,
                _ => Wpf.Ui.Controls.ControlAppearance.Primary,
            };
        }
        else if (TryFindResource("DialogButton") is Style dialog) button.Style = dialog;
        button.Click += (_, _) => { _result = result; Close(); };
        _buttons.Children.Add(button);
        if (isDefault) Loaded += (_, _) => button.Focus();
    }

    private static Window? ActiveOwner()
    {
        var app = System.Windows.Application.Current;
        if (app is null) return null;
        return app.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w.IsVisible) ?? (app.MainWindow is { IsVisible: true } m ? m : null);
    }

    private MessageBoxResult Run()
    {
        ShowDialog();
        return _result;
    }

    /// <summary>Thay cho MessageBox.Show: cùng tham số, nút tiếng Việt (OK → Đóng/Đồng ý, Yes/No → Có/Không, Cancel → Hủy).</summary>
    public static MessageBoxResult Show(Window? owner, string text, string caption = "QLPM", MessageBoxButton button = MessageBoxButton.OK,
        MessageBoxImage image = MessageBoxImage.Information, MessageBoxResult defaultResult = MessageBoxResult.None)
    {
        MessageBoxResult close = button switch
        {
            MessageBoxButton.OK => MessageBoxResult.OK,
            MessageBoxButton.YesNo => MessageBoxResult.No,
            _ => MessageBoxResult.Cancel,
        };
        var box = new FluentMessageBox(owner, caption, text, image, null, close);
        // Nút mặc định (Enter): theo tham số, không có thì là nút đầu. Nút đầu luôn tô màu chính.
        MessageBoxResult first = button switch
        {
            MessageBoxButton.YesNo or MessageBoxButton.YesNoCancel => MessageBoxResult.Yes,
            _ => MessageBoxResult.OK,
        };
        if (defaultResult == MessageBoxResult.None) defaultResult = first;
        Kind? Primary(MessageBoxResult r) => r == first ? Kind.Primary : null;
        switch (button)
        {
            case MessageBoxButton.OK:
                box.AddButton("Đóng", MessageBoxResult.OK, Kind.Primary, true, true);
                break;
            case MessageBoxButton.OKCancel:
                box.AddButton("Đồng ý", MessageBoxResult.OK, Primary(MessageBoxResult.OK), defaultResult == MessageBoxResult.OK, false);
                box.AddButton("Hủy", MessageBoxResult.Cancel, null, defaultResult == MessageBoxResult.Cancel, true);
                break;
            case MessageBoxButton.YesNo:
                box.AddButton("Có", MessageBoxResult.Yes, Primary(MessageBoxResult.Yes), defaultResult == MessageBoxResult.Yes, false);
                box.AddButton("Không", MessageBoxResult.No, null, defaultResult == MessageBoxResult.No, true);
                break;
            default:
                box.AddButton("Có", MessageBoxResult.Yes, Primary(MessageBoxResult.Yes), defaultResult == MessageBoxResult.Yes, false);
                box.AddButton("Không", MessageBoxResult.No, null, defaultResult == MessageBoxResult.No, false);
                box.AddButton("Hủy", MessageBoxResult.Cancel, null, defaultResult == MessageBoxResult.Cancel, true);
                break;
        }
        return box.Run();
    }

    public static MessageBoxResult Show(string text, string caption = "QLPM", MessageBoxButton button = MessageBoxButton.OK,
        MessageBoxImage image = MessageBoxImage.Information) => Show(null, text, caption, button, image);

    /// <summary>
    /// Hỏi xác nhận với nút hành động có tên riêng (vd. "Xóa" màu đỏ) và nút Hủy. Danh sách chi tiết hiện mỗi mục một dòng.
    /// Với thao tác nguy hiểm, hoặc <paramref name="enterConfirms"/> là false (gửi tới máy học sinh, thu bài), nút mặc định (Enter) là Hủy.
    /// </summary>
    public static bool Confirm(Window? owner, string caption, string text, string confirmText, Kind kind = Kind.Primary,
        IReadOnlyList<string>? details = null, MessageBoxImage image = MessageBoxImage.Question, string cancelText = "Hủy", bool enterConfirms = true)
    {
        var box = new FluentMessageBox(owner, caption, text, image, details, MessageBoxResult.Cancel);
        bool enter = enterConfirms && kind != Kind.Danger;
        box.AddButton(confirmText, MessageBoxResult.OK, kind, enter, false);
        box.AddButton(cancelText, MessageBoxResult.Cancel, null, !enter, true);
        return box.Run() == MessageBoxResult.OK;
    }

    /// <summary>
    /// Hỏi với hai lựa chọn có tên riêng và Hủy. True: lựa chọn đầu, false: lựa chọn sau, null: Hủy. Enter là Hủy,
    /// trừ khi <paramref name="enterFirst"/> (lựa chọn đầu không mất gì và không gửi đi đâu).
    /// </summary>
    public static bool? Choose(Window? owner, string caption, string text, string firstText, string secondText, IReadOnlyList<string>? details = null,
        string cancelText = "Hủy", bool enterFirst = false)
    {
        var box = new FluentMessageBox(owner, caption, text, MessageBoxImage.Question, details, MessageBoxResult.Cancel);
        box.AddButton(firstText, MessageBoxResult.Yes, Kind.Primary, enterFirst, false);
        box.AddButton(secondText, MessageBoxResult.No, null, false, false);
        box.AddButton(cancelText, MessageBoxResult.Cancel, null, !enterFirst, true);
        return box.Run() switch { MessageBoxResult.Yes => true, MessageBoxResult.No => false, _ => null };
    }

    /// <summary>Báo tin kèm danh sách, mỗi mục một dòng.</summary>
    public static void ShowList(Window? owner, string caption, string text, IReadOnlyList<string> details)
    {
        var box = new FluentMessageBox(owner, caption, text, MessageBoxImage.Information, details, MessageBoxResult.OK);
        box.AddButton("Đóng", MessageBoxResult.OK, Kind.Primary, true, true);
        box.Run();
    }
}
