using System.Diagnostics;
using QLPM.Core.Agent;
using QLPM.Core.Protocol;
using MediaColor = System.Windows.Media.Color;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;
using WpfButton = Wpf.Ui.Controls.Button;
using WpfTextBlock = System.Windows.Controls.TextBlock;

namespace QLPM.Agent;

/// <summary>Hộp thông báo của học sinh: tin nhắn từ GV, bài tập mới. Cùng kiểu với hộp thoại Console.</summary>
internal partial class NoticeWindow : Wpf.Ui.Controls.FluentWindow
{
    private NoticeWindow(string title, SymbolRegular symbol, MediaColor color, string heading)
    {
        InitializeComponent();
        Title = title;
        NoticeIcon.Symbol = symbol;
        NoticeIcon.Foreground = new SolidColorBrush(color);
        NoticeTile.Background = new SolidColorBrush(MediaColor.FromArgb(0x38, color.R, color.G, color.B));
        Heading.Text = heading;
    }

    private void SetBody(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        Body.Text = text;
        Body.Visibility = System.Windows.Visibility.Visible;
    }

    private void AddDetail(string text, string style = "HintText")
    {
        Details.Children.Add(new WpfTextBlock { Text = text, Style = (System.Windows.Style)FindResource(style), Margin = new System.Windows.Thickness(0, 2, 0, 0) });
    }

    private WpfButton AddButton(string text, SymbolRegular? icon, bool primary, Action onClick)
    {
        var button = new WpfButton
        {
            Content = text,
            MinWidth = 96,
            Margin = new System.Windows.Thickness(Buttons.Children.Count == 0 ? 0 : 8, 0, 0, 0),
            Appearance = primary ? Wpf.Ui.Controls.ControlAppearance.Primary : Wpf.Ui.Controls.ControlAppearance.Secondary,
            IsDefault = primary,
        };
        if (icon is { } s) button.Icon = new Wpf.Ui.Controls.SymbolIcon(s);
        button.Click += (_, _) => onClick();
        Buttons.Children.Add(button);
        return button;
    }

    private void AddCloseButton() => AddButton("Đóng", null, primary: Buttons.Children.Count == 0, Close).IsCancel = true;

    /// <summary>Tin nhắn từ GV. Link KHÔNG tự mở: học sinh bấm nút mới mở trong trình duyệt.</summary>
    public static NoticeWindow ForMessage(MessageArgs message)
    {
        var w = new NoticeWindow("Tin nhắn từ giáo viên", SymbolRegular.Chat24, MediaColor.FromRgb(0x08, 0x91, 0xB2), "Tin nhắn từ giáo viên");
        w.SetBody(message.Text);
        if (MessageArgs.IsSafeUrl(message.Url))
        {
            w.AddDetail(message.Url!);
            w.AddButton("Mở liên kết", SymbolRegular.Open24, primary: true, () =>
            {
                Process.Start(new ProcessStartInfo(message.Url!) { UseShellExecute = true });
                w.Close();
            });
        }
        w.AddCloseButton();
        w.ContentRendered += (_, _) => System.Media.SystemSounds.Asterisk.Play();
        return w;
    }

    /// <summary>GV vừa giao bài: tiêu đề, hướng dẫn, file kèm, hạn nộp; mở thư mục bài hoặc nộp bài.</summary>
    public static NoticeWindow ForAssignment(ReceivedAssignment assignment, Action<ReceivedAssignment> openSubmit)
    {
        var args = assignment.Args;
        var w = new NoticeWindow("Bài tập mới từ giáo viên", SymbolRegular.BookOpen24, MediaColor.FromRgb(0x25, 0x63, 0xEB), args.Title);
        w.SetBody(args.Instructions);
        w.AddDetail(args.Files.Count == 0 ? "Không kèm file." : $"{args.Files.Count} file: " + string.Join(", ", args.Files.Select(f => f.Name)));
        w.AddDetail("Thư mục bài: " + assignment.Folder);
        if (args.Due is { } due) w.AddDetail($"Hạn nộp: {due.ToLocalTime():HH:mm dd/MM}", "ErrorText");
        w.AddButton("Nộp bài…", SymbolRegular.ArrowUpload24, primary: true, () => { w.Close(); openSubmit(assignment); });
        w.AddButton("Mở thư mục bài", SymbolRegular.FolderOpen24, primary: false, () => FolderOpener.Open(assignment.Folder));
        w.AddCloseButton();
        return w;
    }
}
