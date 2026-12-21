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
    public string? Validate() => !StreamIds.IsValid(Id) ? "bad-id" : ExtraMinutes is < 0 or > 120 ? "bad-minutes" : null;
}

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

public static class QuizNames
{
    /// <summary>Bỏ khoảng trắng thừa, dựng lại dấu tiếng Việt về một dạng (gõ Unicode tổ hợp / dựng sẵn đều khớp).</summary>
    public static string Clean(string? name) =>
        string.Join(' ', (name ?? "").Normalize(NormalizationForm.FormC).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public static string Key(string? name) => Clean(name).ToLower(CultureInfo.GetCultureInfo("vi-VN"));

    public static bool Same(string? a, string? b) => Key(a) == Key(b);
}

public sealed partial class QuizBook
{
    /// <summary>Phòng chờ đổi (HS chọn / bỏ tên, GV gỡ tên, bắt đầu, thu bài).</summary>
    public event Action<QuizRecord>? LobbyChanged;
    /// <summary>Mỗi lần HS chọn / bỏ tên (máy, tên hoặc null, lỗi nếu bị từ chối): cho nhật ký giám sát.</summary>
    public event Action<QuizRecord, string, string?, string?>? JoinAttempted;

    /// <summary>Mở một ca thi ở phòng chờ. <paramref name="runId"/> null = kỳ thi mới (ca 1).</summary>
    public QuizRecord OpenSession(QuizStartArgs args, List<QuizKeyQuestion> key, string? runId, string? classId, string? className,
        string? paperId, IEnumerable<string> roster, bool allowOther, IEnumerable<string> machines)
    {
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

    /// <summary>Tên đã có máy chọn trong ca.</summary>
    public List<string> TakenNames(QuizRecord record)
    {
        lock (_lock) return record.Joined.Values.ToList();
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
                changed = record.Joined.Remove(machine);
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
                record.Joined[machine] = name;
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
                || !record.Joined.Remove(machine)) return false;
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
            added = record.Joined.Keys.Where(m => !record.Machines.Contains(m, StringComparer.OrdinalIgnoreCase))
                .Order(StringComparer.OrdinalIgnoreCase).ToList();
            record.Machines.AddRange(added);
            Save(record);
        }
        LobbyChanged?.Invoke(record);
        return added;
    }

    /// <summary>Số phút còn lại của bài đang thi (làm tròn lên, ít nhất 1) để gửi cho máy vào muộn.</summary>
    public int RemainingMinutes(QuizRecord record) =>
        Math.Max(1, (int)Math.Ceiling((record.Deadline - _time.GetUtcNow()).TotalMinutes));

    /// <summary>Cộng thêm giờ (tổng tối đa 120 phút). Trả tổng phút cộng thêm hoặc null nếu không được.</summary>
    public int? Extend(string quizId, int minutes)
    {
        lock (_lock)
        {
            if (!_records.TryGetValue(quizId, out var record) || record.StoppedAt is not null || record.InLobby
                || record.Args.Mode != QuizModes.Exam) return null;
            int total = Math.Clamp(record.ExtraMinutes + minutes, 0, 120);
            if (total == record.ExtraMinutes) return null;
            record.ExtraMinutes = total;
            Save(record);
            return total;
        }
    }

    /// <summary>Hủy ca còn ở phòng chờ (chưa ai làm bài): xóa hẳn khỏi lịch sử.</summary>
    public bool Cancel(string quizId)
    {
        lock (_lock)
        {
            if (!_records.TryGetValue(quizId, out var record) || !record.InLobby || record.Results.Count > 0) return false;
            _records.Remove(quizId);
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
                s.Results.TryGetValue(m, out var r);
                string name = s.Joined.GetValueOrDefault(m) ?? r?.StudentName ?? "";
                if (name.Length == 0 && r is null) continue;
                taken.Add((QuizNames.Clean(name), s, m, r));
            }
        }
        // mỗi tên một lần: ưu tiên bài đã nộp, rồi ca sau
        var best = taken.GroupBy(t => QuizNames.Key(t.Name))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(t => t.Result?.Final == true).ThenByDescending(t => t.Record.Session).First());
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
}
