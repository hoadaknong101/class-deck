using System.Windows;
using QLPM.Core.Protocol;

namespace QLPM.Console.Features.Classroom;

public partial class SendMessageWindow : Wpf.Ui.Controls.FluentWindow
{
    public SendMessageWindow(int selectedOnlineCount)
    {
        InitializeComponent();
        SelectedOnly.Content = $"Máy đang chọn ({selectedOnlineCount} máy trực tuyến)";
        SelectedOnly.IsEnabled = selectedOnlineCount > 0;
        (selectedOnlineCount > 0 ? SelectedOnly : AllMachines).IsChecked = true;
        Loaded += (_, _) => BodyInput.Focus();
    }

    public MessageArgs? Result { get; private set; }
    public bool ToAll => AllMachines.IsChecked == true;

    private void Send_Click(object sender, RoutedEventArgs e)
    {
        string? url = string.IsNullOrWhiteSpace(UrlInput.Text) ? null : UrlInput.Text.Trim();
        if (url is not null && !url.Contains("://")) url = "https://" + url;
        var args = new MessageArgs(BodyInput.Text.Trim(), url);
        string? error = args.Validate();
        if (error is not null)
        {
            ErrorText.Text = error switch
            {
                "empty-message" => "Nhập nội dung hoặc liên kết.",
                "bad-url" => "Liên kết phải bắt đầu bằng http:// hoặc https://.",
                "text-too-long" => "Nội dung quá dài (tối đa 2000 ký tự).",
                _ => error,
            };
            return;
        }
        Result = args;
        DialogResult = true;
    }
}
