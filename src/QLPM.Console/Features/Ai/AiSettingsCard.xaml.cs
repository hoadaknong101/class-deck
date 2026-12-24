using System.Windows;
using System.Windows.Controls;
using QLPM.Console.Common;
using QLPM.Core.Ai;

namespace QLPM.Console.Features.Ai;

/// <summary>Thẻ "Trợ lý AI" trong trang Cài đặt. Sửa trên bản nháp; chỉ ghi khi bấm Lưu.</summary>
public partial class AiSettingsCard : UserControl
{
    private AiService? _ai;
    private bool _loading;
    private bool _clearKey;

    public AiSettingsCard() => InitializeComponent();

    public void Attach(AiService ai)
    {
        _ai = ai;
        LoadFrom(ai.Current);
    }

    private void LoadFrom(AiSettings s)
    {
        _loading = true;
        (s.Provider switch { AiProviders.Ollama => OllamaRadio, AiProviders.Bedrock => BedrockRadio, _ => NoneRadio }).IsChecked = true;
        OllamaUrlInput.Text = s.OllamaUrl;
        RegionBox.Text = s.BedrockRegion;
        ModelBox.ItemsSource = null;
        ModelBox.Text = s.Model ?? "";
        KeyInput.Clear();
        _clearKey = false;
        _loading = false;
        Refresh();
        CurrentText.Text = "Đang dùng: " + _ai!.Describe();
    }

    private string Provider => OllamaRadio.IsChecked == true ? AiProviders.Ollama : BedrockRadio.IsChecked == true ? AiProviders.Bedrock : AiProviders.None;

    private void Provider_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || _ai is null) return;
        // Đổi nhà cung cấp: mô hình đã chọn của bên kia không dùng được
        var saved = _ai.Current;
        ModelBox.ItemsSource = null;
        ModelBox.Text = Provider == AiProviders.Ollama ? saved.OllamaModel : Provider == AiProviders.Bedrock ? saved.BedrockModel : "";
        StatusText.Text = "";
        Refresh();
    }

    private void Refresh()
    {
        if (OllamaPanel is null) return;
        string p = Provider;
        OllamaPanel.Visibility = p == AiProviders.Ollama ? Visibility.Visible : Visibility.Collapsed;
        BedrockPanel.Visibility = p == AiProviders.Bedrock ? Visibility.Visible : Visibility.Collapsed;
        ModelPanel.Visibility = p == AiProviders.None ? Visibility.Collapsed : Visibility.Visible;
        TestButton.Allow(p != AiProviders.None, "Chọn nhà cung cấp AI trước.");
        bool hasKey = _ai?.HasBedrockKey == true && !_clearKey;
        KeyHint.Text = hasKey
            ? "Đã lưu một key (mã hóa theo tài khoản Windows này). Để trống nếu không đổi."
            : "Tạo key trong AWS Console > Amazon Bedrock > API keys. Key ngắn hạn hết hạn sau tối đa 12 giờ; dùng lâu dài thì tạo key dài hạn có ngày hết hạn.";
        ClearKeyButton.Allow(hasKey, "Chưa lưu key nào.");
    }

    private AiSettings Draft()
    {
        var d = _ai!.Current;
        d.Provider = Provider;
        d.OllamaUrl = OllamaUrlInput.Text.Trim();
        d.BedrockRegion = RegionBox.Text.Trim();
        string model = ModelBox.SelectedItem is AiModelInfo m ? m.Id : ModelBox.Text.Trim();
        if (d.Provider == AiProviders.Ollama) d.OllamaModel = model;
        else if (d.Provider == AiProviders.Bedrock) d.BedrockModel = model;
        return d;
    }

    /// <summary>null = giữ key đã lưu, "" = xóa, khác = key mới.</summary>
    private string? NewKey => _clearKey && KeyInput.Password.Length == 0 ? "" : KeyInput.Password.Length > 0 ? KeyInput.Password.Trim() : null;

    private void ClearKey_Click(object sender, RoutedEventArgs e)
    {
        _clearKey = true;
        KeyInput.Clear();
        StatusText.Text = "Key sẽ bị xóa khi bấm Lưu.";
        Refresh();
    }

    private async void LoadModels_Click(object sender, RoutedEventArgs e)
    {
        if (_ai is null) return;
        string current = ModelBox.SelectedItem is AiModelInfo m ? m.Id : ModelBox.Text.Trim();
        await RunAsync(LoadModelsButton, "Đang tải danh sách mô hình…", async ct =>
        {
            var client = _ai.CreateDraft(Draft(), NewKey);
            var models = await client.ListModelsAsync(ct);
            ModelBox.ItemsSource = models;
            ModelBox.SelectedItem = models.FirstOrDefault(x => x.Id == current);
            if (ModelBox.SelectedItem is null) ModelBox.Text = current;
            return models.Count == 0
                ? Provider == AiProviders.Ollama ? "Ollama chưa có mô hình nào. Chạy: ollama pull qwen2.5:7b" : "Vùng này không có mô hình chữ nào dùng được."
                : $"Có {models.Count} mô hình. Chọn một mô hình rồi bấm Lưu.";
        });
    }

    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        if (_ai is null) return;
        var draft = Draft();
        if (draft.Model is not { } model) { StatusText.Text = "Chọn mô hình trước."; return; }
        await RunAsync(TestButton, "Đang hỏi thử…", async ct =>
        {
            var client = _ai.CreateDraft(draft, NewKey);
            var reply = await client.CompleteAsync(new AiRequest(model, null, [ChatMessage.User("Chào bạn, hãy giới thiệu bản thân trong một câu tiếng Việt.")], 200), ct);
            return "AI trả lời: " + reply.Text.Trim();
        });
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_ai is null) return;
        var draft = Draft();
        if (draft.Provider == AiProviders.Bedrock && !BedrockClient.IsValidRegion(draft.BedrockRegion))
        {
            StatusText.Text = "Vùng AWS không hợp lệ (vd. us-east-1).";
            return;
        }
        if (draft.Provider == AiProviders.Bedrock && !_ai.HasBedrockKey && string.IsNullOrEmpty(NewKey))
        {
            StatusText.Text = "Nhập API key Bedrock.";
            return;
        }
        try
        {
            _ai.Save(draft, NewKey);
            LoadFrom(_ai.Current);
            StatusText.Text = draft.Provider != AiProviders.None && draft.Model is null
                ? "Đã lưu. Còn thiếu: chọn mô hình (bấm Tải danh sách mô hình)."
                : "Đã lưu.";
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            StatusText.Text = "Không lưu được: " + ex.Message;
        }
    }

    private async Task RunAsync(Button button, string busy, Func<CancellationToken, Task<string>> work)
    {
        button.IsEnabled = false;
        StatusText.Text = busy;
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try { StatusText.Text = await work(cts.Token); }
        catch (AiException ex) { StatusText.Text = ex.Message; }
        catch (OperationCanceledException) { StatusText.Text = "Quá thời gian chờ."; }
        catch (Exception ex) { StatusText.Text = "Lỗi: " + ex.Message; }
        finally { button.IsEnabled = true; }
    }
}
