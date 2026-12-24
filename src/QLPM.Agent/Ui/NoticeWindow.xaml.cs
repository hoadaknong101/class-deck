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

    /// <summary>Nội dung tin nhắn đặt trong một thẻ riêng (giữ xuống dòng) để tách khỏi tiêu đề, giống thẻ tin ở trang chủ HS.</summary>
    private void SetQuote(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var card = new System.Windows.Controls.Border
        {
            CornerRadius = new System.Windows.CornerRadius(8), BorderThickness = new System.Windows.Thickness(1),
            Padding = new System.Windows.Thickness(14, 12, 14, 12), Margin = new System.Windows.Thickness(0, 12, 0, 0),
            Child = new System.Windows.Controls.ScrollViewer
            {
                MaxHeight = 320, VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
                Content = new WpfTextBlock { Text = text.Trim(), TextWrapping = System.Windows.TextWrapping.Wrap, FontSize = 15 },
            },
        };
        card.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "ControlFillColorDefaultBrush");
        card.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        Details.Children.Insert(0, card);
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
            IsDefault = primary,
        };
        if (primary) button.Style = (System.Windows.Style)FindResource("PrimaryButton");
        if (icon is { } s) button.Icon = new Wpf.Ui.Controls.SymbolIcon(s);
        button.Click += (_, _) => onClick();
        Buttons.Children.Add(button);
        return button;
    }

    private void AddCloseButton() => AddButton("Đóng", null, primary: Buttons.Children.Count == 0, Close).IsCancel = true;

    /// <summary>Tin nhắn từ GV. Link KHÔNG tự mở: học sinh bấm nút mới mở trong trình duyệt.</summary>
    public static NoticeWindow ForMessage(MessageArgs message)
    {
        var w = new NoticeWindow("Tin nhắn từ giáo viên", SymbolRegular.Chat24, MediaColor.FromRgb(0x08, 0x91, 0xB2), "Giáo viên nhắn cho bạn");
        w.SetBody($"Lúc {DateTime.Now:HH:mm} · tin nhắn cũng được lưu ở mục Tin nhắn trên cửa sổ QLPM Học sinh.");
        w.Body.Style = (System.Windows.Style)w.FindResource("HintText");
        w.SetQuote(message.Text);
        if (MessageArgs.IsSafeUrl(message.Url))
        {
            w.AddDetail("Liên kết: " + message.Url!);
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

    /// <summary>GV vừa giao bài: tiêu đề, hướng dẫn, file kèm, hạn nộp, chọn tên trong danh sách lớp; mở thư mục bài hoặc nộp bài.</summary>
    public static NoticeWindow ForAssignment(ReceivedAssignment assignment, AgentClient client, Action<ReceivedAssignment> openSubmit)
    {
        var args = assignment.Args;
        var w = new NoticeWindow("Bài tập mới từ giáo viên", SymbolRegular.BookOpen24, MediaColor.FromRgb(0x25, 0x63, 0xEB), args.Title);
        w.SetBody(args.Instructions);
        w.AddDetail(args.Files.Count == 0 ? "Không kèm file." : $"{args.Files.Count} file: " + string.Join(", ", args.Files.Select(f => f.Name)));
        w.AddDetail("Thư mục bài: " + assignment.Folder);
        if (args.Due is { } due) w.AddDetail($"Hạn nộp: {due.ToLocalTime():HH:mm dd/MM}", "ErrorText");
        if (args.Roster is { Count: > 0 })
        {
            w.Details.Children.Add(new WpfTextBlock { Text = "Họ tên của em", Style = (System.Windows.Style)w.FindResource("FieldLabel") });
            var names = new NamePicker();
            names.Show(args.Roster, assignment.Submitters ?? []);
            names.Changed += () => { if (names.Problem is null) client.SetAssignmentNames(args.Id, names.People); };
            w.Details.Children.Add(names);
        }
        w.AddButton("Nộp bài…", SymbolRegular.ArrowUpload24, primary: true, () => { w.Close(); openSubmit(assignment); });
        w.AddButton("Mở thư mục bài", SymbolRegular.FolderOpen24, primary: false, () => FolderOpener.Open(assignment.Folder));
        w.AddCloseButton();
        return w;
    }

    /// <summary>GV vừa gửi tệp: danh sách tệp, nút mở thư mục.</summary>
    public static NoticeWindow ForFiles(PushedFiles pushed)
    {
        var w = new NoticeWindow("Tệp từ giáo viên", SymbolRegular.DocumentArrowRight24, MediaColor.FromRgb(0x16, 0xA3, 0x4A),
            $"Giáo viên đã gửi {pushed.Paths.Count} tệp cho bạn");
        w.SetBody(pushed.Args.Note);
        foreach (var path in pushed.Paths.Take(8)) w.AddDetail("• " + Path.GetFileName(path));
        if (pushed.Paths.Count > 8) w.AddDetail($"… và {pushed.Paths.Count - 8} tệp khác");
        w.AddDetail("Lưu tại: " + pushed.Folder);
        w.AddButton("Mở thư mục", SymbolRegular.FolderOpen24, primary: true, () => { FolderOpener.Open(pushed.Folder); w.Close(); });
        w.AddCloseButton();
        w.ContentRendered += (_, _) => System.Media.SystemSounds.Asterisk.Play();
        return w;
    }

    /// <summary>GV gọi ngẫu nhiên trúng máy này: hộp nổi bật, tự đóng sau 30 giây.</summary>
    public static NoticeWindow ForSpotlight(QLPM.Core.Classroom.SpotlightArgs args)
    {
        var w = new NoticeWindow("Giáo viên gọi bạn", SymbolRegular.Star24, MediaColor.FromRgb(0xD9, 0x77, 0x06), "Giáo viên gọi bạn!");
        w.SetBody(string.IsNullOrWhiteSpace(args.Text) ? "Bạn được chọn ngẫu nhiên. Hãy chuẩn bị trả lời câu hỏi của giáo viên." : args.Text);
        w.Heading.FontSize = 26;
        w.AddButton("Em sẵn sàng", SymbolRegular.HandWave24, primary: true, w.Close).IsCancel = true;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        timer.Tick += (_, _) => { timer.Stop(); w.Close(); };
        w.ContentRendered += (_, _) => { System.Media.SystemSounds.Exclamation.Play(); timer.Start(); };
        w.Closed += (_, _) => timer.Stop();
        return w;
    }
}
