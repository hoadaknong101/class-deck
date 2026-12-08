namespace QLPM.Core.Ai;

/// <summary>Nhà cung cấp AI do GV chọn trong Cài đặt.</summary>
public static class AiProviders
{
    public const string None = "none";
    /// <summary>Máy chủ Ollama chạy trên chính máy GV: dữ liệu không rời máy.</summary>
    public const string Ollama = "ollama";
    /// <summary>Amazon Bedrock bằng API key: dữ liệu gửi lên AWS.</summary>
    public const string Bedrock = "bedrock";

    public static bool IsValid(string? p) => p is None or Ollama or Bedrock;
}

public enum ChatRole { User, Assistant }

/// <summary>Tệp đính kèm một lượt hỏi: tài liệu (pdf, docx…) hoặc ảnh.</summary>
public sealed record AiAttachment(string FileName, byte[] Bytes)
{
    public string Extension => Path.GetExtension(FileName).TrimStart('.').ToLowerInvariant();
}

public sealed record ChatMessage(ChatRole Role, string Text, IReadOnlyList<AiAttachment>? Attachments = null)
{
    public static ChatMessage User(string text, IReadOnlyList<AiAttachment>? attachments = null) => new(ChatRole.User, text, attachments);
    public static ChatMessage Assistant(string text) => new(ChatRole.Assistant, text);
}

/// <summary>Một mô hình chọn được. <see cref="Id"/> là thứ gửi đi (Bedrock: model id hoặc inference profile id).</summary>
public sealed record AiModelInfo(string Id, string Name, string? Detail = null)
{
    public override string ToString() => Detail is null ? Name : $"{Name}  ({Detail})";
}

public sealed record AiRequest(string Model, string? System, IReadOnlyList<ChatMessage> Messages, int MaxTokens = 4096, double? Temperature = null);

/// <param name="Truncated">Mô hình dừng vì hết giới hạn độ dài: câu trả lời bị cắt.</param>
public sealed record AiReply(string Text, bool Truncated);

/// <summary>Lỗi có thông báo tiếng Việt cho GV (sai key, sai vùng, mô hình không dùng được…).</summary>
public sealed class AiException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Một nhà cung cấp AI. Mọi chức năng (chat, tạo bài giảng, gợi ý bảo trì) chỉ dùng giao diện này.</summary>
public interface IAiClient
{
    string Provider { get; }
    /// <summary>Dữ liệu có rời máy GV không (để Console nhắc GV trước khi gửi).</summary>
    bool SendsDataOffMachine { get; }
    Task<IReadOnlyList<AiModelInfo>> ListModelsAsync(CancellationToken ct);
    Task<AiReply> CompleteAsync(AiRequest request, CancellationToken ct);
}
