using System.Security.Cryptography;
using System.Text;

namespace QLPM.Core.Ai;

/// <summary>Thiết lập AI trong teacher.json (không chứa API key: key nằm trong <see cref="AiKeyStore"/>).</summary>
public sealed class AiSettings
{
    public string Provider { get; set; } = AiProviders.None;
    public string OllamaUrl { get; set; } = OllamaClient.DefaultUrl;
    public string OllamaModel { get; set; } = "";
    public string BedrockRegion { get; set; } = "us-east-1";
    public string BedrockModel { get; set; } = "";

    public string? Model => Provider switch
    {
        AiProviders.Ollama => NullIfEmpty(OllamaModel),
        AiProviders.Bedrock => NullIfEmpty(BedrockModel),
        _ => null,
    };

    public AiSettings Clone() => (AiSettings)MemberwiseClone();

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>
/// API key Bedrock của GV, mã hóa DPAPI theo tài khoản Windows (chỉ đúng người dùng trên đúng máy mở được), để key không
/// nằm dạng chữ trong teacher.json hay bản sao lưu.
/// </summary>
public sealed class AiKeyStore(string path)
{
    private static readonly byte[] Entropy = "QLPM.Ai.BedrockKey.v1"u8.ToArray();

    public static string DefaultPath => Path.Combine(QlpmPaths.UserDataDir, "bedrock-key.bin");

    public bool HasKey => File.Exists(path);

    public string? Load()
    {
        try
        {
            return File.Exists(path) ? Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser)) : null;
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>null/rỗng = xóa key.</summary>
    public void Save(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            File.Delete(path);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllBytes(path + ".tmp", ProtectedData.Protect(Encoding.UTF8.GetBytes(key.Trim()), Entropy, DataProtectionScope.CurrentUser));
        File.Move(path + ".tmp", path, overwrite: true);
    }
}

/// <summary>Tạo client theo thiết lập; một chỗ duy nhất biết có những nhà cung cấp nào.</summary>
public static class AiClientFactory
{
    /// <summary>Client theo thiết lập, hoặc <see cref="AiException"/> với lời giải thích nếu chưa thiết lập xong.</summary>
    public static IAiClient Create(AiSettings settings, string? bedrockKey, HttpClient http) => settings.Provider switch
    {
        AiProviders.Ollama => OllamaClient.Create(settings.OllamaUrl, http, out string? error) ?? throw new AiException(error switch
        {
            "not-local" => "Chỉ dùng Ollama chạy trên chính máy này (127.0.0.1 hoặc localhost).",
            _ => "Địa chỉ Ollama không hợp lệ (vd. " + OllamaClient.DefaultUrl + ").",
        }),
        AiProviders.Bedrock => new BedrockClient(http, settings.BedrockRegion.Trim(), bedrockKey ?? ""),
        _ => throw new AiException("Chưa bật trợ lý AI. Vào Cài đặt > Trợ lý AI để chọn Ollama hoặc Bedrock."),
    };

    /// <summary>Client + mô hình đã chọn, sẵn sàng dùng.</summary>
    public static (IAiClient Client, string Model) CreateReady(AiSettings settings, string? bedrockKey, HttpClient http)
    {
        var client = Create(settings, bedrockKey, http);
        return (client, settings.Model ?? throw new AiException("Chưa chọn mô hình. Vào Cài đặt > Trợ lý AI, bấm Tải danh sách mô hình rồi chọn một mô hình."));
    }
}
