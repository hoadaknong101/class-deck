using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using QLPM.Core.Audit;
using QLPM.Core.Classroom;
using QLPM.Core.Protocol;
using QLPM.Core.Security;

namespace QLPM.Core.Teacher;

/// <summary>
/// Trả điểm, nhận xét, file đã chữa về máy học sinh: trả thẳng về máy em vừa nộp, hoặc mở cho các em nhận theo tên.
/// Mỗi máy chỉ được gửi kết quả của các em nhận bài trên máy đó. Nhận xét không vào nhật ký hay log.
/// </summary>
public sealed class ReturnDispatcher(AssignmentBook book, Func<TeacherServer?> server, AuditLog audit, ILogger log)
{
    private readonly ConcurrentDictionary<string, (string Machine, TaskCompletionSource<string?> Done)> _waiting = new(StringComparer.Ordinal);
    private readonly HashSet<string> _invited = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    private ReturnSession? _session;

    /// <summary>Hạn chờ máy HS xác nhận, tính từ lúc gửi xong.</summary>
    public TimeSpan AckTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Lần mở nhận theo tên đang chạy, hoặc null.</summary>
    public ReturnSession? Session => Volatile.Read(ref _session);

    /// <summary>Lần nhận theo tên đổi: mở, đóng, em chọn hoặc bỏ tên. Luồng bất kỳ.</summary>
    public event Action? SessionChanged;

    // ───────────── Trả thẳng ─────────────

    /// <summary>Gửi các mục có máy đích. Trả số em đã nhận. Lỗi từng em ghi vào sổ.</summary>
    public async Task<int> ReturnAsync(string id, IReadOnlyList<ReturnPlan> plans)
    {
        var results = await Task.WhenAll(plans.Where(p => p.Machine is not null).GroupBy(p => p.Machine!, StringComparer.OrdinalIgnoreCase)
            .Select(g => SendAsync(id, g.Key, g.Select(p => p.Target.Key).Take(AssignmentRoster.MaxSubmitters).ToList()))).ConfigureAwait(false);
        return results.Sum();
    }

    private async Task<int> SendAsync(string id, string machine, IReadOnlyList<string> keys)
    {
        // Đọc lại từ sổ: GV có thể vừa sửa điểm
        if (book.Get(id) is not { } record) return 0;
        var targets = AssignmentGrading.Targets(record, DateTimeOffset.UtcNow).Where(t => keys.Contains(t.Key) && t.IsGraded).ToList();
        if (targets.Count == 0) return 0;
        string? error;
        try { error = await DeliverAsync(record, machine, targets).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            log.LogWarning("{Machine}: trả bài lỗi: {Error}", machine, ex.Message);
            error = "send-failed";
        }
        foreach (var t in targets)
        {
            int revision = t.Grade!.Revision;
            try
            {
                if (error is null) book.SetReturned(id, t.Key, revision, machine);
                else book.SetReturnError(id, t.Key, error);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.LogError("Không ghi được kết quả trả bài: {Error}", ex.Message); }
            audit.Append("assignment.return", new { id, key = t.Key, machine, revision, ok = error is null, error });
        }
        if (error is not null) log.LogWarning("{Machine}: trả bài lỗi: {Error}", machine, error);
        return error is null ? targets.Count : 0;
    }

    private async Task<string?> DeliverAsync(AssignmentRecord record, string machine, List<GradeTarget> targets)
    {
        if (server() is not { } srv || Online(srv, machine) is not { } info) return "offline";
        if (!info.Supports(AgentCaps.Assignments3)) return "old-version"; // bản cũ ngắt kết nối khi gặp kiểu thông điệp lạ
        if (!srv.IsApproved(machine)) return "not-approved";
        var items = new List<ResultItem>();
        foreach (var group in Merge(targets))
        {
            var files = new List<AssignmentFile>();
            foreach (var file in group[0].Grade!.Files)
            {
                string path = book.GradedPath(record.Args.Id, file);
                if (!File.Exists(path)) return "missing-files";
                var sent = file with { TransferId = StreamIds.New() };
                if (sent.Size > 0 && !await srv.SendFileAsync(machine, sent.TransferId, path).ConfigureAwait(false)) return "send-failed";
                files.Add(sent);
            }
            var names = record.Roster.Count == 0 && group[0].Last is { } last ? AssignmentRoster.Of(last).Select(p => p.Name).ToList()
                : group.Select(t => t.Name.Length > 0 ? t.Name : t.Machine).ToList();
            items.Add(new ResultItem(names, group[0].Grade!.Score, group[0].Grade!.Comment, files));
        }
        var message = new AssignmentResultMessage(StreamIds.New(), record.Args.Id, record.Args.Title, record.ClassName, items);
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[message.DeliveryId] = (machine, done);
        try
        {
            if (!await srv.SendPrivateAsync(machine, message).ConfigureAwait(false)) return "send-failed";
            return await done.Task.WaitAsync(AckTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException) { return "timeout"; }
        finally { _waiting.TryRemove(message.DeliveryId, out _); }
    }

    /// <summary>Hai em cùng lần nộp và cùng kết quả thì hiện chung một mục.</summary>
    private static List<List<GradeTarget>> Merge(List<GradeTarget> targets) =>
        targets.Count == 2 && targets[0].Partner == targets[1].Key && targets[0].Grade!.SameResult(targets[1].Grade) ? [targets] : targets.Select(t => new List<GradeTarget> { t }).ToList();

    private static StudentInfo? Online(TeacherServer srv, string machine) =>
        srv.Students.FirstOrDefault(s => s.Online && string.Equals(s.MachineName, machine, StringComparison.OrdinalIgnoreCase));

    /// <summary>Máy HS trả lời. Mã lần gửi lạ, hoặc của máy khác, thì bỏ qua.</summary>
    public void OnAck(string machine, AssignmentResultAckMessage ack)
    {
        if (ack.DeliveryId is null || !_waiting.TryGetValue(ack.DeliveryId, out var w) || !string.Equals(w.Machine, machine, StringComparison.OrdinalIgnoreCase)) return;
        w.Done.TrySetResult(ack.Ok ? null : AssignmentStatus.IsKnownError(ack.Error) ? ack.Error : "io-error");
    }

    // ───────────── Nhận theo tên ─────────────

    /// <summary>Mời các máy chọn tên để xem kết quả. Trả mã lỗi, null là đã mở.</summary>
    public async Task<string?> OpenAsync(string id, IReadOnlyList<string> machines)
    {
        if (book.Get(id) is not { } record) return "unknown-assignment";
        var graded = AssignmentGrading.Targets(record, DateTimeOffset.UtcNow).Where(t => t.No is not null && t.IsGraded).Select(t => t.No!.Value).ToHashSet();
        var roster = AssignmentRoster.ForStudents(record.Roster)?.Where(r => graded.Contains(r.No)).ToList() ?? [];
        if (roster.Count == 0) return "nothing-graded";
        await CloseAsync().ConfigureAwait(false);
        lock (_lock)
        {
            _invited.Clear();
            Volatile.Write(ref _session, new ReturnSession(id, roster));
        }
        audit.Append("assignment.return-open", new { id });
        SessionChanged?.Invoke();
        await InviteAsync(machines).ConfigureAwait(false);
        return null;
    }

    /// <summary>
    /// Gửi lời mời cho máy chưa được mời: lúc mở, và khi máy vào phòng hoặc kết nối lại trong lúc đang mở. Gọi định kỳ với mọi máy trực tuyến được phép.
    /// </summary>
    public async Task InviteAsync(IReadOnlyList<string> online)
    {
        if (Session is not { } session || server() is not { } srv || book.Get(session.AssignmentId) is not { } record) return;
        List<string> fresh;
        lock (_lock)
        {
            _invited.RemoveWhere(m => Online(srv, m) is null); // mất kết nối: lần sau vào lại thì mời lại, tên đang giữ vẫn giữ
            fresh = online.Where(m => Online(srv, m)?.Supports(AgentCaps.Assignments3) == true && !_invited.Contains(m)).ToList();
            foreach (var m in fresh) _invited.Add(m);
        }
        if (fresh.Count == 0) return;
        var args = CommandArgs.ToElement(new ReturnOpenArgs(session.AssignmentId, record.Args.Title, record.ClassName, [.. session.Roster]));
        await srv.SendCommandToManyAsync(fresh, CommandTypes.AssignmentReturnOpen, args).ConfigureAwait(false);
        foreach (var m in fresh) await SendStateAsync(session, m).ConfigureAwait(false);
    }

    public async Task CloseAsync()
    {
        ReturnSession? session;
        List<string> machines;
        lock (_lock)
        {
            session = _session;
            machines = [.. _invited];
            _invited.Clear();
            Volatile.Write(ref _session, null);
        }
        if (session is null) return;
        audit.Append("assignment.return-close", new { id = session.AssignmentId });
        SessionChanged?.Invoke();
        if (server() is { } srv)
            await srv.SendCommandToManyAsync(machines.Where(m => Online(srv, m) is not null).ToList(), CommandTypes.AssignmentReturnClose,
                CommandArgs.ToElement(new ReturnCloseArgs(session.AssignmentId))).ConfigureAwait(false);
    }

    /// <summary>HS chọn tên. Được thì chỉ máy này nhận kết quả của các em đó.</summary>
    public async Task OnPickAsync(string machine, ReturnPickMessage pick)
    {
        bool invited;
        lock (_lock) invited = _invited.Contains(machine);
        if (Session is not { } session || session.AssignmentId != pick.AssignmentId || !invited)
        {
            if (server() is { } srv && pick.AssignmentId is not null && Online(srv, machine)?.Supports(AgentCaps.Assignments3) == true)
                await srv.SendPrivateAsync(machine, new ReturnStateMessage(pick.AssignmentId, [], [], "closed")).ConfigureAwait(false);
            return;
        }
        string? error = session.Pick(machine, pick.Nos);
        if (error is not null) { await SendStateAsync(session, machine, error).ConfigureAwait(false); return; }
        SessionChanged?.Invoke();
        await BroadcastAsync(session).ConfigureAwait(false);
        var mine = session.Mine(machine);
        if (mine.Count > 0 && await SendAsync(session.AssignmentId, machine, mine.Select(AssignmentGrading.StudentKey).ToList()).ConfigureAwait(false) == 0)
            await SendStateAsync(session, machine, "send-failed").ConfigureAwait(false); // để em bấm lại được, không chờ mãi
        SessionChanged?.Invoke();
    }

    /// <summary>GV gỡ lượt chọn nhầm: máy đó đóng cửa sổ kết quả và quay về danh sách tên.</summary>
    public async Task ReleaseAsync(string machine)
    {
        if (Session is not { } session) return;
        session.Pick(machine, []);
        SessionChanged?.Invoke();
        await BroadcastAsync(session).ConfigureAwait(false);
    }

    private async Task BroadcastAsync(ReturnSession session)
    {
        List<string> machines;
        lock (_lock) machines = [.. _invited];
        await Task.WhenAll(machines.Select(m => SendStateAsync(session, m))).ConfigureAwait(false);
    }

    private async Task SendStateAsync(ReturnSession session, string machine, string? error = null)
    {
        if (server() is { } srv) await srv.SendPrivateAsync(machine, new ReturnStateMessage(session.AssignmentId, [.. session.Mine(machine)], [.. session.Taken(machine)], error)).ConfigureAwait(false);
    }
}
