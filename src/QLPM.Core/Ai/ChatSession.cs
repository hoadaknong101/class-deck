namespace QLPM.Core.Ai;

/// <summary>
/// Một cuộc trò chuyện chỉ nằm trong bộ nhớ: đóng cửa sổ là mất, không ghi ra đĩa. Giữ lịch sử để gửi kèm mỗi lượt (mô hình
/// không tự nhớ), cắt bớt lượt cũ khi quá dài.
/// </summary>
public sealed class ChatSession(IAiClient client, string model, TimeProvider? time = null)
{
    public const int MaxHistoryChars = 120_000;
    public const int MaxAttachmentsPerTurn = 5;
    public const string SystemPrompt =
        "Bạn là trợ lý cho giáo viên phụ trách phòng máy tính ở trường học Việt Nam. Trả lời bằng tiếng Việt, ngắn gọn, rõ ràng. " +
        "Khi soạn nội dung cho học sinh, dùng ngôn ngữ phù hợp lứa tuổi. Nếu không chắc thì nói là không chắc.";

    private readonly List<ChatMessage> _messages = [];

    public IAiClient Client => client;
    public string Model => model;
    public IReadOnlyList<ChatMessage> Messages => _messages;
    public DateTimeOffset Started { get; } = (time ?? TimeProvider.System).GetUtcNow();

    /// <summary>Gửi một lượt. Lỗi thì lượt hỏi không được giữ lại (gửi lại được).</summary>
    public async Task<AiReply> SendAsync(string text, IReadOnlyList<AiAttachment>? attachments, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text) && attachments is not { Count: > 0 }) throw new AiException("Hãy nhập câu hỏi.");
        if (attachments is { Count: > MaxAttachmentsPerTurn }) throw new AiException($"Mỗi lượt đính kèm tối đa {MaxAttachmentsPerTurn} tệp.");
        var question = ChatMessage.User(text.Trim(), attachments);
        var history = Trim([.. _messages, question]);
        var reply = await client.CompleteAsync(new AiRequest(model, SystemPrompt, history, MaxTokens: 4096), ct).ConfigureAwait(false);
        _messages.Add(question);
        _messages.Add(ChatMessage.Assistant(reply.Text));
        return reply;
    }

    public void Clear() => _messages.Clear();

    /// <summary>
    /// Bỏ lượt cũ nhất (từng cặp hỏi-đáp) cho tới khi vừa giới hạn. Tệp đính kèm chỉ gửi lại ở lượt gần nhất có tệp (hỏi tiếp
    /// về tài liệu vừa gửi vẫn được); lượt cũ hơn chỉ ghi tên tệp.
    /// </summary>
    internal static List<ChatMessage> Trim(List<ChatMessage> messages)
    {
        int keep = messages.FindLastIndex(m => m.Attachments is { Count: > 0 });
        var list = messages.Select((m, i) => i == keep ? m : m with { Attachments = null, Text = Note(m) }).ToList();
        while (list.Count > 1 && list.Sum(m => m.Text.Length) > MaxHistoryChars)
            list.RemoveRange(0, Math.Min(2, list.Count - 1));
        return list;
    }

    private static string Note(ChatMessage m) =>
        m.Attachments is { Count: > 0 } a ? m.Text + $"\n(Lượt này có đính kèm: {string.Join(", ", a.Select(x => x.FileName))})" : m.Text;
}
