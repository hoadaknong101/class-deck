using System.Globalization;
using QLPM.Core.Protocol;

namespace QLPM.Core.Classroom;

/// <summary>Kết quả chấm của một đích chấm: một em (<c>hs:số</c>), một lần nộp ngoài danh sách (<c>nop:id</c>) hoặc một máy (<c>may:TÊN</c>).</summary>
public sealed record AssignmentGrade(string Key)
{
    /// <summary>0 đến 10, tối đa hai số lẻ. Null khi GV chỉ nhận xét hoặc chỉ gửi file chữa.</summary>
    public decimal? Score { get; init; }
    public string? Comment { get; init; }
    /// <summary>File đã chữa. <c>TransferId</c> là tên bản chép trong kho.</summary>
    public IReadOnlyList<AssignmentFile> Files { get; init; } = [];
    /// <summary>Lần nộp được chấm, null là chấm khi chưa nộp.</summary>
    public string? SubmissionId { get; init; }
    /// <summary>GV chấm riêng, không theo bạn nộp chung.</summary>
    public bool Split { get; init; }
    public DateTimeOffset GradedAt { get; init; }
    /// <summary>Tăng mỗi lần đổi điểm, nhận xét, file.</summary>
    public int Revision { get; init; }
    /// <summary>0 là chưa trả.</summary>
    public int ReturnedRevision { get; init; }
    public DateTimeOffset? ReturnedAt { get; init; }
    public string? ReturnedMachine { get; init; }
    public string? ReturnError { get; init; }

    public bool IsEmpty => Score is null && Comment is null && Files.Count == 0;

    public bool SameResult(AssignmentGrade? other) =>
        other is not null && Score == other.Score && Comment == other.Comment && Files.Select(f => f.TransferId).SequenceEqual(other.Files.Select(f => f.TransferId));
}

/// <summary>Một dòng chấm được. <see cref="Partner"/> là khóa của bạn nộp chung lần mới nhất.</summary>
public sealed record GradeTarget(string Key, int? No, string Name, string Machine, SubmissionRecord? Last, AssignmentGrade? Grade, string? Partner)
{
    /// <summary>Đã chấm gì đó. Bản ghi chỉ có dấu "chấm riêng" thì chưa.</summary>
    public bool IsGraded => Grade is { } g && (!g.IsEmpty || g.ReturnedRevision > 0);

    /// <summary>Em nộp lại sau khi GV chấm.</summary>
    public bool HasNewerWork => IsGraded && Last is not null && Last.SubmissionId != Grade!.SubmissionId;
}

/// <summary>Luật chấm bài (specs/001-giao-bai/data-model.md mục 8).</summary>
public static class AssignmentGrading
{
    public const int MaxComment = 2000, MaxFiles = 5;
    public const long MaxFileBytes = 50L << 20;

    public const string Ungraded = "ungraded", Graded = "graded", Changed = "changed", Returned = "returned", ReturnFailed = "return-failed";

    /// <summary>Đọc điểm GV gõ, nhận cả "8,5" và "8.5". Để trống là không có điểm.</summary>
    public static bool TryParseScore(string? text, out decimal? score)
    {
        score = null;
        text = text?.Trim().Replace(',', '.');
        if (string.IsNullOrEmpty(text)) return true;
        if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal value) || !IsValidScore(value)) return false;
        score = value;
        return true;
    }

    public static bool IsValidScore(decimal? score) => score is null or >= 0 and <= 10 && (score is null || decimal.Round(score.Value, 2) == score.Value);

    /// <summary>"8,5", "10".</summary>
    public static string ScoreText(decimal? score) => score?.ToString("0.##", CultureInfo.GetCultureInfo("vi-VN")) ?? "";

    public static string StudentKey(int no) => "hs:" + no.ToString(CultureInfo.InvariantCulture);
    public static string MachineKey(string machine) => "may:" + machine.ToUpperInvariant();
    public static string SubmissionKey(string submissionId) => "nop:" + submissionId;

    /// <summary>Mọi đích chấm theo thứ tự bảng: từng em khi có danh sách lớp, không thì từng máy.</summary>
    public static IReadOnlyList<GradeTarget> Targets(AssignmentRecord record, DateTimeOffset now)
    {
        if (record.Roster.Count == 0)
            return AssignmentStatus.Rows(record, now).Select(r => Make(record, MachineKey(r.Machine), null, r.Students, r.Machine, r.Last)).ToList();
        return AssignmentStatus.StudentRows(record, now).Select(r => Make(record, KeyOf(record, r), r.No, r.Name, r.Machine, r.Last)).ToList();
    }

    /// <summary>Khóa chấm của một dòng. Bài ngoài danh sách giữ khóa của lần đã chấm, để em nộp lại thì điểm cũ còn.</summary>
    public static string KeyOf(AssignmentRecord record, AssignmentStudentRow row)
    {
        if (row.No is { } no) return StudentKey(no);
        var mine = record.Submissions.Where(s => string.Equals(s.Machine, row.Machine, StringComparison.OrdinalIgnoreCase)
            && (row.Kind == StudentRowKind.Unknown ? s.Collected : AssignmentRoster.Of(s).Any(p => p.No is null && QuizNames.Same(p.Name, row.Name))));
        return mine.Select(s => SubmissionKey(s.SubmissionId)).LastOrDefault(k => record.Grade(k) is { IsEmpty: false }) ?? SubmissionKey(row.Last!.SubmissionId);
    }

    private static GradeTarget Make(AssignmentRecord record, string key, int? no, string name, string machine, SubmissionRecord? last) =>
        new(key, no, name, machine, last, record.Grade(key), no is { } n ? PartnerOf(record, n) : null);

    /// <summary>Bạn đứng tên cùng lần nộp, và lần đó là lần mới nhất của cả hai.</summary>
    internal static string? PartnerOf(AssignmentRecord record, int no)
    {
        SubmissionRecord? LastOf(int n) => record.Submissions.Where(s => AssignmentRoster.Of(s).Any(p => p.No == n)).MaxBy(s => s.ReceivedAt);
        if (LastOf(no) is not { } last) return null;
        return AssignmentRoster.Of(last).FirstOrDefault(p => p.No is { } other && other != no && LastOf(other)?.SubmissionId == last.SubmissionId)?.No is { } partner ? StudentKey(partner) : null;
    }

    /// <summary>Lần nộp mới nhất của một đích chấm.</summary>
    internal static SubmissionRecord? LastOf(AssignmentRecord record, string key, DateTimeOffset now) => Targets(record, now).FirstOrDefault(t => t.Key == key)?.Last;

    public static string StateOf(GradeTarget target) =>
        !target.IsGraded ? Ungraded
        : target.Grade!.ReturnError is not null ? ReturnFailed
        : target.Grade.ReturnedRevision == target.Grade.Revision ? Returned
        : target.Grade.ReturnedRevision > 0 ? Changed : Graded;

    public static string StateText(GradeTarget target, int maxSubmitMB) => StateOf(target) switch
    {
        Ungraded => "Chưa chấm",
        ReturnFailed => "Lỗi trả: " + AssignmentStatus.ErrorText(target.Grade!.ReturnError, maxSubmitMB),
        Returned => $"Đã trả {target.Grade!.ReturnedAt?.ToLocalTime():HH:mm dd/MM}",
        Changed => "Đã sửa, chưa trả lại",
        _ => "Đã chấm",
    };
}

/// <summary>Máy đang trực tuyến: có bản Học sinh hiểu việc trả bài không, có đang thi không.</summary>
public sealed record ReturnMachine(bool Supported, bool InExam = false);

/// <summary>Kế hoạch trả một em: về máy nào, hoặc lý do chưa trả được.</summary>
public sealed record ReturnPlan(GradeTarget Target, string? Machine, string? Reason);

public static class AssignmentReturns
{
    /// <summary>Quá khoảng này thì em có thể đã rời máy.</summary>
    public static readonly TimeSpan DirectWindow = TimeSpan.FromMinutes(60);

    /// <summary>
    /// Trả thẳng về máy em vừa nộp. Chỉ khi chắc em còn ngồi đó: đúng phòng, trong 60 phút, máy chưa nhận bài của lớp khác và chưa có hai em khác nộp sau.
    /// Chỉ xét em đã chấm mà chưa trả, hoặc đã sửa sau khi trả.
    /// </summary>
    /// <param name="online">Máy trực tuyến trong phòng đang mở.</param>
    public static IReadOnlyList<ReturnPlan> Plan(AssignmentRecord record, IReadOnlyList<AssignmentRecord> all, IReadOnlyDictionary<string, ReturnMachine> online,
        string? roomId, DateTimeOffset now, IReadOnlySet<string>? only = null)
    {
        var targets = AssignmentGrading.Targets(record, now);
        var plans = targets.Where(t => t.IsGraded && (only?.Contains(t.Key) ?? AssignmentGrading.StateOf(t) != AssignmentGrading.Returned))
            .Select(t => Check(t) is { } reason ? new ReturnPlan(t, null, reason) : new ReturnPlan(t, t.Last!.Machine, null)).ToList();
        return plans;

        string? Check(GradeTarget t)
        {
            if (t.Last is not { } last) return "no-submission";
            if (!AssignmentBook.InRoom(record, roomId)) return "other-room";
            if (now - last.ReceivedAt > DirectWindow) return "too-old";
            var machine = online.FirstOrDefault(m => string.Equals(m.Key, last.Machine, StringComparison.OrdinalIgnoreCase)).Value;
            if (machine is null) return "offline";
            if (!machine.Supported) return "old-version";
            if (machine.InExam) return "in-exam";
            if (all.Any(r => r.Args.Id != record.Args.Id && OtherClass(r) && AssignmentBook.InRoom(r, roomId) && r.Recipient(last.Machine) is { } got
                && DeliveryStates.HasAssignment(got.Delivery) && (got.DeliveredAt ?? r.GivenAt) > last.ReceivedAt)) return "other-class";
            // Hai em nộp sau cùng ở máy này mới chắc còn ngồi đó
            var people = targets.Where(x => x.Last is not null && string.Equals(x.Last.Machine, last.Machine, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => x.Last!.ReceivedAt).Take(AssignmentRoster.MaxSubmitters);
            return people.Any(x => x.Key == t.Key) ? null : "seat-changed";
        }

        bool OtherClass(AssignmentRecord r) => r.ClassId is not null && record.ClassId is not null ? r.ClassId != record.ClassId : !QuizNames.Same(r.ClassName, record.ClassName);
    }
}

/// <summary>
/// Một lần mở nhận bài theo tên, chỉ nằm trong bộ nhớ: máy nào đang giữ em nào. Mỗi em một máy, mỗi máy tối đa hai em. An toàn đa luồng.
/// </summary>
public sealed class ReturnSession(string assignmentId, IReadOnlyList<RosterName> roster)
{
    private readonly object _lock = new();
    private readonly Dictionary<int, string> _holders = [];

    public string AssignmentId { get; } = assignmentId;
    /// <summary>Các em đã có kết quả lúc mở, không kèm điểm.</summary>
    public IReadOnlyList<RosterName> Roster { get; } = roster;

    /// <summary>Em (số thứ tự) và máy đang giữ.</summary>
    public IReadOnlyDictionary<int, string> Holders { get { lock (_lock) return new Dictionary<int, string>(_holders); } }

    /// <summary>Máy chọn một hoặc hai em, thay lựa chọn trước của chính nó. Rỗng là bỏ chọn. Trả mã lỗi, null là được; lỗi thì lựa chọn cũ giữ nguyên.</summary>
    public string? Pick(string machine, IReadOnlyList<int>? nos)
    {
        nos ??= [];
        if (nos.Count > AssignmentRoster.MaxSubmitters) return "too-many";
        if (nos.Any(n => Roster.All(r => r.No != n)) || nos.Distinct().Count() != nos.Count) return "not-in-roster";
        lock (_lock)
        {
            if (nos.Any(n => _holders.TryGetValue(n, out var holder) && !Same(holder, machine))) return "taken";
            foreach (int old in Of(machine)) _holders.Remove(old);
            foreach (int n in nos) _holders[n] = machine;
            return null;
        }
    }

    public IReadOnlyList<int> Mine(string machine) { lock (_lock) return Of(machine); }

    public IReadOnlyList<int> Taken(string machine) { lock (_lock) return _holders.Where(h => !Same(h.Value, machine)).Select(h => h.Key).Order().ToList(); }

    private List<int> Of(string machine) => _holders.Where(h => Same(h.Value, machine)).Select(h => h.Key).Order().ToList();

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

// ───────────── Thông điệp trả bài. Không dùng lệnh ký, vì lệnh ký ghi nguyên nội dung vào nhật ký ─────────────

/// <summary>Kết quả của một em, hoặc hai em nộp chung cùng kết quả.</summary>
public sealed record ResultItem(List<string> Names, decimal? Score, string? Comment, List<AssignmentFile> Files)
{
    internal bool IsValid() => Names is { Count: >= 1 and <= AssignmentRoster.MaxSubmitters } && Names.All(n => n is { Length: >= 1 and <= 200 })
        && AssignmentGrading.IsValidScore(Score) && (Comment?.Length ?? 0) <= AssignmentGrading.MaxComment && Files is { Count: <= AssignmentGrading.MaxFiles }
        && AssignmentLimits.ValidateFiles(Files, AssignmentGrading.MaxFileBytes, allowEmpty: true) is null;
}

/// <summary>Console → Agent, sau các gói blob của file đã chữa.</summary>
public sealed record AssignmentResultMessage(string DeliveryId, string AssignmentId, string Title, string? ClassName, List<ResultItem> Items) : Message
{
    public string? Validate() => StreamIds.IsValid(DeliveryId) && AssignmentId is not null && Title is { Length: >= 1 and <= AssignmentLimits.MaxTitle }
        && Items is { Count: >= 1 and <= AssignmentRoster.MaxSubmitters } && Items.All(i => i is not null && i.IsValid()) ? null : "bad-args";
}

/// <summary>Agent → Console: đã nhận đủ file và mở cửa sổ kết quả, hoặc lỗi.</summary>
public sealed record AssignmentResultAckMessage(string DeliveryId, bool Ok, string? Error = null) : Message;

/// <summary>Agent → Console: các em chọn nhận kết quả trên máy này. Rỗng là bỏ chọn.</summary>
public sealed record ReturnPickMessage(string AssignmentId, List<int> Nos) : Message;

/// <summary>Console → Agent: em nào đang giữ ở máy này, em nào ở máy khác.</summary>
public sealed record ReturnStateMessage(string AssignmentId, List<int> Mine, List<int> Taken, string? Error = null) : Message;

/// <summary>assignment.return-open: mời chọn tên để xem kết quả. <see cref="Roster"/> chỉ gồm các em đã có kết quả, không kèm điểm.</summary>
public sealed record ReturnOpenArgs(string AssignmentId, string Title, string? ClassName, List<RosterName> Roster)
{
    public string? Validate() => AssignmentId is null || string.IsNullOrWhiteSpace(Title) || Title.Length > AssignmentLimits.MaxTitle ? "bad-args"
        : Roster is not { Count: > 0 } || !AssignmentRoster.IsValidRoster(Roster) ? "bad-roster" : null;
}

/// <summary>assignment.return-close: GV dừng nhận theo tên.</summary>
public sealed record ReturnCloseArgs(string AssignmentId);
