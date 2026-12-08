using System.Text.RegularExpressions;

namespace QLPM.Core.Ai;

/// <summary>Yêu cầu tạo bài giảng HTML từ tài liệu GV tải lên.</summary>
public sealed record LessonRequest(string Title, IReadOnlyList<AiAttachment> Documents, string? Grade = null, string? Instructions = null,
    bool Interactive = true)
{
    public const long MaxTotalBytes = 25_000_000;

    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Title) || Title.Length > 100) return "bad-title";
        if (Documents.Count == 0) return "no-documents";
        if (Documents.Count > ChatSession.MaxAttachmentsPerTurn) return "too-many-documents";
        if (Documents.Sum(d => (long)d.Bytes.Length) > MaxTotalBytes) return "too-large";
        if ((Instructions?.Length ?? 0) > 4000 || (Grade?.Length ?? 0) > 40) return "too-long";
        return null;
    }
}

/// <param name="Warnings">Điều GV nên biết (bài bị cắt, có tài nguyên ngoài sẽ không tải được…).</param>
public sealed record LessonResult(string Html, IReadOnlyList<string> Warnings);

/// <summary>
/// Gửi tài liệu cho AI, nhận về MỘT tệp HTML tự chứa để mở bằng trang "Bài giảng / Game" (WebView2 trên máy HS, không ra
/// Internet). Kiểm lại kết quả: phải là trang HTML đầy đủ; tài nguyên ngoài (CDN, ảnh mạng) bị báo vì máy HS không tải được.
/// </summary>
public static partial class LessonGenerator
{
    public const int MaxTokens = 16000;

    public const string SystemPrompt = """
        Bạn là giáo viên và lập trình viên web, soạn bài giảng cho học sinh Việt Nam học trong phòng máy.
        Đầu ra là MỘT tệp HTML hoàn chỉnh, tự chứa, chạy offline:
        - Bắt đầu bằng <!DOCTYPE html>, có <meta charset="utf-8">, toàn bộ CSS trong <style>, toàn bộ JavaScript trong <script>.
        - KHÔNG dùng tài nguyên ngoài: không CDN, không thư viện ngoài, không font web, không ảnh từ Internet (máy học sinh không có Internet).
          Hình minh họa vẽ bằng CSS, SVG nội tuyến hoặc emoji.
        - Tiếng Việt có dấu, chữ to dễ đọc trên máy chiếu, bố cục co giãn theo màn hình.
        - Chia thành các phần/trang chiếu có nút Trước/Sau và phím mũi tên để giáo viên giảng lần lượt.
        - Nội dung bám sát tài liệu được cung cấp, không bịa số liệu; chỗ tài liệu không rõ thì viết chung chung.
        - Nếu được yêu cầu tương tác: thêm câu hỏi ôn tập cuối bài, chấm ngay trên trang; khi học sinh làm xong, gọi
          window.qlpm && window.qlpm.report({ diem: <số câu đúng>, tong: <số câu> }) để gửi kết quả về máy giáo viên.
          Tên học sinh có trong window.qlpm && window.qlpm.student (có thể không có).
        Chỉ trả về mã HTML, không giải thích gì thêm.
        """;

    public static AiRequest BuildRequest(LessonRequest request, string model)
    {
        string prompt = $"""
            Soạn bài giảng "{request.Title.Trim()}" từ các tài liệu đính kèm.
            {(string.IsNullOrWhiteSpace(request.Grade) ? "" : $"Đối tượng: học sinh {request.Grade.Trim()}.")}
            {(request.Interactive ? "Có phần câu hỏi ôn tập tương tác cuối bài." : "Không cần phần câu hỏi tương tác.")}
            {(string.IsNullOrWhiteSpace(request.Instructions) ? "" : "Yêu cầu thêm của giáo viên:\n" + request.Instructions.Trim())}
            """;
        return new AiRequest(model, SystemPrompt, [ChatMessage.User(prompt, request.Documents)], MaxTokens, Temperature: 0.4);
    }

    public static async Task<LessonResult> GenerateAsync(IAiClient client, string model, LessonRequest request, CancellationToken ct)
    {
        if (request.Validate() is { } error)
            throw new AiException(error switch
            {
                "bad-title" => "Hãy đặt tên bài giảng (tối đa 100 ký tự).",
                "no-documents" => "Hãy chọn ít nhất một tài liệu.",
                "too-many-documents" => $"Tối đa {ChatSession.MaxAttachmentsPerTurn} tài liệu mỗi lần.",
                "too-large" => "Tài liệu quá lớn (tổng tối đa 25 MB).",
                _ => "Yêu cầu quá dài.",
            });
        var reply = await client.CompleteAsync(BuildRequest(request, model), ct).ConfigureAwait(false);
        return Parse(reply);
    }

    /// <summary>Lấy trang HTML từ câu trả lời (bỏ ```html … ``` và lời dẫn nếu mô hình vẫn thêm), kiểm tra và báo lưu ý.</summary>
    public static LessonResult Parse(AiReply reply)
    {
        string text = reply.Text.Trim();
        var fence = Fence().Match(text);
        if (fence.Success) text = fence.Groups[1].Value.Trim();
        int start = text.IndexOf("<!DOCTYPE", StringComparison.OrdinalIgnoreCase);
        if (start < 0) start = text.IndexOf("<html", StringComparison.OrdinalIgnoreCase);
        if (start < 0) throw new AiException("AI không trả về trang HTML. Thử lại, hoặc chọn mô hình mạnh hơn.");
        text = text[start..];
        int end = text.LastIndexOf("</html>", StringComparison.OrdinalIgnoreCase);

        var warnings = new List<string>();
        if (end < 0 || reply.Truncated)
        {
            if (end < 0) text += "\n</body>\n</html>\n";
            warnings.Add("Bài giảng bị cắt giữa chừng vì quá dài: phần cuối có thể thiếu hoặc lỗi. Thử chia tài liệu nhỏ hơn hoặc yêu cầu bài ngắn hơn.");
        }
        else text = text[..(end + 7)];

        var external = ExternalResource().Matches(text).Select(m => m.Groups[1].Value).Distinct().Take(5).ToList();
        if (external.Count > 0)
            warnings.Add("Trang dùng tài nguyên trên Internet, máy HS sẽ không tải được: " + string.Join(", ", external));
        if (!text.Contains("charset", StringComparison.OrdinalIgnoreCase))
            text = HeadTag().Replace(text, m => m.Value + "\n<meta charset=\"utf-8\">", 1);
        return new LessonResult(text + (text.EndsWith('\n') ? "" : "\n"), warnings);
    }

    /// <summary>Tên tệp an toàn từ tên bài (bỏ dấu, ký tự lạ).</summary>
    public static string FileName(string title)
    {
        string plain = new string(title.Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray())
            .Replace('đ', 'd').Replace('Đ', 'D');
        string safe = SafeName().Replace(plain, "-").Trim('-');
        if (safe.Length > 60) safe = safe[..60].Trim('-');
        return (safe.Length == 0 ? "bai-giang" : safe) + ".html";
    }

    [GeneratedRegex(@"```(?:html)?\s*\n([\s\S]*?)```", RegexOptions.IgnoreCase)] private static partial Regex Fence();
    [GeneratedRegex(@"(?:src|href)\s*=\s*[""']?((?:https?:)?//[^""'\s>]+)", RegexOptions.IgnoreCase)] private static partial Regex ExternalResource();
    [GeneratedRegex(@"<head[^>]*>", RegexOptions.IgnoreCase)] private static partial Regex HeadTag();
    [GeneratedRegex(@"[^A-Za-z0-9]+")] private static partial Regex SafeName();
}
