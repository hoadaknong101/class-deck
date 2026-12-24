using System.Globalization;
using System.Text;
using QLPM.Core.Protocol;

namespace QLPM.Core.Classroom;

// ───────────── Thi theo ca ─────────────
// Phòng máy không đủ chỗ cho cả lớp nên một lớp thi thành nhiều ca. Mỗi ca là một QuizRecord (mã bài riêng) thuộc một
// "kỳ thi" (RunId): cùng đề, cùng lớp. Luồng một ca:
//   1. GV bấm "Mở ca thi": Console tạo bản ghi ở phòng chờ và gửi quiz.lobby (danh sách tên HS chưa thi) tới các máy.
//   2. HS bấm đúng tên mình: Agent gửi quiz-join; Console giữ tên (một tên chỉ một máy) và báo lại quiz-lobby cho cả phòng
//      để các máy khác thấy tên đã có người chọn. Bảng giám sát hiện tên + "Sẵn sàng".
//   3. GV bấm "Bắt đầu": quiz.start chỉ tới các máy đã chọn tên; lúc này mới tính giờ. Máy chọn tên muộn: "Đưa HS vào thi"
//      (nhận phần thời gian còn lại).
//   4. Thu bài: kết quả ca lưu như mọi bài thi. "Mở ca tiếp theo" giữ đề, lớp, tùy chọn; danh sách tên chỉ còn HS chưa nộp bài
//      ở các ca trước. Kết quả cả kỳ thi = gộp các ca.

/// <summary>quiz.lobby: phòng chờ của một ca thi. Máy HS hiện <see cref="Roster"/> để HS bấm chọn tên mình.</summary>
public sealed record QuizLobbyArgs(
    string Id,
    string Title,
    string? ClassName,
    List<string> Roster,
    bool AllowOther,
    int DurationMinutes,
    int QuestionCount,
    int Session = 1,
    /// <summary>Tên đã có máy khác chọn (lúc mở phòng chờ).</summary>
    List<string>? Taken = null)
{
    public const int MaxRoster = 200, MaxName = 80;

    public string? Validate()
    {
        if (!StreamIds.IsValid(Id)) return "bad-id";
        if (string.IsNullOrWhiteSpace(Title) || Title.Length > 100) return "bad-title";
        if ((ClassName?.Length ?? 0) > 40) return "bad-class";
        if (Roster is null || Roster.Count > MaxRoster || Roster.Any(n => string.IsNullOrWhiteSpace(n) || n.Length > MaxName)) return "bad-roster";
        if (Roster.Count == 0 && !AllowOther) return "bad-roster";
        if ((Taken?.Count ?? 0) > MaxRoster) return "bad-roster";
        if (DurationMinutes is < 1 or > 300) return "bad-duration";
        if (QuestionCount is < 0 or > QuizStartArgs.MaxQuestions) return "bad-questions";
        if (Session is < 1 or > 99) return "bad-session";
        return null;
    }
}

/// <summary>quiz.extend: tổng số phút cộng thêm (không phải phần cộng thêm lần này: gửi lại nhiều lần không cộng dồn).</summary>
public sealed record QuizExtendArgs(string Id, int ExtraMinutes)
{
    public const int MaxMinutes = 120;

    public string? Validate() => !StreamIds.IsValid(Id) ? "bad-id" : ExtraMinutes is < 0 or > MaxMinutes ? "bad-minutes" : null;
}

/// <summary>quiz.pause: tạm dừng (<see cref="Paused"/> true) / tiếp tục. <see cref="PausedSeconds"/>: tổng giây đã dừng các lần trước (tính trên máy GV).</summary>
public sealed record QuizPauseArgs(string Id, bool Paused, int PausedSeconds)
{
    public const int MaxSeconds = 12 * 3600;

    public string? Validate() => !StreamIds.IsValid(Id) ? "bad-id" : PausedSeconds is < 0 or > MaxSeconds ? "bad-seconds" : null;
}

public static class VariantModes
{
    /// <summary>Mỗi HS một bản trộn riêng.</summary>
    public const string PerStudent = "student";
    /// <summary>N mã đề (101, 102, …) chia lần lượt cho các máy: máy cạnh nhau khác mã đề.</summary>
    public const string Codes = "codes";
    /// <summary>Cả phòng một đề, không trộn.</summary>
    public const string None = "none";

    public static bool IsValid(string? m) => m is PerStudent or Codes or None;
    public const int FirstCode = 101, MaxCodes = 24;

    /// <summary>Hạt giống của một mã đề: cố định theo kỳ thi + mã đề (ca sau cùng mã đề thì cùng thứ tự).</summary>
    public static int SeedFor(string runId, string code)
    {
        unchecked
        {
            int h = 17;
            foreach (char c in runId + "#" + code) h = h * 31 + c;
            return h & 0x7fffffff;
        }
    }
}

public static class ReviewModes
{
    /// <summary>Không cho HS xem lại bài.</summary>
    public const string None = "none";
    /// <summary>Chỉ hiện câu đúng/sai của HS, không lộ đáp án.</summary>
    public const string Marks = "marks";
    /// <summary>Hiện cả đáp án đúng.</summary>
    public const string Answers = "answers";
    /// <summary>Đáp án đúng và lời giải.</summary>
    public const string Full = "full";
    /// <summary>Chỉ điểm (công bố điểm).</summary>
    public const string Score = "score";

    public static bool IsValid(string? m) => m is None or Marks or Answers or Full or Score;
}

public static class ReviewTimes
{
    /// <summary>Ngay sau khi HS nộp bài.</summary>
    public const string OnSubmit = "submit";
    /// <summary>Khi GV bấm Mở bài chữa.</summary>
    public const string OnPublish = "publish";
}

public static class RetakePolicies
{
    public const string Best = "best", Last = "last", First = "first";
    public static bool IsValid(string? p) => p is Best or Last or First;
}

/// <summary>Một câu trong bài chữa gửi HS (Kind, Image: thêm 24/12/2026, máy HS bản cũ bỏ qua). Trường đáp án / lời giải chỉ có khi chế độ xem lại cho phép.</summary>
public sealed record QuizReviewItem(int Number, string Text, string? Part, List<string> Choices, string Given, bool? Correct, double Got, double Points,
    string? Answer = null, string? Explanation = null, string? Kind = null, string? Image = null);

/// <summary>Console → Agent: điểm (công bố điểm) và/hoặc bài chữa của chính HS đó.</summary>
public sealed record QuizReviewMessage(string QuizId, string Title, string Mode, double? Score, double? MaxScore, List<QuizReviewItem> Items) : Message;

/// <summary>Agent → Console: HS chọn tên ở phòng chờ. <see cref="StudentName"/> null = bỏ chọn (chọn lại).</summary>
public sealed record QuizJoinMessage(string QuizId, string? StudentName) : Message;

/// <summary>
/// Console → Agent: trạng thái phòng chờ của máy này. <see cref="Joined"/>: tên máy này đang giữ (null: chưa chọn / GV gỡ);
/// <see cref="Taken"/>: mọi tên đã có máy chọn; <see cref="Error"/>: lý do từ chối lần chọn vừa rồi.
/// </summary>
public sealed record QuizLobbyMessage(string QuizId, string? Joined, List<string> Taken, string? Error = null) : Message;

public static class QuizJoinErrors
{
    public const string Taken = "taken", NotInRoster = "not-in-roster", BadName = "bad-name", Closed = "closed", Started = "started",
        Unknown = "unknown-quiz", NotInvited = "not-invited";

    public static string Text(string? error) => error switch
    {
        Taken => "Tên này đã có bạn khác chọn. Nếu đúng là tên em, hãy giơ tay báo giáo viên.",
        NotInRoster => "Tên không có trong danh sách lớp.",
        BadName => "Họ tên phải từ 2 đến 80 ký tự.",
        Closed => "Ca thi đã kết thúc.",
        Started => "Em đã vào làm bài, không đổi tên được.",
        NotInvited => "Máy này không có trong ca thi.",
        _ => "Không chọn được tên, thử lại.",
    };
}

/// <summary>Một dòng kết quả gộp của kỳ thi: mỗi HS một dòng, ca nào, máy nào; chưa thi thì <see cref="Record"/> null.</summary>
public sealed record ExamRunEntry(string StudentName, int Index, QuizRecord? Record, string? Machine, QuizResult? Result, bool InRoster);

/// <summary>Điểm theo nhóm dạng câu cho bảng điểm: trắc nghiệm (chọn đáp án, sắp xếp, nối, phân loại), Đúng/Sai, trả lời ngắn (cả điền khuyết).</summary>
public sealed record QuizBreakdown(double Choice, double TrueFalse, double Short, bool HasChoice, bool HasTrueFalse, bool HasShort)
{
    public static QuizBreakdown Of(IReadOnlyList<QuizKeyQuestion> key, QuizResult? r)
    {
        double c = 0, tf = 0, sh = 0;
        bool hc = false, htf = false, hs = false;
        foreach (var k in key)
        {
            double got = r is null ? 0 : QuizScoring.ScoreOne(k, r.Answers, r.Texts).Score;
            if (k.Question.IsTrueFalse) { tf += got; htf = true; }
            else if (k.Question.IsText) { sh += got; hs = true; }
            else { c += got; hc = true; }
        }
        return new QuizBreakdown(Math.Round(c, 2), Math.Round(tf, 2), Math.Round(sh, 2), hc, htf, hs);
    }
}

public enum QuizSyncKind { Lobby, Start, Stop }

/// <summary>Một việc cần gửi lại cho máy vừa kết nối (<see cref="QuizBook.SyncActions"/>). <see cref="Record"/> null: ca đã hủy.</summary>
public sealed record QuizSyncAction(string QuizId, QuizRecord? Record, QuizSyncKind Kind);

public static class QuizNames
{
    /// <summary>Bỏ khoảng trắng thừa, dựng lại dấu tiếng Việt về một dạng (gõ Unicode tổ hợp / dựng sẵn đều khớp).</summary>
    public static string Clean(string? name) =>
        string.Join(' ', (name ?? "").Normalize(NormalizationForm.FormC).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public static string Key(string? name) => Clean(name).ToLower(CultureInfo.GetCultureInfo("vi-VN"));

    public static bool Same(string? a, string? b) => Key(a) == Key(b);

    /// <summary>
    /// Danh sách tên để HS bấm chọn, cũng là khóa ghép kết quả với danh sách lớp nên mỗi dòng phải khác nhau. HS trùng họ tên được thêm số
    /// thứ tự trong lớp ("Nguyễn Văn An (STT 12)"); không thêm mã HS hay ngày sinh vì tên này hiện trên máy mọi HS. Tên quá dài thì cắt.
    /// </summary>
    public static List<string> Roster(IEnumerable<string> fullNames)
    {
        var names = fullNames.Select(Clean).ToList();
        var twice = names.Where(n => n.Length > 0).GroupBy(Key).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        const int room = 10; // chỗ cho " (STT 123)"
        return names.Select((n, i) => twice.Contains(Key(n)) ? $"{Cut(n, QuizLobbyArgs.MaxName - room)} (STT {i + 1})" : Cut(n, QuizLobbyArgs.MaxName))
            .Where(n => n.Length > 0).ToList();
    }

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max].TrimEnd();
}

public sealed partial class QuizBook
{
    /// <summary>Phòng chờ đổi (HS chọn / bỏ tên, GV gỡ tên, bắt đầu, thu bài).</summary>
    public event Action<QuizRecord>? LobbyChanged;
    /// <summary>Mỗi lần HS chọn / bỏ tên (máy, tên hoặc null, lỗi nếu bị từ chối): cho nhật ký giám sát.</summary>
    public event Action<QuizRecord, string, string?, string?>? JoinAttempted;

    /// <summary>Mở một ca thi ở phòng chờ. <paramref name="runId"/> null = kỳ thi mới (ca 1).</summary>
    public QuizRecord OpenSession(QuizStartArgs args, List<QuizKeyQuestion> key, string? runId, string? classId, string? className,
        string? paperId, IEnumerable<string> roster, bool allowOther, IEnumerable<string> machines, QuizSessionOptions? options = null)
    {
        options ??= new QuizSessionOptions();
        var now = _time.GetUtcNow();
        QuizRecord record;
        lock (_lock)
        {
            int session = runId is null ? 1 : _records.Values.Where(r => r.RunId == runId).Select(r => r.Session).DefaultIfEmpty(0).Max() + 1;
            record = new QuizRecord
            {
                Args = args, Key = key, StartedAt = now, OpenedAt = now, InLobby = true,
                RunId = runId ?? StreamIds.New(), Session = session, ClassId = classId, ClassName = className, PaperId = paperId,
                Roster = roster.Select(QuizNames.Clean).Where(n => n.Length > 0).ToList(), AllowOther = allowOther,
                LobbyMachines = machines.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                VariantMode = VariantModes.IsValid(options.VariantMode) ? options.VariantMode : VariantModes.PerStudent,
                SeedPerStudent = true,
                CodeCount = Math.Clamp(options.CodeCount, 1, VariantModes.MaxCodes),
                ReviewMode = ReviewModes.IsValid(options.ReviewMode) ? options.ReviewMode : ReviewModes.None,
                ReviewTime = options.ReviewTime == ReviewTimes.OnSubmit ? ReviewTimes.OnSubmit : ReviewTimes.OnPublish,
                RetakePolicy = RetakePolicies.IsValid(options.RetakePolicy) ? options.RetakePolicy : RetakePolicies.Best,
                AllowRetake = options.AllowRetake, SaveProgress = options.SaveProgress,
                LateLimitMinutes = Math.Clamp(options.LateLimitMinutes, 0, 300),
            };
            _records[args.Id] = record;
            Save(record);
        }
        return record;
    }

    /// <summary>Các ca của một kỳ thi, theo thứ tự ca.</summary>
    public IReadOnlyList<QuizRecord> SessionsOf(string runId)
    {
        lock (_lock) return _records.Values.Where(r => r.RunId == runId).OrderBy(r => r.Session).ToList();
    }

    /// <summary>Các kỳ thi (ca 1 đại diện… dùng ca mới nhất), mới nhất trước.</summary>
    public IReadOnlyList<IReadOnlyList<QuizRecord>> Runs
    {
        get
        {
            lock (_lock)
                return _records.Values.Where(r => r.RunId is not null).GroupBy(r => r.RunId!)
                    .Select(g => (IReadOnlyList<QuizRecord>)g.OrderBy(r => r.Session).ToList())
                    .OrderByDescending(g => g[^1].StartedAt).ToList();
        }
    }

    /// <summary>Tên HS đã nộp bài ở một ca của kỳ thi (trừ ca <paramref name="exceptQuizId"/>).</summary>
    public HashSet<string> DoneNames(string runId, string? exceptQuizId = null)
    {
        lock (_lock)
            return _records.Values.Where(r => r.RunId == runId && r.Args.Id != exceptQuizId)
                .SelectMany(r => r.Results.Values.Where(x => x.Final).Select(x => QuizNames.Key(x.StudentName)))
                .Where(n => n.Length > 0).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Lệnh mở phòng chờ của ca, kèm tên đã có máy chọn.</summary>
    public QuizLobbyArgs LobbyArgs(QuizRecord record) =>
        new(record.Args.Id, record.Args.Title, record.ClassName, record.Roster, record.AllowOther, record.Args.DurationMinutes, record.Key.Count,
            record.Session, TakenNames(record));

    /// <summary>Tên đã có máy chọn trong ca.</summary>
    public List<string> TakenNames(QuizRecord record)
    {
        return record.Joined.Values.ToList();
    }

    /// <summary>HS chọn / bỏ chọn tên. Trả trạng thái phòng chờ gửi lại cho máy đó.</summary>
    public QuizLobbyMessage Join(string machine, QuizJoinMessage message)
    {
        QuizRecord? record;
        lock (_lock) record = _records.GetValueOrDefault(message.QuizId ?? "");
        if (record is null || !record.IsSession) return new QuizLobbyMessage(message.QuizId ?? "", null, [], QuizJoinErrors.Unknown);
        QuizLobbyMessage Reply(string? error)
        {
            if (error is not null) JoinAttempted?.Invoke(record, machine, message.StudentName, error);
            return new(record.Args.Id, record.Joined.GetValueOrDefault(machine), TakenNames(record), error);
        }
        bool changed;
        lock (_lock)
        {
            if (record.StoppedAt is not null) return Reply(QuizJoinErrors.Closed);
            if (!record.LobbyMachines.Contains(machine, StringComparer.OrdinalIgnoreCase)) return Reply(QuizJoinErrors.NotInvited);
            if (record.Machines.Contains(machine, StringComparer.OrdinalIgnoreCase)) return Reply(QuizJoinErrors.Started);
            if (message.StudentName is null)
            {
                changed = record.Joined.ContainsKey(machine);
                if (changed) record.Joined = Without(record.Joined, machine);
            }
            else
            {
                string name = QuizNames.Clean(message.StudentName);
                var inRoster = record.Roster.FirstOrDefault(n => QuizNames.Same(n, name));
                if (inRoster is not null) name = inRoster;
                else if (!record.AllowOther) return Reply(QuizJoinErrors.NotInRoster);
                else if (name.Length is < 2 or > QuizLobbyArgs.MaxName) return Reply(QuizJoinErrors.BadName);
                if (record.Joined.Any(kv => !string.Equals(kv.Key, machine, StringComparison.OrdinalIgnoreCase) && QuizNames.Same(kv.Value, name)))
                    return Reply(QuizJoinErrors.Taken);
                changed = record.Joined.GetValueOrDefault(machine) != name;
                record.Joined = new(record.Joined) { [machine] = name };
            }
            if (changed) Save(record);
        }
        if (changed)
        {
            JoinAttempted?.Invoke(record, machine, record.Joined.GetValueOrDefault(machine), null);
            LobbyChanged?.Invoke(record);
        }
        return Reply(null);
    }

    /// <summary>GV gỡ tên một máy (HS chọn nhầm). Máy đã vào làm bài thì không gỡ được.</summary>
    public bool Unjoin(string quizId, string machine)
    {
        QuizRecord? record;
        lock (_lock)
        {
            record = _records.GetValueOrDefault(quizId);
            if (record is null || record.StoppedAt is not null || record.Machines.Contains(machine, StringComparer.OrdinalIgnoreCase)
                || !record.Joined.ContainsKey(machine)) return false;
            record.Joined = Without(record.Joined, machine);
            Save(record);
        }
        LobbyChanged?.Invoke(record);
        return true;
    }

    /// <summary>
    /// Đưa các máy đã chọn tên vào làm bài. Lần đầu (GV bấm Bắt đầu) thì bắt đầu tính giờ.
    /// Trả các máy mới được đưa vào (đã chọn tên, chưa nhận đề).
    /// </summary>
    public IReadOnlyList<string> Begin(string quizId)
    {
        QuizRecord? record;
        List<string> added;
        lock (_lock)
        {
            record = _records.GetValueOrDefault(quizId);
            if (record is null || record.StoppedAt is not null) return [];
            if (record.InLobby)
            {
                record.InLobby = false;
                record.StartedAt = _time.GetUtcNow();
            }
            bool first = record.Machines.Count == 0;
            added = record.Joined.Keys.Where(m => !record.Machines.Contains(m, StringComparer.OrdinalIgnoreCase))
                .Order(StringComparer.OrdinalIgnoreCase).ToList();
            record.Machines = [.. record.Machines, .. added];
            AssignCodes(record, added);
            if (!first || _time.GetUtcNow() - record.StartedAt > TimeSpan.FromSeconds(30))
            {
                var notes = new Dictionary<string, string>(record.Notes, StringComparer.OrdinalIgnoreCase);
                foreach (var m in added) notes.TryAdd(m, "Vào muộn");
                record.Notes = notes;
            }
            Save(record);
        }
        LobbyChanged?.Invoke(record);
        return added;
    }

    /// <summary>Ca đã chạy bao lâu (giây, kể cả lúc tạm dừng) để gửi cho máy vào trễ / vào lại.</summary>
    public int ElapsedSeconds(QuizRecord record) => Math.Clamp((int)(_time.GetUtcNow() - record.StartedAt).TotalSeconds, 0, 12 * 3600);

    /// <summary>HS vừa chọn tên sau khi bắt đầu còn trong giới hạn vào trễ: tự vào thi không cần GV.</summary>
    public bool CanAutoStart(QuizRecord record) =>
        record is { InLobby: false, StoppedAt: null } && _time.GetUtcNow() - record.StartedAt <= TimeSpan.FromMinutes(record.LateLimitMinutes);

    /// <summary>Tạm dừng / tiếp tục. Trả true nếu đổi trạng thái.</summary>
    public bool SetPaused(string quizId, bool paused)
    {
        lock (_lock)
        {
            if (!_records.TryGetValue(quizId, out var r) || r.InLobby || r.StoppedAt is not null || r.IsPaused == paused) return false;
            var now = _time.GetUtcNow();
            if (paused) r.PausedAt = now;
            else
            {
                r.PausedSeconds += Math.Max(0, (int)Math.Round((now - r.PausedAt!.Value).TotalSeconds));
                r.PausedAt = null;
            }
            Save(r);
            return true;
        }
    }

    /// <summary>GV thêm máy vào phòng chờ của ca (máy mới bật, máy ngoài phạm vi lúc mở ca).</summary>
    public bool AddLobbyMachine(string quizId, string machine)
    {
        lock (_lock)
        {
            if (!_records.TryGetValue(quizId, out var r) || r.StoppedAt is not null || r.LobbyMachines.Contains(machine, StringComparer.OrdinalIgnoreCase)) return false;
            r.LobbyMachines = [.. r.LobbyMachines, machine];
            Save(r);
            return true;
        }
    }

    /// <summary>
    /// GV gán tên cho máy (đưa HS vào thi không cần chọn tên). Tên đang ở máy khác: máy đó chưa làm bài thì bỏ tên ở đó;
    /// đã làm bài mà chưa nộp (máy hỏng, mất kết nối) thì HS đổi sang máy này, bài từ máy cũ không nhận nữa.
    /// Trả lỗi hoặc null; <paramref name="movedFrom"/> là máy cũ khi đổi máy.
    /// </summary>
    public string? Assign(string quizId, string machine, string name, out string? movedFrom)
    {
        movedFrom = null;
        QuizRecord? record;
        lock (_lock)
        {
            record = _records.GetValueOrDefault(quizId);
            if (record is null || record.StoppedAt is not null) return QuizJoinErrors.Closed;
            name = QuizNames.Clean(name);
            if (name.Length is < 2 or > QuizLobbyArgs.MaxName) return QuizJoinErrors.BadName;
            if (record.Roster.FirstOrDefault(n => QuizNames.Same(n, name)) is { } inRoster) name = inRoster;
            if (record.Results.TryGetValue(machine, out var mine) && mine.Final) return QuizJoinErrors.Started;
            if (record.Machines.Contains(machine, StringComparer.OrdinalIgnoreCase) && record.Joined.TryGetValue(machine, out var current)
                && !QuizNames.Same(current, name)) return QuizJoinErrors.Started; // máy đang làm bài của HS khác
            var other = record.Joined.FirstOrDefault(kv => !string.Equals(kv.Key, machine, StringComparison.OrdinalIgnoreCase) && QuizNames.Same(kv.Value, name)).Key;
            if (other is not null)
            {
                if (record.Results.TryGetValue(other, out var r) && r.Final) return QuizJoinErrors.Taken; // HS đã nộp ở máy kia
                record.Joined = Without(record.Joined, other);
                if (record.Machines.Contains(other, StringComparer.OrdinalIgnoreCase))
                {
                    record.Transferred = new(record.Transferred) { [other] = machine };
                    record.Notes = new(record.Notes) { [machine] = "Đổi từ máy " + other };
                    // mang theo phần đã làm và mã đề: HS làm tiếp ở máy mới
                    var results = new Dictionary<string, QuizResult>(record.Results, StringComparer.OrdinalIgnoreCase);
                    results.Remove(machine);
                    if (results.Remove(other, out var draft)) results[machine] = draft with { Machine = machine };
                    record.Results = results;
                    if (record.Codes.TryGetValue(other, out var code)) record.Codes = new(record.Codes) { [machine] = code };
                    movedFrom = other;
                }
            }
            // máy này trước đó là của HS đã chuyển đi: bài làm dở của em ấy (nếu còn) không phải của em mới
            if (movedFrom is null && record.Results.TryGetValue(machine, out var stale) && !QuizNames.Same(stale.StudentName, name))
                record.Results = Without(record.Results, machine);
            if (!record.LobbyMachines.Contains(machine, StringComparer.OrdinalIgnoreCase)) record.LobbyMachines = [.. record.LobbyMachines, machine];
            record.Transferred = Without(record.Transferred, machine);
            record.Joined = new(record.Joined) { [machine] = name };
            Save(record);
        }
        LobbyChanged?.Invoke(record);
        return null;
    }

    public void SetNote(string quizId, string machine, string note)
    {
        lock (_lock)
        {
            if (!_records.TryGetValue(quizId, out var r)) return;
            r.Notes = new(r.Notes) { [machine] = note };
            Save(r);
        }
    }

    /// <summary>Máy đã nhận đề mà chưa nộp: gửi lại đề (máy HS khởi động lại, Agent mất bài). Ghi nhãn "Vào lại".</summary>
    public bool MarkRejoin(string quizId, string machine)
    {
        lock (_lock)
        {
            if (!_records.TryGetValue(quizId, out var r) || r.StoppedAt is not null || !r.Machines.Contains(machine, StringComparer.OrdinalIgnoreCase)
                || (r.Results.TryGetValue(machine, out var x) && x.Final)) return false;
            r.Notes = new(r.Notes) { [machine] = "Vào lại" };
            Save(r);
            return true;
        }
    }

    /// <summary>Mã đề cho các máy sắp nhận đề (lần lượt 101, 102, … theo tên máy để máy cạnh nhau khác mã).</summary>
    private void AssignCodes(QuizRecord record, IReadOnlyList<string> machines)
    {
        if (record.VariantMode == VariantModes.None) return;
        var codes = new Dictionary<string, string>(record.Codes, StringComparer.OrdinalIgnoreCase);
        if (record.VariantMode == VariantModes.PerStudent)
        {
            foreach (var m in machines) codes.TryAdd(m, "Riêng");
            record.Codes = codes;
            return;
        }
        int count = Math.Clamp(record.CodeCount, 1, VariantModes.MaxCodes);
        int next = codes.Count;
        foreach (var m in machines)
            if (!codes.ContainsKey(m)) codes[m] = (VariantModes.FirstCode + next++ % count).ToString(CultureInfo.InvariantCulture);
        record.Codes = codes;
    }

    private static Dictionary<string, T> Without<T>(Dictionary<string, T> from, string machine)
    {
        var d = new Dictionary<string, T>(from, StringComparer.OrdinalIgnoreCase);
        d.Remove(machine);
        return d;
    }

    /// <summary>Tổng giây đã tạm dừng tới lúc này, gồm cả lần đang dừng.</summary>
    public int PausedSecondsNow(QuizRecord record)
    {
        int now = record.PausedAt is { } p ? Math.Max(0, (int)Math.Round((_time.GetUtcNow() - p).TotalSeconds)) : 0;
        return Math.Min(record.PausedSeconds + now, QuizPauseArgs.MaxSeconds);
    }

    /// <summary>
    /// Đề gửi cho một máy: mã đề / hạt giống trộn. <paramref name="late"/> (vào trễ, vào lại, đổi máy): kèm thời gian đã chạy, phút cộng thêm,
    /// trạng thái tạm dừng, tên và phần HS đã làm.
    /// </summary>
    public QuizStartArgs ArgsFor(QuizRecord record, string machine, bool late)
    {
        var a = record.Args;
        string? code = record.Codes.GetValueOrDefault(machine);
        var draft = late && record.Results.TryGetValue(machine, out var saved) && !saved.Final ? saved : null;
        return a with
        {
            Seed = SeedOf(record, machine),
            Code = record.VariantMode == VariantModes.Codes ? code : null,
            ShuffleQuestions = record.VariantMode != VariantModes.None && a.ShuffleQuestions,
            ShuffleChoices = record.VariantMode != VariantModes.None && a.ShuffleChoices,
            ElapsedSeconds = late ? ElapsedSeconds(record) : 0,
            ExtraMinutes = late ? record.ExtraMinutes : 0,
            PausedSeconds = late ? PausedSecondsNow(record) : 0,
            Paused = late && record.IsPaused,
            StudentName = late ? record.Joined.GetValueOrDefault(machine) ?? (draft?.StudentName is { Length: > 0 } n ? n : null) : null,
            Answers = draft?.Answers,
            Texts = draft?.Texts,
        };
    }

    /// <summary>
    /// Hạt giống trộn đề của một máy. Theo tên HS nên máy nối lại hoặc HS đổi máy vẫn thấy đúng thứ tự cũ. Null: không trộn, hoặc máy HS tự trộn.
    /// </summary>
    private static int? SeedOf(QuizRecord record, string machine) => record.VariantMode switch
    {
        VariantModes.Codes when record.Codes.GetValueOrDefault(machine) is { } code => VariantModes.SeedFor(record.RunId ?? record.Args.Id, code),
        VariantModes.PerStudent when record.SeedPerStudent =>
            VariantModes.SeedFor(record.Args.Id, QuizNames.Key(record.Joined.GetValueOrDefault(machine) ?? machine)),
        _ => null,
    };

    /// <summary>Cộng thêm giờ (tổng tối đa 120 phút). Trả tổng phút cộng thêm hoặc null nếu không được.</summary>
    public int? Extend(string quizId, int minutes)
    {
        lock (_lock)
        {
            if (!_records.TryGetValue(quizId, out var record) || record.StoppedAt is not null || record.InLobby
                || record.Args.Mode != QuizModes.Exam) return null;
            int total = Math.Clamp(record.ExtraMinutes + minutes, 0, QuizExtendArgs.MaxMinutes);
            if (total == record.ExtraMinutes) return null;
            record.ExtraMinutes = total;
            Save(record);
            return total;
        }
    }

    // Ca đã hủy trong lần chạy này: máy lúc đó mất kết nối còn mở phòng chờ, nối lại thì phải đóng
    private readonly Dictionary<string, List<string>> _canceled = new(StringComparer.Ordinal);

    /// <summary>Quá hạn này sau khi hết giờ / thu bài thì không còn đồng bộ lại cho máy vừa kết nối.</summary>
    private static readonly TimeSpan SyncAfterStop = TimeSpan.FromHours(6), PollLife = TimeSpan.FromMinutes(45);

    /// <summary>
    /// Việc phải gửi lại cho một máy vừa kết nối (rớt mạng, khởi động lại, Console mở lại) để nó đúng trạng thái các bài đang mở:
    /// mở phòng chờ, phát đề (kèm cộng giờ / tạm dừng / bài làm dở), hoặc thu bài. Agent nhận trùng thì chỉ cập nhật, không mở thêm.
    /// </summary>
    public IReadOnlyList<QuizSyncAction> SyncActions(string machine)
    {
        var now = _time.GetUtcNow();
        var list = new List<QuizSyncAction>();
        bool In(List<string> machines) => machines.Contains(machine, StringComparer.OrdinalIgnoreCase);
        lock (_lock)
        {
            foreach (var (id, machines) in _canceled)
                if (In(machines)) list.Add(new(id, null, QuizSyncKind.Stop));
            foreach (var r in _records.Values.OrderBy(r => r.StartedAt))
            {
                bool started = In(r.Machines), waiting = !started && In(r.LobbyMachines);
                if (!started && !waiting || started && r.Submitted(machine)) continue;
                if (r.StoppedAt is { } stopped)
                {
                    if (now - stopped < SyncAfterStop) list.Add(new(r.Args.Id, r, QuizSyncKind.Stop));
                }
                else if (r.Transferred.ContainsKey(machine)) list.Add(new(r.Args.Id, r, QuizSyncKind.Stop));
                else if (waiting)
                {
                    if (now - r.StartedAt < SyncAfterStop) list.Add(new(r.Args.Id, r, QuizSyncKind.Lobby));
                }
                else if (r.Args.Mode == QuizModes.Exam ? r.IsPaused || r.DeadlineAt(now) > now : now - r.StartedAt < PollLife)
                    list.Add(new(r.Args.Id, r, QuizSyncKind.Start));
            }
        }
        return list;
    }

    /// <summary>Hủy ca còn ở phòng chờ (chưa ai làm bài): xóa hẳn khỏi lịch sử.</summary>
    public bool Cancel(string quizId)
    {
        lock (_lock)
        {
            if (!_records.TryGetValue(quizId, out var record) || !record.InLobby || record.Results.Count > 0) return false;
            _records.Remove(quizId);
            _canceled[quizId] = record.LobbyMachines;
            try { File.Delete(Path.Combine(_stateDir, quizId + ".json")); }
            catch (IOException) { }
            return true;
        }
    }

    /// <summary>
    /// Kết quả gộp của kỳ thi: mỗi HS trong <paramref name="classList"/> một dòng (chưa thi: không có ca), thêm HS ngoài danh sách
    /// đã thi. HS thi nhiều lần (ca trước không nộp được) lấy lần đã nộp gần nhất.
    /// </summary>
    public IReadOnlyList<ExamRunEntry> RunResults(string runId, IReadOnlyList<string>? classList)
    {
        var sessions = SessionsOf(runId);
        var taken = new List<(string Name, QuizRecord Record, string Machine, QuizResult? Result)>();
        foreach (var s in sessions)
        {
            var machines = s.Machines.Concat(s.Results.Keys).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var m in machines)
            {
                if (s.Transferred.ContainsKey(m)) continue; // HS đã đổi sang máy khác
                s.Results.TryGetValue(m, out var r);
                string name = s.Joined.GetValueOrDefault(m) ?? r?.StudentName ?? "";
                if (name.Length == 0 && r is null) continue;
                taken.Add((QuizNames.Clean(name), s, m, r));
            }
        }
        // mỗi tên một lần: ưu tiên bài đã nộp; nhiều bài đã nộp thì theo cách lấy điểm của kỳ thi (cao nhất / lần cuối / lần đầu)
        string policy = sessions.Count > 0 ? sessions[^1].RetakePolicy : RetakePolicies.Best;
        var best = taken.GroupBy(t => QuizNames.Key(t.Name)).ToDictionary(g => g.Key, g =>
        {
            var finals = g.Where(t => t.Result?.Final == true).ToList();
            if (finals.Count == 0) return g.OrderByDescending(t => t.Record.Session).First();
            return policy switch
            {
                RetakePolicies.First => finals.OrderBy(t => t.Result!.UpdatedAt).First(),
                RetakePolicies.Last => finals.OrderByDescending(t => t.Result!.UpdatedAt).First(),
                _ => finals.OrderByDescending(t => t.Result!.Score ?? 0).ThenBy(t => t.Result!.UpdatedAt).First(),
            };
        });
        var list = new List<ExamRunEntry>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        int index = 0;
        foreach (var name in classList ?? [])
        {
            string key = QuizNames.Key(name);
            if (!used.Add(key)) continue;
            index++;
            if (best.TryGetValue(key, out var t)) list.Add(new ExamRunEntry(QuizNames.Clean(name), index, t.Record, t.Machine, t.Result, true));
            else list.Add(new ExamRunEntry(QuizNames.Clean(name), index, null, null, null, true));
        }
        foreach (var (key, t) in best.Where(kv => !used.Contains(kv.Key)).OrderBy(kv => kv.Value.Record.Session).ThenBy(kv => kv.Value.Name, StringComparer.CurrentCulture))
            list.Add(new ExamRunEntry(t.Name.Length > 0 ? t.Name : "(không tên)", ++index, t.Record, t.Machine, t.Result, false));
        return list;
    }

    /// <summary>Đánh dấu đã công bố điểm / mở bài chữa.</summary>
    public void MarkPublished(string quizId, bool review)
    {
        lock (_lock)
        {
            if (!_records.TryGetValue(quizId, out var r)) return;
            if (review) r.ReviewPublishedAt = _time.GetUtcNow(); else r.ScoresPublishedAt = _time.GetUtcNow();
            Save(r);
        }
    }

    /// <summary>
    /// Bài chữa của một máy theo <paramref name="mode"/>: Score = chỉ điểm; Marks = câu đúng/sai; Answers = thêm đáp án; Full = thêm lời giải.
    /// Số câu và chữ A, B, C theo đúng đề máy đó đã hiện. Null nếu máy chưa nộp.
    /// </summary>
    public static QuizReviewMessage? BuildReview(QuizRecord record, string machine, string mode)
    {
        if (!record.Results.TryGetValue(machine, out var r) || !r.Final) return null;
        var items = new List<QuizReviewItem>();
        if (mode is ReviewModes.Marks or ReviewModes.Answers or ReviewModes.Full)
        {
            int n = 0;
            int? seed = SeedOf(record, machine);
            var keys = record.Key.ToDictionary(k => k.Question.Id);
            foreach (var (q, order) in QuizOrder.Build(record.Key.Select(k => k.Question).ToList(), seed,
                         seed is not null && record.Args.ShuffleQuestions, seed is not null && record.Args.ShuffleChoices))
            {
                n++;
                var k = keys[q.Id];
                var (got, full) = QuizScoring.ScoreOne(k, r.Answers, r.Texts);
                bool reveal = mode is ReviewModes.Answers or ReviewModes.Full;
                items.Add(new QuizReviewItem(n, k.Question.Text.Replace(QuizKinds.BlankToken, "____"), k.Question.Part, order.Select(i => q.Choices[i]).ToList(),
                    ReviewText(q, order, r.Answers.GetValueOrDefault(q.Id)) ?? QuizScoring.AnswerText(q, r.Answers, r.Texts), full, got, q.Points,
                    reveal ? ReviewText(q, order, k.Correct) ?? KeyText(k) : null, mode == ReviewModes.Full ? k.Explanation : null, q.Kind, q.Image));
            }
        }
        return new QuizReviewMessage(record.Args.Id, record.Args.Title, mode, r.Score, r.Max, items);
    }

    /// <summary>
    /// Câu chọn phương án: chữ cái theo thứ tự HS đã thấy. Nối cột / phân loại: mỗi dòng một cặp có đủ chữ, vì bài chữa không vẽ lại cột phải.
    /// Null: dạng khác, hoặc chưa trả lời.
    /// </summary>
    private static string? ReviewText(QuizQuestion q, List<int> order, List<int>? picked)
    {
        if (picked is null) return null;
        if (q.IsMapping)
            return string.Join("\n", order.Select((row, at) => $"{at + 1}. {q.Choices[row]} → " +
                (row < picked.Count && picked[row] >= 0 && picked[row] < (q.Options?.Count ?? 0) ? q.Options![picked[row]] : "(bỏ trống)")));
        return q.Kind is null or QuizKinds.Choice ? string.Concat(picked.Select(i => order.IndexOf(i)).Where(i => i >= 0).Order().Select(i => (char)('A' + i))) : null;
    }

    /// <summary>Đáp án đúng dạng chữ: "B", "AC", "ĐSĐS", câu trả lời chấp nhận, thứ tự đúng…</summary>
    public static string KeyText(QuizKeyQuestion k)
    {
        var q = k.Question;
        if (q.IsShort) return (k.Answer ?? "").Replace(";", " hoặc ");
        if (q.IsFill) return (k.Answer ?? "").Replace(";", " hoặc ").Replace("\n", " | ");
        if (q.IsTrueFalse) return string.Concat(q.Choices.Select((_, i) => k.Correct.Contains(i) ? 'Đ' : 'S'));
        if (q.IsOrder) return string.Join(" → ", k.Correct.Select(i => i >= 0 && i < q.Choices.Count ? q.Choices[i] : "?"));
        if (q.IsMapping) return string.Join(", ", k.Correct.Select((v, i) => $"{i + 1}–{(v < 0 ? "?" : ((char)('a' + v)).ToString())}"));
        return string.Concat(k.Correct.Order().Select(i => (char)('A' + i)));
    }
}

/// <summary>Tùy chọn của ca thi (cột trái trang Thi trắc nghiệm).</summary>
public sealed record QuizSessionOptions(
    string VariantMode = VariantModes.PerStudent,
    int CodeCount = 4,
    string ReviewMode = ReviewModes.None,
    string ReviewTime = ReviewTimes.OnPublish,
    string RetakePolicy = RetakePolicies.Best,
    bool AllowRetake = false,
    bool SaveProgress = true,
    int LateLimitMinutes = 10);
