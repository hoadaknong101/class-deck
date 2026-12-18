using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using QLPM.Core.Protocol;

namespace QLPM.Core.Classroom;

/// <summary>Câu hỏi gửi tới máy HS: KHÔNG có đáp án (đáp án chỉ ở máy GV, chấm trên Console).</summary>
public sealed record QuizQuestion(string Id, string Text, List<string> Choices, bool Multiple = false, double Points = 1);

/// <summary>Câu hỏi kèm đáp án (chỉ trên máy GV).</summary>
public sealed record QuizKeyQuestion(QuizQuestion Question, List<int> Correct);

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
    ExamLockdown? Lockdown = null)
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
        if (Lockdown is not null && (Mode != QuizModes.Exam || Lockdown.Validate() is not null)) return "bad-lockdown";
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var q in Questions)
        {
            if (q is null || string.IsNullOrWhiteSpace(q.Id) || q.Id.Length > 16 || !ids.Add(q.Id)) return "bad-question-id";
            if (string.IsNullOrWhiteSpace(q.Text) || q.Text.Length > 2000) return "bad-question-text";
            if (q.Choices is not { Count: >= 2 } || q.Choices.Count > MaxChoices || q.Choices.Any(c => string.IsNullOrWhiteSpace(c) || c.Length > 500)) return "bad-choices";
            if (q.Points is < 0 or > 100 || double.IsNaN(q.Points)) return "bad-points";
        }
        return null;
    }
}

/// <summary>quiz.stop: hết giờ / GV thu bài: máy HS nộp ngay câu trả lời hiện có và đóng cửa sổ thi.</summary>
public sealed record QuizStopArgs(string Id);

/// <summary>
/// Agent → Console: câu trả lời (chỉ số lựa chọn THEO THỨ TỰ GỐC, không theo thứ tự đã xáo trên máy HS).
/// Gửi mỗi khi HS chọn (lưu tạm) và lần cuối với <see cref="Final"/> khi nộp/hết giờ.
/// </summary>
public sealed record QuizAnswerMessage(string QuizId, string StudentName, Dictionary<string, List<int>> Answers, bool Final) : Message;

/// <summary>Console → Agent sau bài nộp cuối: đã nhận, kèm điểm nếu GV cho xem.</summary>
public sealed record QuizAckMessage(string QuizId, bool Ok, string? Error = null, double? Score = null, double? MaxScore = null) : Message;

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

/// <summary>Chấm điểm: câu chọn một/nhiều đáp án, đúng hoàn toàn mới được điểm.</summary>
public static class QuizScoring
{
    public static (double Score, double Max, int Correct) Score(IReadOnlyList<QuizKeyQuestion> key, IReadOnlyDictionary<string, List<int>>? answers)
    {
        double score = 0, max = 0;
        int correct = 0;
        foreach (var k in key)
        {
            max += k.Question.Points;
            if (answers is null || !answers.TryGetValue(k.Question.Id, out var given) || given is null) continue;
            if (given.Distinct().OrderBy(i => i).SequenceEqual(k.Correct.OrderBy(i => i)))
            {
                score += k.Question.Points;
                correct++;
            }
        }
        return (Math.Round(score, 2), max, correct);
    }

    /// <summary>Bỏ câu lạ, chỉ số ngoài phạm vi, chọn nhiều ở câu một đáp án.</summary>
    public static Dictionary<string, List<int>> Sanitize(IReadOnlyList<QuizQuestion> questions, Dictionary<string, List<int>>? answers)
    {
        var clean = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        if (answers is null) return clean;
        foreach (var q in questions)
        {
            if (!answers.TryGetValue(q.Id, out var given) || given is null) continue;
            var valid = given.Where(i => i >= 0 && i < q.Choices.Count).Distinct().OrderBy(i => i).ToList();
            if (valid.Count == 0 || (!q.Multiple && valid.Count > 1)) continue;
            clean[q.Id] = valid;
        }
        return clean;
    }
}

public sealed record QuizResult(string Machine, string StudentName, Dictionary<string, List<int>> Answers, bool Final,
    DateTimeOffset UpdatedAt, double? Score, double Max, int Correct);

public sealed class QuizRecord
{
    public required QuizStartArgs Args { get; init; }
    public required List<QuizKeyQuestion> Key { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? StoppedAt { get; set; }
    public List<string> Machines { get; init; } = [];
    public Dictionary<string, QuizResult> Results { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Sự kiện thi nghiêm ngặt (rời cửa sổ, đóng ứng dụng cấm, mất kết nối…), theo thời gian.</summary>
    public List<ExamEventRecord> Events { get; init; } = [];

    /// <summary>Số lần vi phạm của một máy (cộng dồn Count).</summary>
    public int Violations(string machine) => Events.Where(e => string.Equals(e.Machine, machine, StringComparison.OrdinalIgnoreCase)
                                                               && ExamEventKinds.IsViolation(e.Kind)).Sum(e => e.Count);
}

public sealed record ExamEventRecord(string Machine, string Kind, string? Detail, int Count, DateTimeOffset At, DateTimeOffset ReceivedAt)
{
    public string Text => ExamEventKinds.Describe(Kind, Detail) + (Count > 1 ? $" (×{Count})" : "");
}

/// <summary>Console: các bài thi/bình chọn và kết quả từng máy, lưu JSON; xuất CSV mở bằng Excel.</summary>
public sealed class QuizBook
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
            r.StoppedAt = _time.GetUtcNow();
            Save(r);
        }
    }

    /// <summary>Ghi câu trả lời. Trả ack cho bài nộp cuối (null với lưu tạm).</summary>
    public QuizAckMessage? Accept(string machine, QuizAnswerMessage message)
    {
        QuizRecord? record;
        lock (_lock) record = _records.GetValueOrDefault(message.QuizId);
        if (record is null) return message.Final ? new QuizAckMessage(message.QuizId, false, "unknown-quiz") : null;
        var questions = record.Key.Select(k => k.Question).ToList();
        var answers = QuizScoring.Sanitize(questions, message.Answers);
        string name = (message.StudentName ?? "").Trim();
        if (name.Length > 80) name = name[..80];
        QuizResult result;
        lock (_lock)
        {
            if (record.Results.TryGetValue(machine, out var previous) && previous.Final)
                return message.Final ? new QuizAckMessage(message.QuizId, true, null, previous.Score, previous.Max) : null; // đã nộp: không sửa được
            // GV đã kết thúc: chỉ nhận bản nộp cuối (máy HS tự nộp khi nhận quiz.stop), không nhận lưu tạm
            if (record.StoppedAt is { } stopped && !message.Final && _time.GetUtcNow() > stopped) return null;
            bool scored = record.Args.Mode == QuizModes.Exam;
            var (score, max, correct) = scored ? QuizScoring.Score(record.Key, answers) : (0, 0, 0);
            result = new QuizResult(machine, name, answers, message.Final, _time.GetUtcNow(), scored ? score : null, max, correct);
            record.Results[machine] = result;
            if (message.Final) Save(record);
        }
        ResultChanged?.Invoke(record, result);
        if (!message.Final) return null;
        bool show = record.Args.ShowScore && record.Args.Mode == QuizModes.Exam;
        return new QuizAckMessage(message.QuizId, true, null, show ? result.Score : null, show ? result.Max : null);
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
        lock (_lock) record = _records.GetValueOrDefault(message.QuizId);
        if (record is null || !record.Machines.Contains(machine, StringComparer.OrdinalIgnoreCase)) return null;
        var now = _time.GetUtcNow();
        // Đồng hồ máy HS có thể lệch: chỉ tin trong ±5 phút, không thì lấy giờ máy GV.
        var at = (message.At - now).Duration() <= TimeSpan.FromMinutes(5) ? message.At : now;
        var ev = new ExamEventRecord(machine, message.Kind, message.Detail, message.Count, at, now);
        lock (_lock)
        {
            if (record.Events.Count(e => string.Equals(e.Machine, machine, StringComparison.OrdinalIgnoreCase)) >= MaxEventsPerMachine) return null;
            record.Events.Add(ev);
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
            {
                string answer = r is not null && r.Answers.TryGetValue(k.Question.Id, out var a) ? string.Concat(a.Select(i => (char)('A' + i))) : "";
                sb.Append(',').Append(answer);
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    private void Save(QuizRecord record)
    {
        string path = Path.Combine(_stateDir, record.Args.Id + ".json");
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(record, QlpmJson.Options));
        File.Move(path + ".tmp", path, overwrite: true);
    }
}
