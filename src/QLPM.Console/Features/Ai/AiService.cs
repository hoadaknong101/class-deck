using System.Net.Http;
using QLPM.Core.Ai;
using QLPM.Core.Config;

namespace QLPM.Console.Features.Ai;

/// <summary>
/// Điểm truy cập AI duy nhất của Console: đọc/lưu thiết lập (teacher.json + key mã hóa), tạo client cho chat, bài giảng,
/// gợi ý bảo trì. Các trang không tự đọc thiết lập hay key.
/// </summary>
public sealed class AiService(TeacherSettings settings, Action saveSettings, AiKeyStore keys)
{
    /// <summary>Một HttpClient cho cả ứng dụng; tạo bài giảng dài có thể mất vài phút.</summary>
    public static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };

    public event Action? Changed;

    /// <summary>Bản sao thiết lập hiện tại (sửa thoải mái, chỉ có hiệu lực khi <see cref="Save"/>).</summary>
    public AiSettings Current => settings.Ai.Clone();
    public bool HasBedrockKey => keys.HasKey;
    public bool Enabled => settings.Ai.Provider != AiProviders.None && settings.Ai.Model is not null;

    public string Describe() => settings.Ai.Provider switch
    {
        AiProviders.Ollama => $"Ollama · {settings.Ai.Model ?? "chưa chọn mô hình"}",
        AiProviders.Bedrock => $"Bedrock {settings.Ai.BedrockRegion} · {settings.Ai.Model ?? "chưa chọn mô hình"}",
        _ => "Chưa bật",
    };

    /// <summary>Client + mô hình theo thiết lập đã lưu; <see cref="AiException"/> nếu chưa thiết lập xong.</summary>
    public (IAiClient Client, string Model) CreateReady() => AiClientFactory.CreateReady(settings.Ai, keys.Load(), Http);

    /// <summary>Client cho bản nháp trong trang Cài đặt (thử/tải mô hình trước khi lưu). <paramref name="newKey"/> null = key đã lưu.</summary>
    public IAiClient CreateDraft(AiSettings draft, string? newKey) =>
        AiClientFactory.Create(draft, string.IsNullOrWhiteSpace(newKey) ? keys.Load() : newKey, Http);

    /// <param name="newKey">null = giữ key cũ; "" = xóa key.</param>
    public void Save(AiSettings draft, string? newKey)
    {
        if (!AiProviders.IsValid(draft.Provider)) throw new ArgumentException("bad-provider");
        if (newKey is not null) keys.Save(newKey);
        settings.Ai = draft.Clone();
        saveSettings();
        Changed?.Invoke();
    }
}
