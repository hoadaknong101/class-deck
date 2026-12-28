using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using QLPM.Core.Audit;
using QLPM.Core.Classroom;
using QLPM.Core.Protocol;
using QLPM.Core.Security;

namespace QLPM.Core.Teacher;

/// <summary>
/// Gửi bài, thu bài, nhắc và báo hết giờ tới máy học sinh; kết quả từng máy ghi vào <see cref="AssignmentBook"/>.
/// Không hỏi người dùng và không biết tới giao diện. Lỗi mạng không ném ra ngoài mà thành trạng thái của máy đó.
/// </summary>
public sealed class AssignmentDispatcher(AssignmentBook book, Func<TeacherServer?> server, AuditLog audit, ILogger log)
{
    /// <summary>Số máy nhận file cùng lúc.</summary>
    public const int MaxParallel = 5;
    private static readonly TimeSpan GiveTimeout = TimeSpan.FromSeconds(60);

    private readonly ConcurrentDictionary<string, byte> _sending = new(StringComparer.OrdinalIgnoreCase);
    private string? _givingId;

    public bool IsGiving => Volatile.Read(ref _givingId) is not null;

    /// <summary>Id bài đang gửi, hoặc null.</summary>
    public string? GivingId => Volatile.Read(ref _givingId);

    /// <summary>Id bài có trạng thái gửi vừa đổi. Luồng bất kỳ.</summary>
    public event Action<string>? Changed;

    /// <summary>Kết quả ngắn của một máy để hiện ở trang Phòng máy. Luồng bất kỳ.</summary>
    public event Action<string, string>? MachineReport;

    /// <summary>Máy đang nhận file hoặc đang chờ tới lượt của bài này.</summary>
    public IReadOnlySet<string> SendingMachines(string assignmentId) =>
        GivingId == assignmentId ? _sending.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase) : new HashSet<string>();

    /// <summary>
    /// Gửi bài đã có trong sổ. Máy đã nhận thì bỏ qua: Agent 0.2.0 nhận lại bài cũ sẽ chép thêm file "(2)".
    /// <paramref name="resend"/>: giao tiếp, thêm máy chưa có vào bài.
    /// </summary>
    public async Task<(int Ok, int Total)> GiveAsync(string id, IReadOnlyList<string> machines, bool resend, CancellationToken ct = default)
    {
        if (Interlocked.CompareExchange(ref _givingId, id, null) is not null) return (0, 0);
        try
        {
            if (resend) book.AddRecipients(id, machines);
            if (book.Get(id) is not { } record) return (0, 0);
            var targets = machines.Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(m => record.Recipient(m) is { Delivery: DeliveryStates.Pending or DeliveryStates.Failed }).ToList();
            if (targets.Count == 0) return (0, 0);
            audit.Append("assignment.give", new
            {
                id, title = record.Args.Title, machines = targets, files = record.Args.Files.Select(f => new { f.Name, f.Size, f.Sha256 }), resend,
            });
            foreach (var m in targets) _sending[m] = 0;
            Changed?.Invoke(id);
            using var gate = new SemaphoreSlim(MaxParallel);
            var results = await Task.WhenAll(targets.Select(async machine =>
            {
                string? error;
                await gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                try { error = await GiveOneAsync(id, machine, ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
                {
                    log.LogWarning("{Machine}: giao bài lỗi: {Error}", machine, ex.Message);
                    error = "send-failed";
                }
                finally { gate.Release(); }
                try { book.SetDelivery(id, machine, error is null ? DeliveryStates.Delivered : DeliveryStates.Failed, error); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.LogError("Không ghi được kết quả giao bài của {Machine}: {Error}", machine, ex.Message); }
                _sending.TryRemove(machine, out _);
                // GV đổi hạn hoặc đóng trong lúc máy này đang nhận: lệnh cập nhật đã bỏ qua nó
                if (error is null && book.Get(id) is { } latest && (latest.Args.Due != record.Args.Due || latest.IsClosed(DateTimeOffset.UtcNow))) _ = PushUpdateAsync(id, [machine]);
                MachineReport?.Invoke(machine, error is null ? $"Đã giao \"{record.Args.Title}\" {DateTime.Now:HH:mm}"
                    : $"Giao \"{record.Args.Title}\": lỗi, {AssignmentStatus.ErrorText(error, record.Args.MaxSubmitMB)}");
                if (error is not null) log.LogWarning("{Machine}: giao bài lỗi: {Error}", machine, error);
                Changed?.Invoke(id);
                return error is null;
            })).ConfigureAwait(false);
            int ok = results.Count(r => r);
            log.LogInformation("{Action} \"{Title}\": {Ok}/{Total} máy nhận được.", resend ? "Giao tiếp" : "Giao bài", record.Args.Title, ok, results.Length);
            return (ok, results.Length);
        }
        finally
        {
            _sending.Clear();
            Volatile.Write(ref _givingId, null);
            Changed?.Invoke(id);
        }
    }

    /// <summary>Mỗi máy nhận file với mã chuyển riêng, rồi lệnh ký assignment.give liệt kê đúng các mã đó.</summary>
    private async Task<string?> GiveOneAsync(string id, string machine, CancellationToken ct)
    {
        // Đọc lại mỗi máy: GV có thể đổi hạn khi các máy sau còn đang chờ lượt
        if (book.Get(id) is not { } record) return "unknown-assignment";
        if (server() is not { } srv || !IsOnline(srv, machine)) return "offline";
        if (book.FilePaths(record) is not { } paths) return "missing-files";
        var files = record.Args.Files.Select(f => f with { TransferId = StreamIds.New() }).ToList();
        for (int i = 0; i < files.Count; i++)
        {
            if (files[i].Size == 0) continue;
            MachineReport?.Invoke(machine, $"Giao \"{record.Args.Title}\": gửi {files[i].Name}…");
            if (!await srv.SendFileAsync(machine, files[i].TransferId, paths[i], ct: ct).ConfigureAwait(false)) return "send-failed";
        }
        var result = await srv.SendCommandAsync(machine, CommandTypes.AssignmentGive, CommandArgs.ToElement(ArgsFor(record, files)), GiveTimeout, ct).ConfigureAwait(false);
        return result.Ok ? null : result.Error ?? "send-failed";
    }

    /// <summary>Lệnh gửi máy HS: danh sách lớp chỉ có số thứ tự và tên.</summary>
    internal static AssignmentArgs ArgsFor(AssignmentRecord record, List<AssignmentFile> files) =>
        record.Args with { Files = files, ClassName = record.ClassName, Roster = AssignmentRoster.ForStudents(record.Roster), ReportNames = true };

    /// <summary>HS chọn tên trên một máy. Dữ liệu sai hoặc máy không giữ bài thì bỏ, chỉ ghi log.</summary>
    public void OnNames(string machine, AssignmentNamesMessage message)
    {
        try
        {
            if (book.SetNames(message.AssignmentId ?? "", machine, message.Names) is { } error) log.LogWarning("{Machine}: bỏ tên học sinh gửi lên: {Error}", machine, error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.LogError("Không ghi được tên học sinh của {Machine}: {Error}", machine, ex.Message); }
    }

    private static bool IsOnline(TeacherServer srv, string machine) =>
        srv.Students.Any(s => s.Online && string.Equals(s.MachineName, machine, StringComparison.OrdinalIgnoreCase));

    /// <summary>Yêu cầu máy HS nén thư mục bài và gửi về. Bài về sau, qua <see cref="AssignmentBook.Accept"/>.</summary>
    public async Task CollectAsync(string id, IReadOnlyList<string> machines)
    {
        if (machines.Count == 0 || book.Get(id) is not { } record) return;
        audit.Append("assignment.collect", new { id, machines });
        book.MarkCollect(id, machines); // trước khi gửi: bài đã đóng chỉ nhận bài thu khi có dấu này
        var results = await SendAsync(machines, CommandTypes.AssignmentCollect, CommandArgs.ToElement(new CollectArgs(id, Report: true))).ConfigureAwait(false);
        foreach (var (machine, error) in results.Where(r => r.Error is not null))
        {
            book.SetCollectError(id, machine, error!);
            MachineReport?.Invoke(machine, "Thu bài: lỗi, " + AssignmentStatus.ErrorText(error, record.Args.MaxSubmitMB));
            log.LogWarning("{Machine}: thu bài lỗi: {Error}", machine, error);
        }
        log.LogInformation("Thu bài \"{Title}\": đã yêu cầu {Count} máy.", record.Args.Title, results.Count(r => r.Error is null));
    }

    /// <summary>
    /// Bài thu không về được. <paramref name="rejected"/>: Console từ chối, mã là của mình; nếu không thì mã do máy HS gửi nên phải kiểm.
    /// Bỏ qua khi máy đó không có yêu cầu thu nào đang chờ.
    /// </summary>
    public void OnCollectFailed(string machine, CollectReportMessage report, bool rejected)
    {
        if (report.AssignmentId is null || book.Get(report.AssignmentId) is not { } record || !AssignmentStatus.IsCollecting(record, machine)) return;
        string error = rejected || (AssignmentStatus.IsKnownError(report.Error) && report.Error != AssignmentStatus.TeacherIo) ? report.Error : "io-error";
        try { book.SetCollectError(report.AssignmentId, machine, error); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.LogError("Không ghi được lỗi thu bài của {Machine}: {Error}", machine, ex.Message); }
        audit.Append("assignment.collect-failed", new { id = report.AssignmentId, machine, error });
        MachineReport?.Invoke(machine, "Thu bài: lỗi, " + AssignmentStatus.ErrorText(error, record.Args.MaxSubmitMB));
        log.LogWarning("{Machine}: thu bài lỗi: {Error}", machine, error);
    }

    /// <summary>
    /// Báo hạn hiện hành và trạng thái nhận bài cho máy đang giữ bài (bản có assign2). Lỗi chỉ ghi log: máy lỡ lần này sẽ được báo lại khi kết nối lại.
    /// </summary>
    public async Task PushUpdateAsync(string id, IReadOnlyCollection<string>? only = null)
    {
        if (server() is not { } srv || book.Get(id) is not { } record) return;
        var targets = srv.Students.Where(s => s.Online && s.Supports(AgentCaps.Assignments2) && AssignmentStatus.HasAssignment(record, s.MachineName)
            && only?.Contains(s.MachineName, StringComparer.OrdinalIgnoreCase) != false).Select(s => s.MachineName).ToList();
        if (targets.Count == 0) return;
        try
        {
            var results = await SendAsync(targets, CommandTypes.AssignmentUpdate,
                CommandArgs.ToElement(new AssignmentUpdateArgs(id, record.Args.Due, record.IsClosed(DateTimeOffset.UtcNow)))).ConfigureAwait(false);
            foreach (var (machine, error) in results.Where(r => r.Error is not null)) log.LogWarning("{Machine}: không báo được hạn mới: {Error}", machine, error);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { log.LogWarning("Không báo được hạn mới: {Error}", ex.Message); }
    }

    private HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Máy vừa vào phòng: báo lại hạn và trạng thái của các bài máy đó còn giữ. Không có bước này thì máy mất mạng đúng lúc GV mở lại nhận bài sẽ khóa nút nộp mãi.
    /// Gọi định kỳ với danh sách máy trực tuyến; mỗi lần vào phòng chỉ gửi một lần.
    /// </summary>
    public async Task SyncMachinesAsync(string roomId, IReadOnlyList<string> online)
    {
        var now = online.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var joined = now.Where(m => !_seen.Contains(m)).ToList();
        _seen = now;
        if (joined.Count == 0) return;
        foreach (var record in book.All.Where(r => AssignmentBook.InRoom(r, roomId) && DateTimeOffset.UtcNow - r.GivenAt <= Agent.AgentClient.AssignmentKeep))
            if (joined.Any(m => AssignmentStatus.HasAssignment(record, m))) await PushUpdateAsync(record.Args.Id, joined).ConfigureAwait(false);
    }

    /// <summary>Gửi tin nhắn nhắc nộp bài. Trả số máy nhận được.</summary>
    public async Task<int> RemindAsync(string id, IReadOnlyList<string> machines, string text)
    {
        if (machines.Count == 0) return 0;
        audit.Append("assignment.remind", new { id, machines });
        var results = await SendAsync(machines, CommandTypes.MessageShow, CommandArgs.ToElement(new MessageArgs(text))).ConfigureAwait(false);
        return results.Count(r => r.Error is null);
    }

    /// <summary>Báo hết giờ cho máy đang giữ bài mà chưa nộp. Gọi mỗi 2 giây khi phòng đang mở; mỗi hạn chỉ báo một lần.</summary>
    public async Task NotifyDueAsync(string roomId, IReadOnlyList<string> machines)
    {
        foreach (var record in book.TakeDueNotices(roomId))
        {
            var targets = machines.Where(m => AssignmentStatus.NeedsSubmission(record, m)).ToList();
            if (targets.Count == 0) continue;
            audit.Append("assignment.due-notice", new { id = record.Args.Id, due = record.Args.Due, machines = targets });
            await SendAsync(targets, CommandTypes.MessageShow, CommandArgs.ToElement(new MessageArgs(DueNoticeText(record)))).ConfigureAwait(false);
            log.LogInformation("Hết giờ nộp \"{Title}\": đã báo {Count} máy chưa nộp.", record.Args.Title, targets.Count);
        }
    }

    // ───────────── Đóng, hạn, xóa: đổi sổ và ghi nhật ký. Trả mã lỗi, null là thành công ─────────────

    public string? Close(string id) => Change(id, book.Close(id), "assignment.close");

    public string? Reopen(string id) => Change(id, book.Reopen(id), "assignment.reopen");

    public string? SetDue(string id, DateTimeOffset? due)
    {
        string? error = book.SetDue(id, due);
        if (error is null) audit.Append("assignment.due", new { id, due });
        if (error is null) _ = PushUpdateAsync(id);
        return error;
    }

    public string? AssignStudents(string id, string submissionId, IReadOnlyList<int> nos)
    {
        string? error = book.AssignSubmitters(id, submissionId, nos);
        if (error is null) audit.Append("assignment.assign-student", new { id, submission = submissionId, students = nos });
        return error;
    }

    // ───────────── Chấm: nhật ký ghi điểm cũ và mới, không ghi nội dung nhận xét ─────────────

    public string? SetGrade(string id, string key, decimal? score, string? comment) => Grade(id, key, () => book.SetGrade(id, key, score, comment));

    public string? SplitGrade(string id, string key, bool split) => Grade(id, key, () => book.SplitGrade(id, key, split));

    public string? AddGradedFiles(string id, string key, IReadOnlyList<(string Path, string Name)> files) => Grade(id, key, () => book.AddGradedFiles(id, key, files));

    public string? RemoveGradedFile(string id, string key, string fileId) => Grade(id, key, () => book.RemoveGradedFile(id, key, fileId));

    private string? Grade(string id, string key, Func<string?> change)
    {
        var before = book.Get(id)?.Grades ?? [];
        if (change() is { } error) return error;
        foreach (var now in book.Get(id)?.Grades ?? []) // bạn nộp chung cũng được chấm theo
        {
            var old = before.FirstOrDefault(g => g.Key == now.Key);
            if (old?.Revision != now.Revision) Log(now.Key, old, now);
        }
        foreach (var gone in before.Where(g => book.Get(id)?.Grade(g.Key) is null)) Log(gone.Key, gone, null);
        return null;

        void Log(string k, AssignmentGrade? old, AssignmentGrade? now) => audit.Append("assignment.grade", new
        {
            id, key = k, old = old?.Score, @new = now?.Score, commentChanged = old?.Comment != now?.Comment,
            filesChanged = !(old?.Files ?? []).Select(f => f.TransferId).SequenceEqual((now?.Files ?? []).Select(f => f.TransferId)),
        });
    }

    public string? Delete(string id)
    {
        if (GivingId == id) return "giving";
        var record = book.Get(id);
        string? error = book.Delete(id);
        if (error is null) audit.Append("assignment.delete", new { id, title = record?.Args.Title, submissions = record?.Submissions.Count });
        return error;
    }

    private string? Change(string id, string? error, string action)
    {
        if (error is null) audit.Append(action, new { id, title = book.Get(id)?.Args.Title });
        if (error is null) _ = PushUpdateAsync(id);
        return error;
    }

    public static string DueNoticeText(AssignmentRecord record) => record.CloseAtDue
        ? $"Đã hết giờ nộp bài \"{record.Args.Title}\". Bài đóng nhận sau {(int)AssignmentRecord.DueGrace.TotalSeconds} giây. Em nào chưa nộp được thì báo thầy cô."
        : $"Đã hết giờ nộp bài \"{record.Args.Title}\". Em nào chưa nộp thì nộp ngay, bài sẽ bị đánh dấu nộp muộn.";

    private async Task<IReadOnlyList<(string Machine, string? Error)>> SendAsync(IReadOnlyList<string> machines, string type, System.Text.Json.JsonElement args)
    {
        if (server() is not { } srv) return machines.Select(m => (m, (string?)"offline")).ToList();
        var results = await srv.SendCommandToManyAsync(machines, type, args).ConfigureAwait(false);
        return results.Select(r => (r.Key, r.Value.Ok ? null : r.Value.Error ?? "send-failed")).ToList();
    }
}
