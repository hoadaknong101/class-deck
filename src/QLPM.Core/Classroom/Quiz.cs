using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using QLPM.Core.Protocol;

namespace QLPM.Core.Classroom;

/// <summary>
/// Câu hỏi gửi tới máy HS: KHÔNG có đáp án (đáp án chỉ ở máy GV, chấm trên Console).
/// <see cref="Kind"/> null = nhiều lựa chọn như bản cũ; "truefalse": <see cref="Choices"/> là các ý, HS chọn Đúng/Sai từng ý
/// (mã hóa trong câu trả lời: <see cref="QuizKinds.TrueFalseAnswer"/>); "short": không có lựa chọn, HS gõ câu trả lời.
/// Nội dung, lựa chọn có thể chứa công thức $…$ / $$…$$ (LaTeX, chỉ để hiển thị). <see cref="Image"/>: ảnh PNG/JPEG/GIF/BMP base64.
/// "fill": nội dung có các chỗ trống <see cref="QuizKinds.BlankToken"/>, HS gõ từng chỗ (gửi trong Texts, mỗi chỗ một dòng).
/// "order": <see cref="Choices"/> là các mục đã xáo, HS sắp lại (câu trả lời = chỉ số các mục theo thứ tự HS xếp).
/// "match": Choices là cột trái, <see cref="Options"/> cột phải; "group": Choices là các mục, Options là các nhóm
/// (câu trả lời: với mỗi dòng trái / mục, chỉ số trong Options hoặc -1 nếu chưa chọn).
/// Máy HS cần khả năng <see cref="Protocol.AgentCaps.RichQuiz"/> mới hiểu các trường thêm này.
/// </summary>
public sealed record QuizQuestion(string Id, string Text, List<string> Choices, bool Multiple = false, double Points = 1,
    string? Kind = null, string? Image = null, string? Part = null, List<string>? Options = null)
{
    public bool IsTrueFalse => Kind == QuizKinds.TrueFalse;
    public bool IsShort => Kind == QuizKinds.Short;
    public bool IsFill => Kind == QuizKinds.Fill;
    public bool IsOrder => Kind == QuizKinds.Order;
    /// <summary>Nối cột hoặc phân loại: mỗi dòng chọn một mục trong <see cref="Options"/>.</summary>
    public bool IsMapping => Kind is QuizKinds.Match or QuizKinds.Group;
    /// <summary>Câu trả lời bằng chữ (Texts) thay vì chỉ số.</summary>
    public bool IsText => Kind is QuizKinds.Short or QuizKinds.Fill;
    /// <summary>Số chỗ trống của câu điền khuyết.</summary>
    public int BlankCount => IsFill ? CountBlanks(Text) : 0;
    public static int CountBlanks(string text)
    {
        int n = 0;
        for (int i = text.IndexOf(QuizKinds.BlankToken, StringComparison.Ordinal); i >= 0; i = text.IndexOf(QuizKinds.BlankToken, i + 1, StringComparison.Ordinal)) n++;
        return n;
    }
    /// <summary>Có dùng thứ bản Agent cũ không hiểu (dạng câu mới, ảnh, công thức).</summary>
    public bool NeedsRichQuiz => Kind is not (null or QuizKinds.Choice) || Image is not null || ExamMath.HasMath(Text) || Choices.Any(ExamMath.HasMath);
}

/// <summary>
/// Câu hỏi kèm đáp án (chỉ trên máy GV). Đúng/Sai: <see cref="Correct"/> là các ý ĐÚNG, chấm theo <see cref="TrueFalseScoring"/>.
/// Trả lời ngắn: <see cref="Answer"/> là các đáp án chấp nhận, cách nhau bằng dấu ;
/// </summary>
public sealed record QuizKeyQuestion(QuizQuestion Question, List<int> Correct, string? Answer = null, string? TrueFalseScoring = null,
    /// <summary>Lời giải (từ Thư viện đề), chỉ gửi HS khi GV mở bài chữa.</summary>
    string? Explanation = null);

public static class QuizKinds
{
    public const string Choice = "choice", TrueFalse = "truefalse", Short = "short", Fill = "fill", Order = "order", Match = "match", Group = "group";

    /// <summary>Chỗ trống trong nội dung câu điền khuyết gửi tới máy HS.</summary>
    public const string BlankToken = "[[_]]";

    public static bool IsValid(string? kind) => kind is null or Choice or TrueFalse or Short or Fill or Order or Match or Group;

    /// <summary>Câu Đúng/Sai: ý i chọn Đúng ghi 2i, chọn Sai ghi 2i+1.</summary>
    public static int TrueFalseAnswer(int statement, bool isTrue) => statement * 2 + (isTrue ? 0 : 1);

    public const int MaxShortAnswer = 200;
    /// <summary>Ảnh mỗi câu (base64) và cả đề: lệnh quiz.start đi trong một khung tối đa 4 MB, thân lệnh lại được base64 khi ký.</summary>
    public const int MaxImageChars = 600_000, MaxTotalImageChars = 2_300_000;
}

public static class QuizModes
{
    /// <summary>Bài thi: có giờ, chấm điểm.</summary>
    public const string Exam = "exam";
    /// <summary>Bình chọn nhanh: một câu, không đáp án, GV xem kết quả trực tiếp.</summary>
    public const string Poll = "poll";
}

/// <summary>quiz.start: đề gửi xuống máy HS.</summary>
public sealed record QuizStartArgs(
    string Id,
    string Title,
    List<QuizQuestion> Questions,
    string Mode = QuizModes.Exam,
    int DurationMinutes = 15,
    bool ShuffleQuestions = true,
    bool ShuffleChoices = true,
    bool ShowScore = true,
    /// <summary>Thi nghiêm ngặt (chỉ bài thi). Null = cửa sổ thi thường như trước.</summary>
    ExamLockdown? Lockdown = null,
    /// <summary>Hạt giống xáo câu/phương án: cùng hạt giống thì cùng thứ tự (một mã đề). Null: máy HS tự xáo ngẫu nhiên.</summary>
    int? Seed = null,
    /// <summary>Ca thi đã chạy bao lâu khi máy này nhận đề (vào trễ / vào lại): máy HS tính giờ từ lúc ca bắt đầu.</summary>
    int ElapsedSeconds = 0,
    /// <summary>Cửa sổ thi chặn phần mềm quay / chụp màn hình (ảnh chụp ra màu đen, kể cả ảnh GV xem).</summary>
    bool NoCapture = false,
    /// <summary>Mã đề hiện trên cửa sổ thi (vd. "101").</summary>
    string? Code = null,
    /// <summary>Phút GV đã cộng thêm trước khi máy này nhận đề. Phải đi cùng đề: tính giờ mà thiếu thì máy vào trễ tự nộp bài trắng.</summary>
    int ExtraMinutes = 0,
    /// <summary>Tổng giây ca đã tạm dừng tới lúc gửi đề, gồm cả lần đang dừng.</summary>
    int PausedSeconds = 0,
    /// <summary>Ca đang tạm dừng: máy HS mở bài ở trạng thái dừng.</summary>
    bool Paused = false,
    /// <summary>Vào lại: họ tên GV đang giữ cho máy này.</summary>
    string? StudentName = null,
    /// <summary>Vào lại: câu trả lời lưu tạm trên máy GV, để HS làm tiếp thay vì làm lại từ đầu.</summary>
    Dictionary<string, List<int>>? Answers = null,
    Dictionary<string, string>? Texts = null)
{
    public const int MaxQuestions = 200, MaxChoices = 8;

    public string? Validate()
    {
        if (!StreamIds.IsValid(Id)) return "bad-id";
        if (string.IsNullOrWhiteSpace(Title) || Title.Length > 100) return "bad-title";
        if (Mode is not (QuizModes.Exam or QuizModes.Poll)) return "bad-mode";
        if (Questions is not { Count: > 0 } || Questions.Count > MaxQuestions) return "bad-questions";
        if (Mode == QuizModes.Poll && Questions.Count != 1) return "bad-questions";
        if (Mode == QuizModes.Exam && DurationMinutes is < 1 or > 300) return "bad-duration";
        if (ElapsedSeconds is < 0 or > 12 * 3600) return "bad-elapsed";
        if (ExtraMinutes is < 0 or > QuizExtendArgs.MaxMinutes) return "bad-minutes";
        if (PausedSeconds is < 0 or > QuizPauseArgs.MaxSeconds) return "bad-seconds";
        if ((StudentName?.Length ?? 0) > QuizLobbyArgs.MaxName) return "bad-name";
        if ((Answers?.Count ?? 0) > MaxQuestions || (Texts?.Count ?? 0) > MaxQuestions) return "bad-answers";
        if ((Code?.Length ?? 0) > 10) return "bad-code";
        if (Lockdown is not null && (Mode != QuizModes.Exam || Lockdown.Validate() is not null)) return "bad-lockdown";
        var ids = new HashSet<string>(StringComparer.Ordinal);
        long images = 0;
        foreach (var q in Questions)
        {
            if (q is null || string.IsNullOrWhiteSpace(q.Id) || q.Id.Length > 16 || !ids.Add(q.Id)) return "bad-question-id";
            if (string.IsNullOrWhiteSpace(q.Text) || q.Text.Length > 2000) return "bad-question-text";
            if (!QuizKinds.IsValid(q.Kind)) return "bad-kind";
            if (Mode == QuizModes.Poll && q.Kind is not (null or QuizKinds.Choice)) return "bad-kind";
            int maxChoices = q.Kind == QuizKinds.Group ? ExamText.MaxGroupItems : MaxChoices;
            if (q.IsText ? q.Choices is not { Count: 0 }
                : q.Choices is not { Count: >= 2 } || q.Choices.Count > maxChoices || q.Choices.Any(c => string.IsNullOrWhiteSpace(c) || c.Length > 500))
                return "bad-choices";
            if (q.IsFill && q.BlankCount is < 1 or > ExamText.MaxBlanks) return "bad-choices";
            if (q.IsMapping ? q.Options is not { Count: >= 2 } || q.Options.Count > MaxChoices || q.Options.Any(c => string.IsNullOrWhiteSpace(c) || c.Length > 500)
                : q.Options is { Count: > 0 })
                return "bad-options";
            if (q.Points is < 0 or > 100 || double.IsNaN(q.Points)) return "bad-points";
            if ((q.Part?.Length ?? 0) > 200) return "bad-part";
            if (q.Image is not null)
            {
                if (q.Image.Length > QuizKinds.MaxImageChars || !IsImage(q.Image)) return "bad-image";
                images += q.Image.Length;
            }
            if (ExamMath.Check(q.Text) is not null || q.Choices.Concat(q.Options ?? []).Any(c => ExamMath.Check(c) is not null)) return "bad-math";
        }
        if (images > QuizKinds.MaxTotalImageChars) return "too-many-images";
        return null;
    }

    private static bool IsImage(string base64)
    {
        var bytes = new byte[12];
        if (base64.Length < 16 || !Convert.TryFromBase64String(base64[..16], bytes, out int n) || n < 8) return false;
        return ExamText.IsImage(bytes);
    }
}

/// <summary>quiz.stop: hết giờ / GV thu bài: máy HS nộp ngay câu trả lời hiện có và đóng cửa sổ thi.</summary>
public sealed record QuizStopArgs(string Id);

/// <summary>
/// Agent → Console: câu trả lời (chỉ số lựa chọn THEO THỨ TỰ GỐC, không theo thứ tự đã xáo trên máy HS).
/// Gửi mỗi khi HS chọn (lưu tạm) và lần cuối với <see cref="Final"/> khi nộp/hết giờ.
/// </summary>
public sealed record QuizAnswerMessage(string QuizId, string StudentName, Dictionary<string, List<int>> Answers, bool Final,
    /// <summary>Câu trả lời ngắn (theo mã câu). Agent cũ: null.</summary>
    Dictionary<string, string>? Texts = null) : Message;

/// <summary>Console → Agent sau bài nộp cuối: đã nhận, kèm điểm nếu GV cho xem.</summary>
public sealed record QuizAckMessage(string QuizId, bool Ok, string? Error = null, double? Score = null, double? MaxScore = null) : Message;

/// <summary>Lời báo cho HS khi máy GV không nhận bài nộp (<see cref="QuizAckMessage.Error"/>).</summary>
public static class QuizErrors
{
    public static string SubmitText(string? error) => error switch
    {
        "transferred" => "Em đã được chuyển sang máy khác, bài ở máy này không tính.",
        "unknown-quiz" => "Bài thi này không còn trên máy giáo viên. Em giơ tay báo giáo viên.",
        "not-started" => "Ca thi chưa bắt đầu nên chưa nhận bài. Em giơ tay báo giáo viên.",
        "not-invited" => "Máy này không có trong ca thi. Em giơ tay báo giáo viên.",
        _ => $"Máy giáo viên chưa nhận bài ({error}). Em giơ tay báo giáo viên.",
    };
}

/// <summary>
/// Soạn đề bằng văn bản thường, dán từ Word được:
/// <code>
/// Câu 1: Thủ đô của Việt Nam là?
/// A. Huế
/// *B. Hà Nội
/// C. Đà Nẵng
/// </code>
/// Dấu * trước lựa chọn đúng; nhiều dấu * là câu chọn nhiều đáp án. "(2 điểm)" trong câu hỏi đặt điểm. Câu cách nhau bằng dòng trống
/// hoặc bắt đầu bằng "Câu"/"Question"/số thứ tự.
/// </summary>
public static partial class QuizText
{
    [GeneratedRegex(@"^\s*(\*)?\s*([A-Ha-h])\s*[\.\)]\s*(.+)$")]
    private static partial Regex ChoiceLine();
    [GeneratedRegex(@"^\s*(?:(?:Câu|Cau|Question|Q)\s*\d+\s*[:\.\)]?|\d+\s*[\.\)])\s*(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex QuestionLine();
    [GeneratedRegex(@"\((\d+(?:[\.,]\d+)?)\s*(?:điểm|diem|đ|pts?|points?)\)", RegexOptions.IgnoreCase)]
    private static partial Regex PointsTag();

    public sealed record ParseResult(List<QuizKeyQuestion> Questions, List<string> Errors);

    /// <summary>Đề có đáp án → văn bản soạn đề (đọc lại bằng <see cref="Parse"/> ra đúng đề đó).</summary>
    public static string Format(IReadOnlyList<QuizKeyQuestion> key)
    {
        var sb = new StringBuilder();
        int n = 0;
        foreach (var k in key)
        {
            n++;
            sb.Append("Câu ").Append(n).Append(": ").Append(k.Question.Text.Trim());
            sb.Append(" (").Append(k.Question.Points.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)).Append(" điểm)\n");
            for (int i = 0; i < k.Question.Choices.Count; i++)
            {
                if (k.Correct.Contains(i)) sb.Append('*');
                sb.Append((char)('A' + i)).Append(". ").Append(k.Question.Choices[i].Replace('\n', ' ')).Append('\n');
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    public static ParseResult Parse(string text, bool requireAnswers)
    {
        var questions = new List<QuizKeyQuestion>();
        var errors = new List<string>();
        var stem = new StringBuilder();
        var choices = new List<string>();
        var correct = new List<int>();
        int lineNo = 0, startLine = 0;

        void Flush()
        {
            string q = stem.ToString().Trim();
            if (q.Length == 0 && choices.Count == 0) return;
            int n = questions.Count + 1;
            double points = 1;
            var m = PointsTag().Match(q);
            if (m.Success)
            {
                points = double.Parse(m.Groups[1].Value.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture);
                q = PointsTag().Replace(q, "").Trim();
            }
            if (q.Length == 0) errors.Add($"Dòng {startLine}: câu {n} thiếu nội dung câu hỏi.");
            else if (choices.Count < 2) errors.Add($"Dòng {startLine}: câu {n} cần ít nhất 2 lựa chọn (A., B., …).");
            else if (requireAnswers && correct.Count == 0) errors.Add($"Dòng {startLine}: câu {n} chưa đánh dấu đáp án đúng (thêm * trước lựa chọn).");
            else
                questions.Add(new QuizKeyQuestion(new QuizQuestion($"q{n}", q, [.. choices], correct.Count > 1, points), [.. correct]));
            stem.Clear();
            choices.Clear();
            correct.Clear();
        }

        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            lineNo++;
            string line = raw.TrimEnd();
            if (string.IsNullOrWhiteSpace(line))
            {
                if (choices.Count > 0) Flush();
                continue;
            }
            var choice = ChoiceLine().Match(line);
            if (choice.Success && stem.Length > 0)
            {
                int index = char.ToUpperInvariant(choice.Groups[2].Value[0]) - 'A';
                if (index != choices.Count) { errors.Add($"Dòng {lineNo}: lựa chọn {choice.Groups[2].Value} không đúng thứ tự."); continue; }
                choices.Add(choice.Groups[3].Value.Trim());
                if (choice.Groups[1].Success) correct.Add(index);
                continue;
            }
            var question = QuestionLine().Match(line);
            if (question.Success || choices.Count > 0)
            {
                Flush();
                startLine = lineNo;
                stem.Append(question.Success ? question.Groups[1].Value : line.Trim());
                continue;
            }
            if (stem.Length == 0) startLine = lineNo;
            if (stem.Length > 0) stem.Append('\n');
            stem.Append(line.Trim());
        }
        Flush();
        if (questions.Count == 0 && errors.Count == 0) errors.Add("Chưa có câu hỏi nào.");
        return new ParseResult(questions, errors);
    }
}

/// <summary>
/// Chấm điểm. Nhiều lựa chọn: đúng hoàn toàn mới được điểm. Đúng/Sai: theo số ý đúng (bậc thang hoặc chia đều, GV chọn khi soạn đề).
/// Trả lời ngắn: so với từng đáp án chấp nhận, không phân biệt hoa/thường, bỏ khoảng trắng thừa, 2,5 = 2.5.
/// </summary>
public static class QuizScoring
{
    public static (double Score, double Max, int Correct) Score(IReadOnlyList<QuizKeyQuestion> key, IReadOnlyDictionary<string, List<int>>? answers,
        IReadOnlyDictionary<string, string>? texts = null)
    {
        double score = 0, max = 0;
        int correct = 0;
        foreach (var k in key)
        {
            var (got, full) = ScoreOne(k, answers, texts);
            max += k.Question.Points;
            score += got;
            if (full) correct++;
        }
        return (Math.Round(score, 2), max, correct);
    }

    /// <summary>Điểm một câu và câu đó có đúng hoàn toàn không.</summary>
    public static (double Score, bool Full) ScoreOne(QuizKeyQuestion k, IReadOnlyDictionary<string, List<int>>? answers, IReadOnlyDictionary<string, string>? texts)
    {
        var q = k.Question;
        if (q.IsShort)
        {
            if (texts is null || !texts.TryGetValue(q.Id, out var text) || !ShortMatches(k.Answer, text)) return (0, false);
            return (q.Points, true);
        }
        if (q.IsFill)
        {
            // từng chỗ trống so với đáp án của chỗ đó; điểm chia đều cho các chỗ
            var accepted = (k.Answer ?? "").Split('\n');
            var typed = texts is not null && texts.TryGetValue(q.Id, out var t) ? t.Split('\n') : [];
            int right = Enumerable.Range(0, accepted.Length).Count(i => i < typed.Length && ShortMatches(accepted[i], typed[i]));
            return (accepted.Length == 0 ? 0 : Math.Round(q.Points * right / accepted.Length, 2), right == accepted.Length && right > 0);
        }
        if (answers is null || !answers.TryGetValue(q.Id, out var given) || given is null) return (0, false);
        if (q.IsOrder) return given.SequenceEqual(k.Correct) ? (q.Points, true) : (0, false);
        if (q.IsMapping)
        {
            int right = Enumerable.Range(0, k.Correct.Count).Count(i => i < given.Count && given[i] == k.Correct[i]);
            return (k.Correct.Count == 0 ? 0 : Math.Round(q.Points * right / k.Correct.Count, 2), right == k.Correct.Count && right > 0);
        }
        if (q.IsTrueFalse)
        {
            int right = Enumerable.Range(0, q.Choices.Count).Count(i => given.Contains(QuizKinds.TrueFalseAnswer(i, k.Correct.Contains(i))));
            return (TrueFalseScoring.Score(k.TrueFalseScoring ?? Classroom.TrueFalseScoring.Ladder, right, q.Choices.Count, q.Points), right == q.Choices.Count);
        }
        return given.Distinct().OrderBy(i => i).SequenceEqual(k.Correct.OrderBy(i => i)) ? (q.Points, true) : (0, false);
    }

    /// <summary>Chuẩn hóa câu trả lời ngắn: bỏ khoảng trắng thừa, chữ thường, dấu phẩy thập phân thành dấu chấm.</summary>
    public static string NormalizeShort(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        string t = string.Join(' ', s.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant().Normalize(NormalizationForm.FormC);
        return Regex.Replace(t, @"(?<=\d),(?=\d)", ".");
    }

    public static bool ShortMatches(string? accepted, string? given)
    {
        string g = NormalizeShort(given);
        if (g.Length == 0 || string.IsNullOrWhiteSpace(accepted)) return false;
        return accepted.Split(';').Select(NormalizeShort).Where(a => a.Length > 0).Any(a => a == g);
    }

    /// <summary>
    /// Bỏ câu lạ, chỉ số ngoài phạm vi, chọn nhiều ở câu một đáp án; câu Đúng/Sai mỗi ý giữ một lựa chọn.
    /// </summary>
    public static Dictionary<string, List<int>> Sanitize(IReadOnlyList<QuizQuestion> questions, Dictionary<string, List<int>>? answers)
    {
        var clean = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        if (answers is null) return clean;
        foreach (var q in questions)
        {
            if (q.IsText || !answers.TryGetValue(q.Id, out var given) || given is null) continue;
            if (q.IsOrder)
            {
                // phải là hoán vị đủ các mục
                if (given.Count == q.Choices.Count && given.OrderBy(i => i).SequenceEqual(Enumerable.Range(0, q.Choices.Count))) clean[q.Id] = [.. given];
                continue;
            }
            if (q.IsMapping)
            {
                int options = q.Options?.Count ?? 0;
                var map = Enumerable.Range(0, q.Choices.Count).Select(i => i < given.Count && given[i] >= 0 && given[i] < options ? given[i] : -1).ToList();
                if (map.Any(i => i >= 0)) clean[q.Id] = map;
                continue;
            }
            if (q.IsTrueFalse)
            {
                var tf = given.Where(i => i >= 0 && i < q.Choices.Count * 2).Distinct().GroupBy(i => i / 2).Select(g => g.Min()).OrderBy(i => i).ToList();
                if (tf.Count > 0) clean[q.Id] = tf;
                continue;
            }
            var valid = given.Where(i => i >= 0 && i < q.Choices.Count).Distinct().OrderBy(i => i).ToList();
            if (valid.Count == 0 || (!q.Multiple && valid.Count > 1)) continue;
            clean[q.Id] = valid;
        }
        return clean;
    }

    /// <summary>Câu trả lời ngắn: chỉ câu "short" có trong đề, cắt còn 200 ký tự.</summary>
    public static Dictionary<string, string> SanitizeTexts(IReadOnlyList<QuizQuestion> questions, Dictionary<string, string>? texts)
    {
        var clean = new Dictionary<string, string>(StringComparer.Ordinal);
        if (texts is null) return clean;
        foreach (var q in questions)
        {
            if (!q.IsText || !texts.TryGetValue(q.Id, out var t) || string.IsNullOrWhiteSpace(t)) continue;
            if (q.IsFill)
            {
                // mỗi chỗ trống một dòng, giữ vị trí (chỗ bỏ trống là dòng rỗng)
                var parts = t.Replace("\r\n", "\n").Split('\n').Take(q.BlankCount)
                    .Select(x => x.Trim() is var v && v.Length > QuizKinds.MaxShortAnswer ? v[..QuizKinds.MaxShortAnswer] : x.Trim()).ToList();
                if (parts.Any(x => x.Length > 0)) clean[q.Id] = string.Join("\n", parts);
                continue;
            }
            t = t.Trim().ReplaceLineEndings(" ");
            clean[q.Id] = t.Length > QuizKinds.MaxShortAnswer ? t[..QuizKinds.MaxShortAnswer] : t;
        }
        return clean;
    }

    /// <summary>Số câu đã làm (câu Đúng/Sai: có ít nhất một ý).</summary>
    public static int Answered(IReadOnlyDictionary<string, List<int>>? answers, IReadOnlyDictionary<string, string>? texts) =>
        (answers?.Count(a => a.Value.Any(i => i >= 0)) ?? 0) + (texts?.Count(t => t.Value.Trim().Length > 0) ?? 0);

    /// <summary>Câu trả lời của một câu để hiện / xuất: "B", "ĐSĐ–", hoặc chữ HS gõ.</summary>
    public static string AnswerText(QuizQuestion q, IReadOnlyDictionary<string, List<int>>? answers, IReadOnlyDictionary<string, string>? texts)
    {
        if (q.IsShort) return texts?.GetValueOrDefault(q.Id) ?? "";
        if (q.IsFill) return (texts?.GetValueOrDefault(q.Id) ?? "").Replace("\n", " | ");
        if (answers is null || !answers.TryGetValue(q.Id, out var a)) return "";
        if (q.IsOrder) return string.Join(" → ", a.Select(i => i >= 0 && i < q.Choices.Count ? q.Choices[i] : "?"));
        if (q.IsMapping) return string.Join(", ", a.Select((v, i) => $"{i + 1}–{(v < 0 ? "?" : ((char)('a' + v)).ToString())}"));
        if (q.IsTrueFalse)
            return string.Concat(Enumerable.Range(0, q.Choices.Count).Select(i => a.Contains(i * 2) ? 'Đ' : a.Contains(i * 2 + 1) ? 'S' : '–'));
        return string.Concat(a.Select(i => (char)('A' + i)));
    }
}

public sealed record QuizResult(string Machine, string StudentName, Dictionary<string, List<int>> Answers, bool Final,
    DateTimeOffset UpdatedAt, double? Score, double Max, int Correct, Dictionary<string, string>? Texts = null)
{
    public int AnsweredCount => QuizScoring.Answered(Answers, Texts);
}

/// <summary>
/// Một bài thi / bình chọn. Các danh sách và bảng ở đây chỉ được <see cref="QuizBook"/> đổi, bằng cách gán bản sao mới (không sửa tại chỗ):
/// giao diện duyệt chúng mỗi giây trong lúc luồng mạng ghi bài nộp, sửa tại chỗ thì hỏng giữa chừng ("Collection was modified").
/// </summary>
public sealed class QuizRecord
{
    private Dictionary<string, string> _joined = ByMachine<string>(), _codes = ByMachine<string>(), _notes = ByMachine<string>(), _transferred = ByMachine<string>();
    private Dictionary<string, QuizResult> _results = ByMachine<QuizResult>();

    /// <summary>Bảng theo tên máy, không phân biệt hoa thường (đọc lại từ JSON cũng vậy).</summary>
    private static Dictionary<string, T> ByMachine<T>(IReadOnlyDictionary<string, T>? from = null)
    {
        var d = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in from ?? new Dictionary<string, T>()) d[k] = v;
        return d;
    }

    public required QuizStartArgs Args { get; init; }
    public required List<QuizKeyQuestion> Key { get; init; }
    /// <summary>Lúc bắt đầu tính giờ. Ca thi còn ở phòng chờ: lúc mở ca (đổi khi GV bấm Bắt đầu).</summary>
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? StoppedAt { get; set; }
    /// <summary>Máy đã nhận đề (quiz.start).</summary>
    public List<string> Machines { get; set; } = [];

    // ── Ca thi (null/rỗng với bài thi / bình chọn mở thẳng như bản cũ) ──
    /// <summary>Kỳ thi chứa ca này: các ca cùng kỳ thi dùng chung đề, lớp; kết quả gộp theo kỳ thi.</summary>
    public string? RunId { get; init; }
    /// <summary>Số thứ tự ca trong kỳ thi (1, 2, …).</summary>
    public int Session { get; init; }
    public string? ClassId { get; init; }
    public string? ClassName { get; init; }
    public string? PaperId { get; init; }
    /// <summary>Danh sách tên gửi tới máy HS để chọn (HS lớp chưa thi ở ca trước).</summary>
    public List<string> Roster { get; init; } = [];
    /// <summary>Cho HS không có trong danh sách tự gõ tên.</summary>
    public bool AllowOther { get; init; }
    /// <summary>Máy đã nhận phòng chờ (quiz.lobby).</summary>
    public List<string> LobbyMachines { get; set; } = [];
    /// <summary>Máy → tên HS đã chọn ở phòng chờ.</summary>
    public Dictionary<string, string> Joined { get => _joined; set => _joined = ByMachine(value); }
    /// <summary>Ca thi đang ở phòng chờ (chưa bấm Bắt đầu).</summary>
    public bool InLobby { get; set; }
    public DateTimeOffset? OpenedAt { get; init; }
    /// <summary>Phút cộng thêm (nút +5 phút).</summary>
    public int ExtraMinutes { get; set; }

    /// <summary>Tổng thời gian đã tạm dừng (các lần đã tiếp tục), giây.</summary>
    public int PausedSeconds { get; set; }
    /// <summary>Đang tạm dừng từ lúc này.</summary>
    public DateTimeOffset? PausedAt { get; set; }
    /// <summary>Cách trộn đề: <see cref="VariantModes"/>.</summary>
    public string VariantMode { get; init; } = VariantModes.PerStudent;
    /// <summary>Mỗi HS một đề trộn: hạt giống tính được từ tên HS. False ở ca của bản cũ, khi máy HS tự trộn nên máy GV không biết thứ tự.</summary>
    public bool SeedPerStudent { get; init; }
    /// <summary>Số mã đề khi trộn theo mã đề.</summary>
    public int CodeCount { get; init; }
    /// <summary>Máy → mã đề đã phát.</summary>
    public Dictionary<string, string> Codes { get => _codes; set => _codes = ByMachine(value); }
    /// <summary>HS xem lại bài: <see cref="ReviewModes"/>; lúc nào: <see cref="ReviewTimes"/>.</summary>
    public string ReviewMode { get; init; } = ReviewModes.None;
    public string ReviewTime { get; init; } = ReviewTimes.OnPublish;
    /// <summary>HS thi nhiều lần cùng kỳ thi: lấy điểm nào (<see cref="RetakePolicies"/>).</summary>
    public string RetakePolicy { get; init; } = RetakePolicies.Best;
    /// <summary>Danh sách tên giữ cả HS đã thi ở ca trước (thi lại / ôn tập).</summary>
    public bool AllowRetake { get; init; }
    /// <summary>Ghi kỳ thi vào hồ sơ theo dõi tiến bộ học sinh.</summary>
    public bool SaveProgress { get; init; } = true;
    /// <summary>HS chọn tên sau khi bắt đầu được tự vào thi trong số phút này; quá thì GV phải đưa vào.</summary>
    public int LateLimitMinutes { get; init; } = 10;
    /// <summary>Máy → nhãn cho GV: "Vào muộn", "Vào lại", "Đổi từ máy …", "GV đưa vào".</summary>
    public Dictionary<string, string> Notes { get => _notes; set => _notes = ByMachine(value); }
    /// <summary>Máy HS bỏ (hỏng / mất kết nối) → máy HS chuyển sang: bài từ máy cũ không nhận nữa.</summary>
    public Dictionary<string, string> Transferred { get => _transferred; set => _transferred = ByMachine(value); }
    /// <summary>Lúc đã công bố điểm / mở bài chữa (null: chưa).</summary>
    public DateTimeOffset? ScoresPublishedAt { get; set; }
    public DateTimeOffset? ReviewPublishedAt { get; set; }

    public bool IsSession => RunId is not null;
    public bool IsPaused => PausedAt is not null;
    /// <summary>Hết giờ, không tính lần tạm dừng đang diễn ra (bài thi đã bắt đầu).</summary>
    public DateTimeOffset Deadline => StartedAt.AddMinutes(Args.DurationMinutes + ExtraMinutes).AddSeconds(PausedSeconds);
    /// <summary>Hết giờ tính đến <paramref name="now"/>: đang tạm dừng thì lùi theo thời gian dừng.</summary>
    public DateTimeOffset DeadlineAt(DateTimeOffset now) => PausedAt is { } p && now > p ? Deadline + (now - p) : Deadline;
    /// <summary>Thời gian làm bài thực (trừ lúc tạm dừng) đến <paramref name="end"/>.</summary>
    public TimeSpan WorkTime(DateTimeOffset end)
    {
        var t = end - StartedAt - TimeSpan.FromSeconds(PausedSeconds) - (PausedAt is { } p && end > p ? end - p : TimeSpan.Zero);
        return t < TimeSpan.Zero ? TimeSpan.Zero : t;
    }
    public Dictionary<string, QuizResult> Results { get => _results; set => _results = ByMachine(value); }
    /// <summary>Sự kiện thi nghiêm ngặt (rời cửa sổ, đóng ứng dụng cấm, mất kết nối…), theo thời gian.</summary>
    public List<ExamEventRecord> Events { get; set; } = [];

    /// <summary>
    /// Bài mở từ lần chạy trước mà không ai thu: tạm dừng quá 12 giờ, bình chọn quá 12 giờ, bài thi đã quá giờ hơn 5 phút.
    /// </summary>
    public bool IsAbandoned(DateTimeOffset now) => StoppedAt is null && !InLobby
        && (IsPaused ? now - PausedAt > TimeSpan.FromHours(12)
            : Args.Mode == QuizModes.Exam ? now - Deadline > TimeSpan.FromMinutes(5) : now - StartedAt > TimeSpan.FromHours(12));

    /// <summary>Máy này đã nộp bài.</summary>
    public bool Submitted(string machine) => Results.TryGetValue(machine, out var r) && r.Final;

    /// <summary>Máy đã nhận đề (hoặc phải nhận đề), chưa nộp, HS chưa chuyển sang máy khác.</summary>
    public bool IsWorking(string machine) => Machines.Contains(machine, StringComparer.OrdinalIgnoreCase) && !Submitted(machine) && !Transferred.ContainsKey(machine);

    /// <summary>Số lần vi phạm của một máy (cộng dồn Count).</summary>
    public int Violations(string machine) => Events.Where(e => string.Equals(e.Machine, machine, StringComparison.OrdinalIgnoreCase)
                                                               && ExamEventKinds.IsViolation(e.Kind)).Sum(e => e.Count);
}

public sealed record ExamEventRecord(string Machine, string Kind, string? Detail, int Count, DateTimeOffset At, DateTimeOffset ReceivedAt)
{
    public string Text => ExamEventKinds.Describe(Kind, Detail) + (Count > 1 ? $" (×{Count})" : "");
}

/// <summary>Console: các bài thi/bình chọn và kết quả từng máy, lưu JSON; xuất CSV mở bằng Excel.</summary>
public sealed partial class QuizBook
{
    private readonly string _stateDir;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private readonly Dictionary<string, QuizRecord> _records = new(StringComparer.Ordinal);

    public QuizBook(string stateDir, TimeProvider? time = null)
    {
        _stateDir = stateDir;
        _time = time ?? TimeProvider.System;
        Directory.CreateDirectory(stateDir);
        foreach (var file in Directory.EnumerateFiles(stateDir, "*.json"))
        {
            try
            {
                var r = JsonSerializer.Deserialize<QuizRecord>(File.ReadAllText(file), QlpmJson.Options);
                if (r is not null && r.Args.Validate() is null) _records[r.Args.Id] = r;
            }
            catch (Exception ex) when (ex is IOException or JsonException) { }
        }
    }

    /// <summary>Có câu trả lời mới (lưu tạm hoặc nộp cuối).</summary>
    public event Action<QuizRecord, QuizResult>? ResultChanged;

    public IReadOnlyList<QuizRecord> All { get { lock (_lock) return _records.Values.OrderByDescending(r => r.StartedAt).ToList(); } }
    public QuizRecord? Get(string id) { lock (_lock) return _records.GetValueOrDefault(id); }

    public QuizRecord Start(QuizStartArgs args, List<QuizKeyQuestion> key, IEnumerable<string> machines)
    {
        var record = new QuizRecord { Args = args, Key = key, StartedAt = _time.GetUtcNow(), Machines = machines.ToList() };
        lock (_lock) { _records[args.Id] = record; Save(record); }
        return record;
    }

    public void Stop(string id)
    {
        lock (_lock)
        {
            if (!_records.TryGetValue(id, out var r) || r.StoppedAt is not null) return;
            // bài bỏ dở từ lần chạy trước: giờ thu là lúc hết giờ, không phải lúc mở lại Console
            r.StoppedAt = r.IsAbandoned(_time.GetUtcNow()) ? (r.IsPaused ? r.PausedAt : r.Args.Mode == QuizModes.Exam ? r.Deadline : r.StartedAt) : _time.GetUtcNow();
            Save(r);
        }
    }

    /// <summary>Ghi câu trả lời. Trả ack cho bài nộp cuối (null với lưu tạm).</summary>
    public QuizAckMessage? Accept(string machine, QuizAnswerMessage message)
    {
        QuizRecord? record;
        lock (_lock) record = _records.GetValueOrDefault(message.QuizId ?? "");
        if (record is null) return message.Final ? new QuizAckMessage(message.QuizId ?? "", false, "unknown-quiz") : null;
        var questions = record.Key.Select(k => k.Question).ToList();
        var answers = QuizScoring.Sanitize(questions, message.Answers);
        var texts = QuizScoring.SanitizeTexts(questions, message.Texts);
        string name = (message.StudentName ?? "").Trim();
        if (name.Length > 80) name = name[..80];
        QuizResult result;
        lock (_lock)
        {
            // ca thi: chưa bấm Bắt đầu thì chưa nhận bài; tên là tên HS đã chọn ở phòng chờ (không tin tên máy HS gửi)
            if (record.InLobby) return message.Final ? new QuizAckMessage(message.QuizId!, false, "not-started") : null;
            // máy đã chuyển bài sang máy khác (HS đổi máy): không nhận bài từ máy cũ
            if (record.Transferred.ContainsKey(machine)) return message.Final ? new QuizAckMessage(message.QuizId!, false, "transferred") : null;
            // máy không được phát đề: không ghi bài (tránh hiện thêm HS lạ trong bảng điểm)
            if (!record.Machines.Contains(machine, StringComparer.OrdinalIgnoreCase)) return message.Final ? new QuizAckMessage(message.QuizId!, false, "not-invited") : null;
            if (record.Joined.TryGetValue(machine, out var joined)) name = joined;
            if (record.Results.TryGetValue(machine, out var previous) && previous.Final)
                return message.Final ? new QuizAckMessage(message.QuizId!, true, null, previous.Score, previous.Max) : null; // đã nộp: không sửa được
            // GV đã kết thúc: chỉ nhận bản nộp cuối (máy HS tự nộp khi nhận quiz.stop), không nhận lưu tạm
            if (record.StoppedAt is { } stopped && !message.Final && _time.GetUtcNow() > stopped) return null;
            bool scored = record.Args.Mode == QuizModes.Exam;
            var (score, max, correct) = scored ? QuizScoring.Score(record.Key, answers, texts) : (0, 0, 0);
            result = new QuizResult(machine, name, answers, message.Final, _time.GetUtcNow(), scored ? score : null, max, correct, texts.Count > 0 ? texts : null);
            record.Results = new(record.Results) { [machine] = result };
            if (message.Final) Save(record); else _dirty.Add(record.Args.Id);
        }
        ResultChanged?.Invoke(record, result);
        if (!message.Final) return null;
        bool show = record.Args.ShowScore && record.Args.Mode == QuizModes.Exam;
        return new QuizAckMessage(message.QuizId!, true, null, show ? result.Score : null, show ? result.Max : null);
    }

    /// <summary>Giới hạn theo từng máy: một máy gửi dồn không đẩy được sự kiện của máy khác ra ngoài.</summary>
    public const int MaxEventsPerMachine = 500;

    /// <summary>Có sự kiện thi mới.</summary>
    public event Action<QuizRecord, ExamEventRecord>? EventAdded;

    /// <summary>Ghi sự kiện thi nghiêm ngặt của một máy. Bỏ qua nếu bài không tồn tại, máy không dự thi hoặc tin sai dạng.</summary>
    public ExamEventRecord? AddEvent(string machine, ExamEventMessage message)
    {
        if (message.Validate() is not null) return null;
        QuizRecord? record;
        lock (_lock) record = _records.GetValueOrDefault(message.QuizId ?? "");
        if (record is null || !record.Machines.Contains(machine, StringComparer.OrdinalIgnoreCase)) return null;
        var now = _time.GetUtcNow();
        // Đồng hồ máy HS có thể lệch: chỉ tin trong ±5 phút, không thì lấy giờ máy GV.
        var at = (message.At - now).Duration() <= TimeSpan.FromMinutes(5) ? message.At : now;
        var ev = new ExamEventRecord(machine, message.Kind, message.Detail, message.Count, at, now);
        lock (_lock)
        {
            if (record.Events.Count(e => string.Equals(e.Machine, machine, StringComparison.OrdinalIgnoreCase)) >= MaxEventsPerMachine) return null;
            record.Events = [.. record.Events, ev];
            Save(record);
        }
        EventAdded?.Invoke(record, ev);
        return ev;
    }

    /// <summary>Console ghi sự kiện của chính nó (vd. máy mất kết nối giữa giờ thi nghiêm ngặt).</summary>
    public void AddLocalEvent(string quizId, string machine, string kind, string? detail = null) =>
        AddEvent(machine, new ExamEventMessage(quizId, kind, detail, 1, _time.GetUtcNow()));

    /// <summary>Số lượt chọn từng lựa chọn của mỗi câu (bình chọn, thống kê câu sai nhiều).</summary>
    public static int[][] Tally(QuizRecord record) =>
        record.Key.Select(k => Enumerable.Range(0, k.Question.Choices.Count)
            .Select(i => record.Results.Values.Count(r => r.Answers.TryGetValue(k.Question.Id, out var a) && a.Contains(i))).ToArray()).ToArray();

    /// <summary>CSV UTF-8 có BOM (Excel đọc đúng tiếng Việt): máy, tên, điểm, số câu đúng, đã nộp, đáp án từng câu.</summary>
    public static string ToCsv(QuizRecord record)
    {
        static string Cell(string s) => s.IndexOfAny([',', '"', '\n', ';']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        var sb = new StringBuilder();
        sb.Append("Máy,Học sinh,Điểm,Tối đa,Số câu đúng,Đã nộp,Thời điểm,Vi phạm,Chi tiết vi phạm");
        foreach (var k in record.Key) sb.Append(',').Append(Cell(k.Question.Id));
        sb.Append('\n');
        var machines = record.Machines.Concat(record.Results.Keys).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(m => m, StringComparer.OrdinalIgnoreCase);
        foreach (var m in machines)
        {
            record.Results.TryGetValue(m, out var r);
            sb.Append(Cell(m)).Append(',').Append(Cell(r?.StudentName ?? "")).Append(',')
              .Append(r?.Score?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "").Append(',')
              .Append(record.Key.Sum(k => k.Question.Points).ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(',')
              .Append(r?.Correct.ToString() ?? "").Append(',').Append(r is null ? "" : r.Final ? "có" : "chưa").Append(',')
              .Append(r?.UpdatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "").Append(',')
              .Append(record.Violations(m)).Append(',')
              .Append(Cell(string.Join("; ", record.Events
                  .Where(e => string.Equals(e.Machine, m, StringComparison.OrdinalIgnoreCase) && ExamEventKinds.IsViolation(e.Kind))
                  .GroupBy(e => ExamEventKinds.Describe(e.Kind, e.Detail)).Select(g => $"{g.Key} ×{g.Sum(e => e.Count)}"))));
            foreach (var k in record.Key)
                sb.Append(',').Append(r is null ? "" : Cell(QuizScoring.AnswerText(k.Question, r.Answers, r.Texts)));
            sb.Append('\n');
        }
        return sb.ToString();
    }

    // Bản lưu tạm chưa ghi đĩa, hoặc lần ghi trước lỗi: chờ Flush
    private readonly HashSet<string> _dirty = new(StringComparer.Ordinal);
    private string? _saveError;

    /// <summary>Không ghi được kết quả xuống đĩa (đầy đĩa, phần mềm diệt virus đang giữ file). Bài vẫn còn trong bộ nhớ và được ghi lại sau. Luồng bất kỳ.</summary>
    public event Action<QuizRecord, string>? SaveFailed;

    /// <summary>
    /// Ghi những gì chưa xuống đĩa: câu trả lời lưu tạm (Console tắt giữa giờ vẫn còn) và bản lần trước ghi lỗi. Gọi định kỳ.
    /// </summary>
    public void Flush()
    {
        List<string> ids;
        lock (_lock) ids = [.. _dirty];
        foreach (var id in ids)
            lock (_lock)
                if (_records.TryGetValue(id, out var r)) Save(r); else _dirty.Remove(id);
    }

    /// <summary>
    /// Ghi file .tmp rồi đổi tên. Lỗi ghi không ném ra ngoài: hàm này chạy trên luồng nhận của máy HS, ném lỗi là ngắt kết nối máy đó
    /// ngay lúc nộp bài.
    /// </summary>
    private void Save(QuizRecord record)
    {
        string path = Path.Combine(_stateDir, record.Args.Id + ".json");
        try
        {
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(record, QlpmJson.Options));
            File.Move(path + ".tmp", path, overwrite: true);
            _dirty.Remove(record.Args.Id);
            _saveError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _dirty.Add(record.Args.Id);
            if (_saveError == ex.Message) return; // đã báo, Flush còn thử lại
            _saveError = ex.Message;
            SaveFailed?.Invoke(record, ex.Message);
        }
    }
}
