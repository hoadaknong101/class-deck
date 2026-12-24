using System.Windows;
using System.Windows.Controls;
using QLPM.Core.Classroom;
using QLPM.Core.Protocol;

namespace QLPM.Console.Features.Exams;

/// <summary>
/// Bình chọn nhanh: một câu, không đáp án, không giờ, gửi tới các máy đang chọn (hoặc mọi máy trực tuyến).
/// Trước đây nằm chung trang "Thi / Bình chọn"; trang nay dành cho thi theo ca nên bình chọn mở bằng hộp thoại này.
/// </summary>
public sealed class PollWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly QuizPage.IHost _host;
    private readonly Wpf.Ui.Controls.TextBox _title = new() { Text = "Bình chọn", MaxLength = 100 };
    private readonly TextBox _question = new()
    {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Height = 170,
        FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 13,
        Text = "Em hiểu bài hôm nay đến mức nào?\nA. Hiểu hết\nB. Hiểu phần lớn\nC. Còn nhiều chỗ chưa hiểu\n",
    };
    private readonly TextBlock _error = new() { Style = (Style)System.Windows.Application.Current.FindResource("ErrorText"), Margin = new Thickness(0, 8, 0, 0) };
    private readonly Wpf.Ui.Controls.Button _start = new() { Content = "Bắt đầu bình chọn", Style = (Style)System.Windows.Application.Current.FindResource("PrimaryButton") };

    /// <summary>Mã bình chọn đã mở (để trang mở cửa sổ theo dõi).</summary>
    public string? StartedId { get; private set; }

    public PollWindow(QuizPage.IHost host)
    {
        _host = host;
        Title = "Bình chọn nhanh";
        Width = 560;
        MinHeight = 0;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ExtendsContentIntoTitleBar = true;
        WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.Mica;
        var cancel = new Button { Content = "Hủy", IsCancel = true, Style = (Style)System.Windows.Application.Current.FindResource("DialogButton") };
        cancel.Click += (_, _) => { DialogResult = false; };
        _start.Click += Start_Click;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(_start);
        buttons.Children.Add(cancel);
        var body = new StackPanel { Margin = new Thickness(22, 4, 22, 20) };
        body.Children.Add(new TextBlock { Text = "Tên bình chọn", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
        body.Children.Add(_title);
        System.Windows.Automation.AutomationProperties.SetName(_title, "Tên bình chọn");
        System.Windows.Automation.AutomationProperties.SetName(_question, "Câu hỏi và các lựa chọn");
        body.Children.Add(new TextBlock { Text = "Câu hỏi và các lựa chọn (A. B. C. …)", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 6) });
        body.Children.Add(_question);
        var hint = new TextBlock
        {
            Text = "Gửi tới các máy đang chọn ở Phòng máy (không chọn máy nào: mọi máy trực tuyến). Không chấm điểm, kết quả hiện ngay.",
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 6, 0, 0),
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        body.Children.Add(hint);
        body.Children.Add(_error);
        body.Children.Add(buttons);
        var root = new DockPanel();
        var bar = new Wpf.Ui.Controls.TitleBar { Title = Title, ShowMaximize = false, ShowMinimize = false };
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(body);
        Content = root;
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        _error.Text = "";
        var parsed = QLPM.Core.Classroom.QuizText.Parse(_question.Text, requireAnswers: false);
        if (parsed.Errors.Count > 0) { _error.Text = string.Join("\n", parsed.Errors.Take(3)); return; }
        if (parsed.Questions.Count != 1) { _error.Text = "Bình chọn chỉ có một câu."; return; }
        var key = parsed.Questions;
        var args = new QuizStartArgs(StreamIds.New(), _title.Text.Trim(), key.Select(q => q.Question).ToList(), QuizModes.Poll, 0, false, false, false);
        if (args.Validate() is { } error) { _error.Text = error == "bad-title" ? "Hãy đặt tên." : error; return; }
        var machines = _host.QuizTargets();
        if (machines.Count == 0) { _error.Text = "Không có máy nào trực tuyến."; return; }
        _start.IsEnabled = false;
        try
        {
            int ok = await _host.StartQuizAsync(args, key, machines);
            if (ok == 0) { _error.Text = "Không máy nào mở được bình chọn (xem nhật ký)."; return; }
            StartedId = args.Id;
            DialogResult = true;
        }
        finally { _start.IsEnabled = true; }
    }
}
