using System.Text.RegularExpressions;

namespace QLPM.Core.Classroom;

/// <summary>Tạo đề từ ảnh bằng AI: lời dặn gửi kèm ảnh và cách đọc câu trả lời thành câu hỏi.</summary>
public static class ExamAi
{
    public const string Prompt = """
        Bạn nhận ảnh chụp một đề kiểm tra. Hãy chép lại TOÀN BỘ câu hỏi trong ảnh theo đúng định dạng văn bản sau, không thêm lời bình nào khác:

        PHẦN I. Trắc nghiệm nhiều phương án lựa chọn

        Câu 1: Nội dung câu hỏi
        A. phương án
        *B. phương án đúng (đặt dấu * trước phương án đúng nếu đề có đánh dấu hoặc có bảng đáp án)
        C. phương án
        D. phương án

        PHẦN II. Trắc nghiệm đúng sai

        Câu 2: Nội dung câu hỏi
        *a) ý đúng (đặt * trước các ý ĐÚNG nếu biết)
        b) ý
        c) ý
        d) ý

        PHẦN III. Trắc nghiệm trả lời ngắn

        Câu 3: Nội dung câu hỏi
        Trả lời: đáp án (bỏ trống nếu không biết)

        Quy tắc:
        - Giữ nguyên tiếng Việt có dấu, không dịch, không tóm tắt.
        - Công thức toán, hóa viết bằng LaTeX đặt giữa hai dấu $, ví dụ $\frac{1}{2}$, $x^2$, $H_2SO_4$.
        - Không đoán đáp án: chỉ đánh dấu * khi ảnh cho biết đáp án.
        - Hình vẽ trong đề thì ghi "[Hình]" ở cuối nội dung câu.
        - Chỉ ghi các PHẦN có trong đề.
        """;

    /// <summary>Đọc câu trả lời của AI thành câu hỏi: bỏ khối ` và lời dẫn trước "PHẦN"/"Câu 1".</summary>
    public static (List<ExamQuestion> Questions, List<string> Errors) ParseReply(string text)
    {
        text = Regex.Replace(text, @"^```[a-zA-Z]*\s*$", "", RegexOptions.Multiline);
        int start = Regex.Match(text, @"^\s*(?:PHẦN|Câu\s*1\b)", RegexOptions.Multiline | RegexOptions.IgnoreCase) is { Success: true } m ? m.Index : 0;
        var parsed = ExamText.Parse(text[start..], requireAnswers: false);
        return (parsed.Questions, parsed.Errors);
    }
}