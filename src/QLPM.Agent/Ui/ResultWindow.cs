using System.Windows;
using System.Windows.Controls;
using QLPM.Core.Agent;
using QLPM.Core.Classroom;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;
using WpfButton = Wpf.Ui.Controls.Button;

namespace QLPM.Agent;

/// <summary>
/// Kết quả bài đã chấm. Hiện tên người nhận trước, em bấm Xem mới thấy điểm: người ngồi máy có thể đã đổi.
/// Điểm và nhận xét chỉ ở trong cửa sổ này; file chữa chỉ được chép ra khi em bấm Lưu.
/// </summary>
internal sealed class ResultWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly ReceivedResult _result;
    private readonly StackPanel _body = new() { Margin = new Thickness(24, 4, 24, 24) };
    private readonly ContentControl _host = new() { Focusable = false };

    public ResultWindow(ReceivedResult result)
    {
        _result = result;
        Title = "Kết quả bài";
        Width = 560;
        MinHeight = 0; // kiểu mặc định đặt 320, cửa sổ che trước sẽ trống nửa dưới
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontSize = 14;
        ExtendsContentIntoTitleBar = true;
        WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.Mica;
        WindowCornerPreference = Wpf.Ui.Controls.WindowCornerPreference.Round;

        var root = new DockPanel();
        var bar = new Wpf.Ui.Controls.TitleBar { Title = Title, ShowMaximize = false };
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(_host);
        _host.Content = _body;
        Content = root;
        ShowCover();
    }

    public string AssignmentId => _result.Message.AssignmentId;
    public string DeliveryId => _result.Message.DeliveryId;

    /// <summary>Em bấm "Không phải em".</summary>
    public event Action? Refused;

    private void ShowCover()
    {
        string names = string.Join(" và ", _result.Message.Items.SelectMany(i => i.Names));
        _body.Children.Add(Text($"Kết quả bài \"{_result.Message.Title}\" của {names}", "PageTitle", 20));
        _body.Children.Add(Text("Bấm Xem nếu đây là tên em. Người khác ngồi máy này thì bấm Không phải em.", "HintText", top: 8));
        var buttons = Row();
        var view = new WpfButton { Content = "Xem", MinWidth = 96, Style = (Style)FindResource("PrimaryButton") };
        view.Click += (_, _) => ShowResults();
        var refuse = new WpfButton { Content = "Không phải em", MinWidth = 96, Margin = new Thickness(8, 0, 0, 0) };
        refuse.Click += (_, _) => { Refused?.Invoke(); Close(); };
        buttons.Children.Add(view);
        buttons.Children.Add(refuse);
        _body.Children.Add(buttons);
    }

    /// <summary>Hiện điểm, nhận xét và file chữa của từng mục.</summary>
    internal void ShowResults()
    {
        _body.Children.Clear();
        _host.Content = new ScrollViewer { MaxHeight = 640, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        ((ScrollViewer)_host.Content).Content = _body;
        _body.Children.Add(Text($"Bài \"{_result.Message.Title}\"", "PageTitle", 20));
        for (int i = 0; i < _result.Message.Items.Count; i++)
        {
            var item = _result.Message.Items[i];
            var content = new StackPanel();
            content.Children.Add(Text(string.Join(" và ", item.Names), "CardTitle"));
            if (item.Score is { } score) content.Children.Add(Text($"Điểm: {AssignmentGrading.ScoreText(score)}", "PageTitle", 22, 8));
            if (item.Comment is { Length: > 0 } comment)
            {
                content.Children.Add(Text("Nhận xét", "FieldLabel"));
                // Ô chỉ đọc để em bôi đen chép được
                content.Children.Add(new System.Windows.Controls.TextBox { Text = comment, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontSize = 15, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            }
            if (item.Files.Count > 0) content.Children.Add(Text("File đã chữa", "FieldLabel"));
            for (int f = 0; f < item.Files.Count; f++) content.Children.Add(FileRow(item.Files[f], _result.Paths[i][f]));
            _body.Children.Add(new Border { Style = (Style)FindResource("Card"), Margin = new Thickness(0, 12, 0, 0), Child = content });
        }
        var buttons = Row();
        var close = new WpfButton { Content = "Đóng", MinWidth = 96, IsCancel = true };
        close.Click += (_, _) => Close();
        buttons.Children.Add(close);
        _body.Children.Add(buttons);
    }

    private DockPanel FileRow(AssignmentFile file, string path)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var save = new WpfButton { Content = "Lưu…", Icon = new Wpf.Ui.Controls.SymbolIcon(SymbolRegular.Save24), Margin = new Thickness(8, 0, 0, 0) };
        System.Windows.Automation.AutomationProperties.SetName(save, "Lưu " + file.Name);
        DockPanel.SetDock(save, Dock.Right);
        save.Click += (_, _) => Save(file.Name, path);
        row.Children.Add(save);
        row.Children.Add(new TextBlock { Text = file.Name, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = file.Name, VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    private void Save(string name, string path)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { FileName = name, Filter = "Mọi file (*.*)|*.*", Title = "Lưu file đã chữa" };
        if (dialog.ShowDialog(this) != true) return;
        try { File.Copy(path, dialog.FileName, overwrite: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Ui.FluentMessageBox.Show(this, "Không lưu được file.\n\n" + ex.Message, "Lưu file đã chữa", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static StackPanel Row() => new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };

    private TextBlock Text(string text, string style, double? size = null, double top = 0)
    {
        var block = new TextBlock { Text = text, Style = (Style)FindResource(style), TextWrapping = TextWrapping.Wrap };
        if (size is { } s) block.FontSize = s;
        if (top > 0) block.Margin = new Thickness(0, top, 0, 0);
        return block;
    }
}
