using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using QLPM.Core.Ai;

namespace QLPM.Console.Features.Ai;

/// <summary>
/// Trang "Trò chuyện với AI" trong cửa sổ chính. Một <see cref="ChatSession"/> trong bộ nhớ, sống cùng trang: chuyển sang
/// trang khác vẫn giữ, tắt Console hoặc bấm "Cuộc trò chuyện mới" là mất. Mỗi lượt gửi bằng AI đang cài đặt.
/// </summary>
public partial class ChatPage : QLPM.Console.Shell.HostedPage
{
    private readonly AiService _ai;
    private readonly Action _openSettings;
    private readonly ChatSession _session = new();
    private readonly ObservableCollection<AiAttachment> _attachments = [];
    private CancellationTokenSource? _busy;

    public ChatPage(AiService ai, Action openSettings)
    {
        InitializeComponent();
        _ai = ai;
        _openSettings = openSettings;
        AttachmentList.ItemsSource = _attachments;
        _ai.Changed += RefreshHeader;
        RefreshHeader();
        Loaded += (_, _) => Input.Focus();
        Closed += (_, _) =>
        {
            _ai.Changed -= RefreshHeader;
            _busy?.Cancel();
        };
    }

    /// <summary>Dòng đầu trang: AI đang dùng và nội dung có rời máy hay không. Gọi lại khi đổi Cài đặt.</summary>
    private void RefreshHeader()
    {
        var settings = _ai.Current;
        if (!_ai.Enabled)
        {
            ModelText.Text = "Chưa bật Trợ lý AI";
            PrivacyText.Text = "Chọn Ollama (chạy trên máy này) hoặc Amazon Bedrock trong Cài đặt, rồi chọn mô hình.";
            SettingsButton.Appearance = Wpf.Ui.Controls.ControlAppearance.Primary;
            return;
        }
        ModelText.Text = _ai.Describe();
        PrivacyText.Text = settings.Provider == AiProviders.Bedrock
            ? "Nội dung và file đính kèm được gửi lên máy chủ AI bên ngoài (AWS). Không nhập thông tin cá nhân của học sinh."
            : "AI chạy trên máy này: nội dung không rời máy.";
        SettingsButton.Appearance = Wpf.Ui.Controls.ControlAppearance.Secondary;
    }

    private void Settings_Click(object sender, RoutedEventArgs e) => _openSettings();

    private void Input_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            Send_Click(sender, e);
        }
    }

    private async void Send_Click(object sender, RoutedEventArgs e)
    {
        if (_busy is not null) return;
        string text = Input.Text.Trim();
        if (text.Length == 0 && _attachments.Count == 0) return;
        var files = _attachments.ToList();
        AddBubble(ChatRole.User, text, files.Select(f => f.FileName).ToList());
        Input.Clear();
        _attachments.Clear();
        var thinking = AddNote("AI đang trả lời…");
        SetBusy(true);
        try
        {
            var (client, model) = _ai.CreateReady();
            var reply = await _session.SendAsync(client, model, text, files, _busy!.Token);
            MessagesPanel.Children.Remove(thinking);
            AddBubble(ChatRole.Assistant, reply.Text, []);
            if (reply.Truncated) AddNote("Câu trả lời bị cắt vì quá dài. Gõ \"viết tiếp\" để AI viết phần còn lại.");
        }
        catch (Exception ex)
        {
            // async void: mọi lỗi phải dừng ở đây, không được làm sập Console.
            MessagesPanel.Children.Remove(thinking);
            AddNote(ex is OperationCanceledException ? "Đã dừng." : "Lỗi: " + ex.Message, error: ex is not OperationCanceledException);
            // Gửi lỗi: trả lại nội dung để sửa/gửi lại (lượt hỏi không được giữ trong cuộc trò chuyện).
            if (Input.Text.Length == 0) Input.Text = text;
            foreach (var f in files) _attachments.Add(f);
        }
        finally
        {
            SetBusy(false);
            Input.Focus();
        }
    }

    private void SetBusy(bool busy)
    {
        if (busy) _busy = new CancellationTokenSource();
        else { _busy?.Dispose(); _busy = null; }
        SendButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        StopButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        AttachButton.IsEnabled = !busy;
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => _busy?.Cancel();

    private void New_Click(object sender, RoutedEventArgs e)
    {
        _busy?.Cancel();
        _session.Clear();
        MessagesPanel.Children.Clear();
        _attachments.Clear();
        EmptyText.Visibility = Visibility.Visible;
        Input.Focus();
    }

    private void Attach_Click(object sender, RoutedEventArgs e)
    {
        var picked = AttachmentPicker.Pick(OwnerWindow, out var errors);
        foreach (var a in picked)
        {
            if (_attachments.Count >= ChatSession.MaxAttachmentsPerTurn) { errors.Add($"Mỗi lượt tối đa {ChatSession.MaxAttachmentsPerTurn} file."); break; }
            _attachments.Add(a);
        }
        if (errors.Count > 0) AddNote(string.Join("\n", errors.Distinct()), error: true);
    }

    private void RemoveAttachment_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: AiAttachment a }) _attachments.Remove(a);
    }

    private void AddBubble(ChatRole role, string text, IReadOnlyList<string> files)
    {
        EmptyText.Visibility = Visibility.Collapsed;
        bool user = role == ChatRole.User;
        var body = new TextBox
        {
            Text = files.Count == 0 ? text : (text.Length > 0 ? text + "\n" : "") + "Đính kèm: " + string.Join(", ", files),
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            Padding = new Thickness(0), FontSize = 15,
            // Kiểu trống: bỏ khung/nền của TextBox Fluent, chỉ giữ chữ chọn được để sao chép từng đoạn.
            Style = new Style(typeof(TextBox)), CaretBrush = Brushes.Transparent,
        };
        body.SetResourceReference(TextBox.ForegroundProperty, "TextFillColorPrimaryBrush");
        UIElement content = body;
        if (!user)
        {
            var copy = new Button { Content = "Sao chép", FontSize = 12, Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            copy.Click += (_, _) =>
            {
                try { Clipboard.SetText(text); }
                catch (System.Runtime.InteropServices.COMException) { /* bộ nhớ tạm đang bị ứng dụng khác giữ */ }
            };
            content = new StackPanel { Children = { body, copy } };
        }
        var bubble = new Border
        {
            Child = content, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(user ? 80 : 0, 6, user ? 0 : 80, 6),
            HorizontalAlignment = user ? HorizontalAlignment.Right : HorizontalAlignment.Left,
        };
        bubble.SetResourceReference(Border.BackgroundProperty, user ? "SystemFillColorAttentionBackgroundBrush" : "CardBackgroundFillColorDefaultBrush");
        MessagesPanel.Children.Add(bubble);
        Scroller.ScrollToEnd();
    }

    private TextBlock AddNote(string text, bool error = false)
    {
        EmptyText.Visibility = Visibility.Collapsed;
        var note = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 4, 4, 4), FontStyle = FontStyles.Italic };
        note.SetResourceReference(TextBlock.ForegroundProperty, error ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush");
        MessagesPanel.Children.Add(note);
        Scroller.ScrollToEnd();
        return note;
    }
}
