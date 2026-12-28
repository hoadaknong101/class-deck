namespace QLPM.Core.Classroom;

/// <summary>Nhóm số liệu của một dòng. Một dòng có thể thuộc nhiều nhóm (nộp muộn cũng là đã nộp).</summary>
[Flags]
public enum AssignmentGroups { None = 0, Received = 1, Submitted = 2, Late = 4, NotSubmitted = 8, Error = 16 }

/// <summary>Một máy trong bảng theo dõi bài. <see cref="Last"/> là lần nộp mới nhất, <see cref="Attempts"/> là số lần nộp.</summary>
/// <param name="Students">Các em đã chọn tên hoặc đã nộp ở máy này, em khác trạng thái chung thì ghi rõ.</param>
public sealed record AssignmentRow(string Machine, string Code, string Text, AssignmentGroups Groups, SubmissionRecord? Last, int Attempts, string Students = "");

public enum StudentRowKind { Roster, Outside, Unknown }

/// <summary>Một dòng của cách xem theo học sinh. <see cref="Machine"/> trống khi em chưa chọn tên và chưa nộp ở máy nào.</summary>
/// <param name="With">Bạn nộp chung lần mới nhất.</param>
public sealed record AssignmentStudentRow(StudentRowKind Kind, int? No, string Name, string Machine, string? With, string Code, string Text, AssignmentGroups Groups,
    SubmissionRecord? Last, int Attempts)
{
    /// <summary>Khóa giữ dòng khi bảng làm mới.</summary>
    public string Key => No is { } no ? "hs:" + no : $"{Kind}:{Machine}:{QuizNames.Key(Name)}";
}

public sealed record AssignmentCounts(int Total, int Received, int Submitted, int Late, int NotSubmitted, int Error);

/// <summary>
/// Trạng thái từng máy của một bài, tính ở một nơi duy nhất cho màn hình Giao bài và báo cáo Excel.
/// Thứ tự ưu tiên theo specs/001-giao-bai/data-model.md mục 4.
/// </summary>
public static class AssignmentStatus
{
    public const string Collecting = "collecting", CollectFailed = "collect-failed", Collected = "collected", Late = "late", Submitted = "submitted",
        Sending = "sending", Failed = "failed", Pending = "pending", Overdue = "overdue", NotSubmitted = "not-submitted";

    /// <summary>Yêu cầu thu quá khoảng này mà chưa có bài về thì coi là lỗi.</summary>
    public static readonly TimeSpan CollectTimeout = TimeSpan.FromMinutes(5);

    public static IReadOnlyList<AssignmentRow> Rows(AssignmentRecord record, DateTimeOffset now, IReadOnlySet<string>? sending = null)
    {
        var submissions = record.Submissions.GroupBy(s => s.Machine, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderBy(s => s.ReceivedAt).ToList(), StringComparer.OrdinalIgnoreCase);
        return record.Machines.Concat(record.Recipients.Select(r => r.Machine)).Concat(submissions.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)
            .Select(machine => Row(record, machine, submissions.GetValueOrDefault(machine) ?? [], now, sending)).ToList();
    }

    private static AssignmentRow Row(AssignmentRecord record, string machine, List<SubmissionRecord> submissions, DateTimeOffset now, IReadOnlySet<string>? sending)
    {
        var recipient = record.Recipient(machine);
        var last = submissions.LastOrDefault();
        var (code, text, groups) = Base(record, recipient, last, submissions.Count, now, sending is not null && sending.Contains(machine));
        if (recipient?.Delivery == DeliveryStates.Delivered) groups |= AssignmentGroups.Received;

        if (recipient?.CollectRequestedAt is { } asked && (last is null || asked > last.ReceivedAt))
        {
            string? error = recipient.CollectError ?? (now - asked > CollectTimeout ? "collect-timeout" : null);
            if (error is null) (code, text) = (Collecting, "Đang thu");
            else
            {
                (code, text) = (CollectFailed, "Lỗi thu: " + ErrorText(error, record.Args.MaxSubmitMB));
                groups |= AssignmentGroups.Error;
                if (last is null) groups |= AssignmentGroups.NotSubmitted;
            }
        }
        return new AssignmentRow(machine, code, text, groups, last, submissions.Count, MachineStudents(record, recipient, submissions));
    }

    private static string MachineStudents(AssignmentRecord record, AssignmentRecipient? recipient, List<SubmissionRecord> submissions)
    {
        var people = new List<Submitter>();
        foreach (var p in (recipient?.Names ?? []).Concat(submissions.SelectMany(AssignmentRoster.Of)))
            if (p.Name.Length > 0 && !people.Any(x => AssignmentRoster.SamePerson(x, p))) people.Add(p);
        return string.Join(", ", people.Select(p =>
        {
            var last = submissions.LastOrDefault(s => AssignmentRoster.Of(s).Any(x => AssignmentRoster.SamePerson(x, p)));
            return p.Name + (last is null ? HasSubmitted(record, p) ? "" : " (chưa nộp)" : LateBy(record, last) is not null ? " (muộn)" : "");
        }));
    }

    /// <summary>Em này đứng tên ít nhất một lần nộp của bài, ở bất kỳ máy nào.</summary>
    public static bool HasSubmitted(AssignmentRecord record, Submitter person) =>
        record.Submissions.Any(s => AssignmentRoster.Of(s).Any(p => AssignmentRoster.SamePerson(p, person)));

    /// <summary>
    /// Một dòng mỗi em trong danh sách lớp, rồi tới bài nộp ngoài danh sách và bài thu chưa rõ của em nào. Em nộp ở nhiều máy thì lấy lần mới nhất.
    /// </summary>
    public static IReadOnlyList<AssignmentStudentRow> StudentRows(AssignmentRecord record, DateTimeOffset now)
    {
        var ordered = record.Submissions.OrderBy(s => s.ReceivedAt).ToList();
        var rows = new List<AssignmentStudentRow>();
        AssignmentStudentRow Make(StudentRowKind kind, Submitter person, string machine, List<SubmissionRecord> submissions)
        {
            var last = submissions.LastOrDefault();
            var (code, text, groups) = Base(record, null, last, submissions.Count, now, sending: false);
            string with = last is null ? "" : string.Join(", ", AssignmentRoster.Of(last).Where(p => !AssignmentRoster.SamePerson(p, person)).Select(p => p.Name));
            return new AssignmentStudentRow(kind, person.No, person.Name, last?.Machine ?? machine, with.Length == 0 ? null : with, code, text, groups, last, submissions.Count);
        }
        foreach (var s in record.Roster)
        {
            var person = new Submitter(s.FullName, s.No);
            string machine = record.Recipients.FirstOrDefault(r => r.Names.Any(n => n.No == s.No))?.Machine ?? "";
            rows.Add(Make(StudentRowKind.Roster, person, machine, ordered.Where(x => AssignmentRoster.Of(x).Any(p => p.No == s.No)).ToList()));
        }
        var strangers = ordered.SelectMany(s => AssignmentRoster.Of(s) is var people && people.All(p => p.No is null) && s.Collected
                ? [(Kind: StudentRowKind.Unknown, Person: new Submitter(""), Submission: s)]
                : people.Where(p => p.No is null).Select(p => (Kind: StudentRowKind.Outside, Person: p, Submission: s)))
            .GroupBy(x => (x.Kind, Machine: x.Submission.Machine.ToUpperInvariant(), Name: QuizNames.Key(x.Person.Name)));
        rows.AddRange(strangers.Select(g => Make(g.Key.Kind, g.First().Person, g.First().Submission.Machine, g.Select(x => x.Submission).ToList()))
            .OrderBy(r => r.Kind).ThenBy(r => r.Machine, StringComparer.OrdinalIgnoreCase));
        return rows;
    }

    private static (string Code, string Text, AssignmentGroups Groups) Base(AssignmentRecord record, AssignmentRecipient? recipient, SubmissionRecord? last, int attempts,
        DateTimeOffset now, bool sending)
    {
        if (last is not null)
        {
            string suffix = attempts > 1 ? $" (lần {attempts})" : "";
            if (last.Collected) return (Collected, "GV thu" + suffix + CollectNote(last), AssignmentGroups.Submitted);
            if (LateBy(record, last) is { } late) return (Late, $"Nộp muộn {LateText(late)}{suffix}", AssignmentGroups.Submitted | AssignmentGroups.Late);
            return (Submitted, "Đã nộp" + suffix, AssignmentGroups.Submitted);
        }
        if (sending) return (Sending, "Đang gửi", AssignmentGroups.None);
        return recipient?.Delivery switch
        {
            DeliveryStates.Failed => (Failed, "Lỗi giao: " + ErrorText(recipient.Error, record.Args.MaxSubmitMB), AssignmentGroups.Error),
            DeliveryStates.Pending => (Pending, "Chờ giao", AssignmentGroups.None),
            _ when record.Args.Due is { } due && now > due => (Overdue, "Chưa nộp, quá hạn", AssignmentGroups.NotSubmitted),
            _ => (NotSubmitted, "Chưa nộp", AssignmentGroups.NotSubmitted),
        };
    }

    /// <summary>Điều GV cần biết về bài thu: em chưa làm gì, hoặc có file không lấy được.</summary>
    private static string CollectNote(SubmissionRecord s) =>
        (s.WorkFiles == 0 ? " · chưa có file mới hoặc bị sửa" : "") + (s.Skipped > 0 ? $" · bỏ {s.Skipped} file không đọc được" : "");

    /// <summary>Muộn bao lâu so với hạn hiện hành. Null là không muộn; bài GV thu không tính muộn.</summary>
    public static TimeSpan? LateBy(AssignmentRecord record, SubmissionRecord submission) =>
        !submission.Collected && record.Args.Due is { } due && submission.ReceivedAt > due ? submission.ReceivedAt - due : null;

    /// <summary>"7 phút" (làm tròn lên), "1 giờ 05 phút", từ 24 giờ thì "2 ngày".</summary>
    public static string LateText(TimeSpan late)
    {
        long minutes = Math.Max(1, (long)Math.Ceiling(late.TotalMinutes));
        return minutes < 60 ? $"{minutes} phút"
            : minutes < 24 * 60 ? $"{minutes / 60} giờ {minutes % 60:00} phút"
            : $"{minutes / (24 * 60)} ngày";
    }

    public static AssignmentCounts Count(IReadOnlyList<AssignmentRow> rows) => Count(rows.Select(r => r.Groups).ToList());

    public static AssignmentCounts Count(IReadOnlyList<AssignmentStudentRow> rows) => Count(rows.Select(r => r.Groups).ToList());

    private static AssignmentCounts Count(List<AssignmentGroups> rows)
    {
        int Of(AssignmentGroups g) => rows.Count(r => r.HasFlag(g));
        return new AssignmentCounts(rows.Count, Of(AssignmentGroups.Received), Of(AssignmentGroups.Submitted), Of(AssignmentGroups.Late),
            Of(AssignmentGroups.NotSubmitted), Of(AssignmentGroups.Error));
    }

    /// <summary>Máy đang giữ bài mà chưa nộp lần nào, hoặc có em đã chọn tên ở đó mà chưa nộp: đích của Thu bài, Nhắc nộp bài và báo hết giờ.</summary>
    public static bool NeedsSubmission(AssignmentRecord record, string machine) =>
        record.Recipient(machine) is { } r && DeliveryStates.HasAssignment(r.Delivery)
        && (!record.Submissions.Any(s => string.Equals(s.Machine, machine, StringComparison.OrdinalIgnoreCase)) || r.Names.Any(n => !HasSubmitted(record, n)));

    /// <summary>GV đã yêu cầu thu, bài chưa về và chưa báo lỗi.</summary>
    public static bool IsCollecting(AssignmentRecord record, string machine) =>
        record.Recipient(machine) is { CollectRequestedAt: { } asked, CollectError: null }
        && !record.Submissions.Any(s => s.ReceivedAt >= asked && string.Equals(s.Machine, machine, StringComparison.OrdinalIgnoreCase));

    /// <summary>Máy đang giữ bài, đã nộp hay chưa.</summary>
    public static bool HasAssignment(AssignmentRecord record, string machine) =>
        record.Recipient(machine) is { } r && DeliveryStates.HasAssignment(r.Delivery);

    /// <summary>Thu bài mà máy GV không ghi được. Chỉ dùng trong Console, không nhận từ máy HS (specs/005-thu-muc-bai-nop).</summary>
    public const string TeacherIo = "teacher-io";

    /// <summary>Mã lỗi giao, thu thành chữ cho GV (specs/001-giao-bai/contracts/giao-thuc.md mục 7).</summary>
    public static string ErrorText(string? code, int maxSubmitMB) => KnownError(code, maxSubmitMB) ?? $"lỗi không rõ ({code ?? "không có mã"})";

    /// <summary>Mã nằm trong bảng. Mã lạ do máy HS gửi lên thì không đưa thẳng ra màn hình GV.</summary>
    public static bool IsKnownError(string? code) => KnownError(code, 0) is not null;

    private static string? KnownError(string? code, int maxSubmitMB) => code switch
    {
        "offline" => "máy không kết nối",
        "not-approved" => "máy chưa được duyệt",
        "send-failed" => "mất kết nối khi gửi",
        "timeout" => "máy không trả lời",
        "collect-timeout" => "quá giờ",
        "missing-files" => "không còn bản chép file kèm trên máy giáo viên",
        "file-incomplete" or "hash-mismatch" => "file bị lỗi khi gửi",
        "not-yet-valid" or "expired" => "đồng hồ máy học sinh sai giờ",
        "unknown-assignment" => "máy không còn giữ bài này",
        "handler-error" or "io-error" => "máy học sinh không đọc hoặc ghi được file",
        TeacherIo => "máy giáo viên không ghi được bài",
        "too-large" => $"thư mục bài vượt {maxSubmitMB} MB",
        "empty-folder" => "chưa có file nào trong thư mục bài",
        "no-folder" => "không còn thư mục bài",
        "bad-submitters" => "tên người nộp không hợp lệ",
        "too-old" => "đã nộp quá 60 phút, hãy mở nhận theo tên",
        "other-class" => "máy đã nhận bài của lớp khác",
        "other-room" => "bài của phòng khác",
        "seat-changed" => "em khác đã nộp ở máy đó sau em này, hãy mở nhận theo tên",
        "in-exam" => "máy đang thi",
        "old-version" => "máy cần cài bản mới",
        "no-submission" => "chưa nộp nên không biết máy, hãy mở nhận theo tên",
        "assignment-closed" => "bài đã đóng nhận",
        "unknown-command" => "máy học sinh cần cài bản mới",
        _ => null,
    };

    /// <summary>Tiến độ ở danh sách bài: đếm theo em khi bài có danh sách lớp, không thì theo máy.</summary>
    public static (int Done, int Total) Progress(AssignmentRecord record) => record.Roster.Count == 0 ? (SubmittedCount(record), Rows(record, DateTimeOffset.MinValue).Count)
        : (record.Roster.Count(s => HasSubmitted(record, new Submitter(s.FullName, s.No))), record.Roster.Count);

    public static int SubmittedCount(AssignmentRecord record) =>
        record.Submissions.Select(s => s.Machine).Distinct(StringComparer.OrdinalIgnoreCase).Count();

    /// <summary>Trạng thái của cả bài trong danh sách.</summary>
    public static string StateText(AssignmentRecord record, DateTimeOffset now, bool giving) =>
        giving ? "Đang giao" : record.IsClosed(now) ? "Đã đóng" : record.Args.Due is { } due && now > due ? "Quá hạn" : "Đang nhận bài";

    /// <summary>Máy trực tuyến mà giao tiếp sẽ gửi: chưa có trong bài, lỗi giao hoặc chưa gửi. Máy đã nhận không gửi lại.</summary>
    public static IReadOnlyList<string> ResendTargets(AssignmentRecord record, IEnumerable<string> online) =>
        online.Where(m => record.Recipient(m) is null or { Delivery: DeliveryStates.Failed or DeliveryStates.Pending }).ToList();
}

/// <summary>Đọc hạn nộp GV gõ: sau N phút, hoặc đến giờ HH:mm trong ngày. Lỗi trả bằng mã.</summary>
public static class AssignmentDue
{
    public const int MaxMinutes = 1440;

    public static (DateTimeOffset? Due, string? Error) After(string? minutes, DateTimeOffset now) =>
        int.TryParse(minutes?.Trim(), out int m) && m is >= 1 and <= MaxMinutes ? (now.AddMinutes(m), null) : (null, "bad-minutes");

    /// <param name="now">Giờ địa phương của máy GV.</param>
    public static (DateTimeOffset? Due, string? Error) At(string? time, DateTimeOffset now)
    {
        if (!TimeOnly.TryParseExact(time?.Trim(), ["H:mm", "HH:mm", "H'h'mm"], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var t))
            return (null, "bad-time");
        var due = new DateTimeOffset(now.Date + t.ToTimeSpan(), now.Offset);
        return due > now ? (due, null) : (null, "past-time");
    }
}
