using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using QLPM.Core.Classroom;
using QLPM.Core.Net;
using QLPM.Core.Protocol;
using QLPM.Core.Security;

namespace QLPM.Core.Agent;

/// <summary>Bài GV đã giao tới máy này, lưu trên đĩa nên các trường trạng thái còn sau khi Agent khởi động lại.</summary>
/// <param name="LastReceipt">Mã kiểm tra của lần nộp gần nhất GV đã nhận.</param>
/// <param name="Submitters">Các em đã chọn tên trên máy này cho riêng bài này.</param>
/// <param name="Submitted">Các em đã đứng tên một lần nộp từ máy này.</param>
/// <param name="Closed">GV đã đóng nhận bài (chỉ để hiển thị, máy GV vẫn là nơi quyết).</param>
public sealed record ReceivedAssignment(AssignmentArgs Args, string Folder, DateTimeOffset ReceivedAt,
    string? LastReceipt = null, DateTimeOffset? LastSubmittedAt = null, bool Closed = false,
    IReadOnlyList<Submitter>? Submitters = null, IReadOnlyList<Submitter>? Submitted = null)
{
    /// <summary>Người điền sẵn cho lần nộp tới: các em đã chọn tên mà chưa nộp, đều nộp rồi thì tất cả.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<Submitter> NextSubmitters =>
        (Submitters ?? []).Where(p => !(Submitted ?? []).Any(s => AssignmentRoster.SamePerson(s, p))).ToList() is { Count: > 0 } pending ? pending : Submitters ?? [];
}

/// <summary>Kết quả nộp bài (HS tự nộp hoặc GV thu).</summary>
public sealed record SubmitOutcome(ReceivedAssignment Assignment, bool Ok, string? Error, string? Receipt, bool Collected, int FileCount)
{
    /// <summary>Gói nộp đã gửi đi, Console tự biết kết quả.</summary>
    internal bool Sent { get; init; }
}

public sealed partial class AgentClient
{
    private readonly ConcurrentDictionary<string, ReceivedAssignment> _assignments = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<SubmitAckMessage>> _submitAcks = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _submitGate = new(1, 1);

    /// <summary>GV giao bài: file đã nằm trong <see cref="ReceivedAssignment.Folder"/>.</summary>
    public event Action<ReceivedAssignment>? AssignmentReceived;
    /// <summary>GV đổi hạn, đóng hoặc mở lại: bản trước và bản sau. Không bắn khi không có gì đổi.</summary>
    public event Action<ReceivedAssignment, ReceivedAssignment>? AssignmentUpdated;
    /// <summary>Nộp xong (hoặc lỗi), kể cả khi GV thu bài.</summary>
    public event Action<SubmitOutcome>? SubmitCompleted;

    /// <summary>Tên HS ghi lên bài nộp; nhớ lần nhập gần nhất.</summary>
    public string StudentName { get; set; } = Environment.UserName;

    public IReadOnlyList<ReceivedAssignment> Assignments => _assignments.Values.OrderByDescending(a => a.ReceivedAt).ToList();

    private string AssignmentRoot => _options.AssignmentRoot ?? QlpmPaths.AssignmentsDir;

    /// <summary>
    /// Danh sách bài đã nhận, lưu ra đĩa để Agent khởi động lại (HS đăng xuất/đăng nhập, máy treo, cập nhật Agent)
    /// vẫn nộp được bài đang làm. File ẩn ở gốc thư mục bài tập, ngoài thư mục từng bài nên không bị nén khi thu bài.
    /// </summary>
    private string AssignmentStatePath => Path.Combine(AssignmentRoot, ".qlpm-bai-da-nhan.json");

    /// <summary>Bài nhận quá lâu thì không nạp lại (máy dùng chung nhiều lớp trong ngày).</summary>
    public static readonly TimeSpan AssignmentKeep = TimeSpan.FromHours(24);

    private readonly object _assignmentSaveLock = new();

    private void LoadAssignments()
    {
        try
        {
            if (!File.Exists(AssignmentStatePath)) return;
            var saved = JsonSerializer.Deserialize<List<ReceivedAssignment>>(File.ReadAllText(AssignmentStatePath), QlpmJson.Options) ?? [];
            var now = _time.GetUtcNow();
            foreach (var a in saved)
            {
                if (a?.Args is null || a.Args.Validate() is not null || string.IsNullOrEmpty(a.Folder)) continue;
                if (now - a.ReceivedAt > AssignmentKeep || !Directory.Exists(a.Folder)) continue;
                _assignments.TryAdd(a.Args.Id, a);
            }
            if (!_assignments.IsEmpty) _log.LogInformation("Nạp lại {Count} bài đã nhận.", _assignments.Count);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            _log.LogWarning("Không đọc được danh sách bài đã nhận: {Message}", ex.Message);
        }
    }

    private void SaveAssignments()
    {
        try
        {
            lock (_assignmentSaveLock)
            {
                Directory.CreateDirectory(AssignmentRoot);
                string tmp = AssignmentStatePath + ".tmp";
                if (File.Exists(AssignmentStatePath)) File.SetAttributes(AssignmentStatePath, FileAttributes.Normal);
                File.WriteAllText(tmp, JsonSerializer.Serialize(Assignments.ToList(), QlpmJson.Options));
                File.Move(tmp, AssignmentStatePath, overwrite: true);
                File.SetAttributes(AssignmentStatePath, FileAttributes.Hidden);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogWarning("Không lưu được danh sách bài đã nhận: {Message}", ex.Message);
        }
    }

    private CommandResultMessage GiveAssignment(CommandBody body)
    {
        var args = CommandArgs.Read<AssignmentArgs>(body.Args);
        string? error = args is null ? "bad-args" : args.Validate();
        if (error is not null) return new CommandResultMessage(body.Id, false, error);

        // Kiểm đủ mọi file rồi mới chép: một file hỏng thì thư mục bài không đổi gì
        var temps = new List<string>();
        foreach (var file in args!.Files)
        {
            string? temp = file.Size == 0 ? _transfers.CompleteEmpty(file.TransferId) : _transfers.Complete(file.TransferId, file.Size);
            if (temp is null) { error = "file-incomplete"; break; }
            temps.Add(temp);
            if (!string.Equals(Admin.DeployArgs.HashFile(temp), file.Sha256, StringComparison.OrdinalIgnoreCase)) { error = "hash-mismatch"; break; }
        }
        if (error is not null)
        {
            foreach (var file in args.Files) { _transfers.Abort(file.TransferId); _transfers.Delete(file.TransferId); }
            return new CommandResultMessage(body.Id, false, error);
        }

        // Nhận lại đúng bài cũ thì vẫn thư mục cũ, kể cả thư mục không có mã của bản trước
        var known = _assignments.GetValueOrDefault(args.Id);
        string folder = known?.Folder ?? Path.Combine(AssignmentRoot,
            AssignmentLimits.SafeFolderName(args.Title, "Bai tap") + " (" + args.Id[..Math.Min(6, args.Id.Length)] + ")");
        Directory.CreateDirectory(folder);
        for (int i = 0; i < temps.Count; i++) PlaceFile(temps[i], folder, args.Files[i]);
        var received = known is null ? new ReceivedAssignment(args, folder, _time.GetUtcNow()) : known with { Args = args, Closed = false };
        _assignments[args.Id] = received;
        SaveAssignments();
        _log.LogInformation("Nhận bài \"{Title}\" ({Count} file) vào {Folder}.", args.Title, args.Files.Count, folder);
        AssignmentReceived?.Invoke(received);
        return Ok(body, new { folder, files = args.Files.Count });
    }

    /// <summary>
    /// Đưa một file GV giao vào thư mục bài. Thư mục đã có đúng file đó thì thôi; có file cùng tên mà HS đã sửa thì giữ file của HS và thêm bản gốc "(2)".
    /// </summary>
    private static void PlaceFile(string temp, string folder, AssignmentFile file)
    {
        string path = Path.Combine(folder, file.Name);
        for (int i = 2; File.Exists(path); i++)
        {
            if (SameContent(path, file)) { File.Delete(temp); return; }
            path = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(file.Name)} ({i}){Path.GetExtension(file.Name)}");
        }
        File.Move(temp, path);
    }

    private static bool SameContent(string path, AssignmentFile file)
    {
        try
        {
            using var stream = OpenShared(path);
            return stream.Length == file.Size && string.Equals(Convert.ToHexString(SHA256.HashData(stream)), file.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>File GV gửi rời (không thuộc bài nào): trùng tên thì thêm "(2)".</summary>
    private static string UniquePath(string folder, string name)
    {
        string path = Path.Combine(folder, name);
        for (int i = 2; File.Exists(path); i++)
            path = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}");
        return path;
    }

    private CommandResultMessage UpdateAssignment(CommandBody body)
    {
        var args = CommandArgs.Read<AssignmentUpdateArgs>(body.Args);
        if (args is null) return new CommandResultMessage(body.Id, false, "bad-args");
        if (args.Id is null || ChangeAssignment(args.Id, a => a with { Args = a.Args with { Due = args.Due }, Closed = args.Closed }) is not var (before, after))
            return new CommandResultMessage(body.Id, false, "unknown-assignment");
        if (before.Args.Due != after.Args.Due || before.Closed != after.Closed) AssignmentUpdated?.Invoke(before, after);
        return Ok(body, new { });
    }

    /// <summary>Đổi trạng thái một bài rồi lưu. Null: không có bài.</summary>
    private (ReceivedAssignment Before, ReceivedAssignment After)? ChangeAssignment(string id, Func<ReceivedAssignment, ReceivedAssignment> change)
    {
        while (_assignments.TryGetValue(id, out var before))
        {
            var after = change(before);
            if (!_assignments.TryUpdate(id, after, before)) continue; // vừa có luồng khác đổi: làm lại trên bản mới
            if (after != before) SaveAssignments();
            return (before, after);
        }
        return null;
    }

    private CommandResultMessage Collect(CommandBody body)
    {
        var args = CommandArgs.Read<CollectArgs>(body.Args);
        if (args?.AssignmentId is null || !_assignments.TryGetValue(args.AssignmentId, out var assignment))
            return new CommandResultMessage(body.Id, false, "unknown-assignment");
        _ = Task.Run(async () =>
        {
            string zip = Path.Combine(Path.GetTempPath(), "QLPM-collect-" + StreamIds.New() + ".zip");
            string? error = null; // lỗi mà Console chưa biết
            try
            {
                var content = Directory.Exists(assignment.Folder) ? ZipFolder(assignment.Folder, zip, assignment.Args.Files) : null;
                if (content?.Skipped > 0) _log.LogWarning("Thu bài \"{Title}\": bỏ {Count} file không đọc được.", assignment.Args.Title, content.Skipped);
                if (content is not { Files: > 0 })
                {
                    error = content is null ? "no-folder" : content.Skipped > 0 ? "io-error" : "empty-folder";
                    SubmitCompleted?.Invoke(new SubmitOutcome(assignment, false, error, null, true, 0));
                }
                else
                {
                    string name = AssignmentLimits.SafeFolderName(assignment.Args.Title, "bai-lam") + ".zip";
                    var people = _assignments.GetValueOrDefault(assignment.Args.Id, assignment).NextSubmitters;
                    // Chưa em nào chọn tên: không lấy tên người ngồi trước, để GV thấy bài này chưa rõ của ai
                    string student = people.Count > 0 ? AssignmentRoster.Join(people) : assignment.Args.Roster is null ? StudentName : _options.UserName;
                    var outcome = await SubmitAsync(assignment.Args.Id, student, [(zip, name)], collected: true, CancellationToken.None, content,
                        people.Count > 0 ? people.ToList() : null).ConfigureAwait(false);
                    if (!outcome.Ok && !outcome.Sent) error = outcome.Error;
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Thu bài lỗi: {Message}", ex.Message);
                error = "io-error";
                SubmitCompleted?.Invoke(new SubmitOutcome(assignment, false, error, null, true, 0));
            }
            finally { try { File.Delete(zip); } catch (IOException) { } }
            if (error is not null && args.Report) await ReportCollectAsync(assignment.Args.Id, error).ConfigureAwait(false);
        });
        return Ok(body, new { collecting = assignment.Args.Title });
    }

    private async Task ReportCollectAsync(string assignmentId, string error)
    {
        try { if (_connection is { } connection) await connection.SendAsync(new CollectReportMessage(assignmentId, error), CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { _log.LogWarning("Không báo được lỗi thu bài: {Message}", ex.Message); }
    }

    /// <summary>Các em ngồi ở máy này chọn tên cho một bài: nhớ lại và báo cho GV. False: tên không hợp lệ hoặc không còn bài.</summary>
    public bool SetAssignmentNames(string assignmentId, IReadOnlyList<Submitter> names)
    {
        if (AssignmentRoster.Validate(names) is not null || ChangeAssignment(assignmentId, a => a with { Submitters = names.ToList() }) is not var (_, after)) return false;
        StudentName = AssignmentRoster.Join(names);
        if (_connection is { } connection) SendNames(connection, after);
        return true;
    }

    /// <summary>Console đã mở lại hoặc máy vừa mất mạng: gửi lại tên đã chọn một lần.</summary>
    private void ResendNames(FramedConnection connection)
    {
        foreach (var assignment in _assignments.Values) SendNames(connection, assignment);
    }

    private static void SendNames(FramedConnection connection, ReceivedAssignment assignment)
    {
        if (!assignment.Args.ReportNames || assignment.Submitters is not { Count: > 0 } names) return; // Console cũ ngắt kết nối khi gặp kiểu lạ
        _ = connection.SendAsync(new AssignmentNamesMessage(assignment.Args.Id, names.ToList()), CancellationToken.None).ContinueWith(_ => { }, TaskScheduler.Default);
    }

    /// <summary>Thêm người vừa nộp vào các em của máy này. Người thứ ba thì máy đã đổi chỗ ngồi: lấy theo lần nộp mới.</summary>
    private static ReceivedAssignment WithSubmitters(ReceivedAssignment a, IReadOnlyList<Submitter> people)
    {
        static List<Submitter> Union(IReadOnlyList<Submitter>? old, IReadOnlyList<Submitter> add) =>
            [.. old ?? [], .. add.Where(p => !(old ?? []).Any(o => AssignmentRoster.SamePerson(o, p)))];
        var names = Union(a.Submitters, people);
        return a with { Submitters = names.Count <= AssignmentRoster.MaxSubmitters ? names : people, Submitted = Union(a.Submitted, people) };
    }

    /// <summary>
    /// Nén thư mục bài (kể cả thư mục con). Mở file cho phép chương trình khác đang ghi (Word/Excel đang mở bài),
    /// bỏ file khóa tạm của Office (~$…) và file .tmp; file vẫn không đọc được thì bỏ qua thay vì hỏng cả lần thu.
    /// </summary>
    /// <param name="given">File GV giao, để đếm file mới hoặc đã sửa.</param>
    internal static FolderContent ZipFolder(string folder, string zipPath, IEnumerable<AssignmentFile> given)
    {
        int files = 0, skipped = 0, work = 0;
        var original = given.Select(f => f.Sha256).ToHashSet(StringComparer.OrdinalIgnoreCase);
        using var zipStream = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Create);
        foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            string name = Path.GetFileName(file);
            if (IsOfficeTempFile(name)) continue;
            try
            {
                using var source = OpenShared(file);
                bool changed = !original.Contains(Convert.ToHexString(SHA256.HashData(source)));
                source.Position = 0;
                var entry = archive.CreateEntry(Path.GetRelativePath(folder, file).Replace('\\', '/'), CompressionLevel.Optimal);
                entry.LastWriteTime = File.GetLastWriteTime(file);
                using var target = entry.Open();
                source.CopyTo(target);
                files++;
                if (changed) work++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped++; }
        }
        return new FolderContent(files, skipped, work);
    }

    /// <summary>Số file đã nén, số file không đọc được, và số file mới hoặc khác file GV giao.</summary>
    internal sealed record FolderContent(int Files, int Skipped, int WorkFiles);

    /// <summary>~$bai.docx (Word/Excel giữ khóa riêng khi đang mở), ~WRL1234.tmp, *.tmp: không phải bài làm.</summary>
    internal static bool IsOfficeTempFile(string name) =>
        name.StartsWith("~$", StringComparison.Ordinal) || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);

    /// <summary>Mở đọc kể cả khi Word/Excel đang mở file để ghi (Explorer sao chép được thì ta cũng đọc được).</summary>
    internal static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public Task<SubmitOutcome> SubmitAsync(string assignmentId, string studentName, IReadOnlyList<string> paths, CancellationToken ct) =>
        SubmitAsync(assignmentId, studentName, paths.Select(p => (p, Path.GetFileName(p))).ToList(), collected: false, ct);

    /// <summary>Nộp đứng tên một hoặc hai em.</summary>
    public Task<SubmitOutcome> SubmitAsync(string assignmentId, IReadOnlyList<Submitter> submitters, IReadOnlyList<string> paths, CancellationToken ct) =>
        SubmitAsync(assignmentId, AssignmentRoster.Join(submitters), paths.Select(p => (p, Path.GetFileName(p))).ToList(), collected: false, ct, null, submitters.ToList());

    /// <summary>
    /// Gửi file lên GV (blob nối tiếp rồi <see cref="SubmitMessage"/>) và chờ GV xác nhận kèm mã kiểm tra.
    /// Không bao giờ ném lỗi: mọi lỗi thành <see cref="SubmitOutcome.Error"/>.
    /// </summary>
    private async Task<SubmitOutcome> SubmitAsync(string assignmentId, string studentName, IReadOnlyList<(string Path, string Name)> files,
        bool collected, CancellationToken ct, FolderContent? content = null, List<Submitter>? submitters = null)
    {
        // Chụp lại file vào thư mục tạm trước: HS hay nộp khi Word vẫn đang mở bài (File.OpenRead sẽ lỗi "đang được dùng"),
        // và Word tự lưu giữa chừng thì SHA-256 tính trước và nội dung gửi sau sẽ lệch nhau.
        string snapshotDir = Path.Combine(Path.GetTempPath(), "QLPM-submit-" + StreamIds.New());
        try
        {
            return await SubmitCoreAsync(assignmentId, studentName, files, collected, snapshotDir, content, submitters, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _log.LogError(ex, "Nộp bài lỗi bất ngờ: {Message}", ex.Message);
            var assignment = _assignments.GetValueOrDefault(assignmentId)
                ?? new ReceivedAssignment(new AssignmentArgs(assignmentId, "?", null, []), "", _time.GetUtcNow());
            var o = new SubmitOutcome(assignment, false, "io-error", null, collected, files.Count);
            SubmitCompleted?.Invoke(o);
            return o;
        }
        finally
        {
            try { if (Directory.Exists(snapshotDir)) Directory.Delete(snapshotDir, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private async Task<SubmitOutcome> SubmitCoreAsync(string assignmentId, string studentName, IReadOnlyList<(string Path, string Name)> files,
        bool collected, string snapshotDir, FolderContent? content, List<Submitter>? submitters, CancellationToken ct)
    {
        if (!_assignments.TryGetValue(assignmentId, out var assignment))
            return new SubmitOutcome(new ReceivedAssignment(new AssignmentArgs(assignmentId, "?", null, []), "", _time.GetUtcNow()), false, "unknown-assignment", null, collected, 0);
        bool sent = false;
        SubmitOutcome Fail(string error)
        {
            var o = new SubmitOutcome(assignment, false, error, null, collected, files.Count) { Sent = sent };
            SubmitCompleted?.Invoke(o);
            return o;
        }
        if (files.Count == 0) return Fail("no-files");
        studentName = (studentName ?? "").Trim();
        if (submitters is not null ? AssignmentRoster.Validate(submitters) is not null : studentName.Length is 0 or > 80) return Fail("bad-student-name");
        if (!collected) StudentName = studentName;

        // Kiểm dung lượng trước khi chép, để file quá lớn bị từ chối ngay.
        long total = 0;
        foreach (var (path, _) in files)
        {
            var info = new FileInfo(path);
            if (!info.Exists) return Fail("no-file");
            total += info.Length;
        }
        if (files.Count > AssignmentLimits.MaxFiles) return Fail("too-many-files");
        if (total > assignment.Args.MaxSubmitBytes) return Fail("too-large");

        Directory.CreateDirectory(snapshotDir);
        var list = new List<AssignmentFile>();
        var sendPaths = new List<string>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, name) in files)
        {
            string unique = name;
            for (int i = 2; !names.Add(unique); i++) unique = $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}";
            string copy = Path.Combine(snapshotDir, sendPaths.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
            try
            {
                using (var source = OpenShared(path))
                using (var target = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    await source.CopyToAsync(target, ct).ConfigureAwait(false);
            }
            catch (FileNotFoundException) { return Fail("no-file"); }
            catch (DirectoryNotFoundException) { return Fail("no-file"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning("Không đọc được file nộp {File}: {Message}", path, ex.Message);
                return Fail("file-locked");
            }
            sendPaths.Add(copy);
            list.Add(new AssignmentFile(StreamIds.New(), unique, new FileInfo(copy).Length, Admin.DeployArgs.HashFile(copy)));
        }
        string? error = AssignmentLimits.ValidateFiles(list, assignment.Args.MaxSubmitBytes, allowEmpty: false);
        if (error is not null) return Fail(error);

        var connection = _connection;
        if (connection is null) return Fail("offline");
        await _submitGate.WaitAsync(ct).ConfigureAwait(false);
        var submit = new SubmitMessage(assignmentId, StreamIds.New(), studentName, list, collected, content?.Skipped ?? 0, content?.WorkFiles, submitters);
        var tcs = new TaskCompletionSource<SubmitAckMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _submitAcks[submit.SubmissionId] = tcs;
        try
        {
            for (int i = 0; i < files.Count; i++)
                if (list[i].Size > 0) await SendFileAsync(connection, list[i].TransferId, sendPaths[i], ct).ConfigureAwait(false);
            await connection.SendAsync(submit, ct).ConfigureAwait(false);
            sent = true;
            var ack = await tcs.Task.WaitAsync(TimeSpan.FromMinutes(2), ct).ConfigureAwait(false);
            if (ack.Ok) ChangeAssignment(assignmentId, a =>
                (submitters is null ? a : WithSubmitters(a, submitters)) with { LastReceipt = ack.Receipt, LastSubmittedAt = _time.GetUtcNow() });
            var outcome = new SubmitOutcome(_assignments.GetValueOrDefault(assignmentId, assignment), ack.Ok, ack.Error, ack.Receipt, collected, list.Count) { Sent = true };
            _log.LogInformation("Nộp bài \"{Title}\": {Result} {Receipt}", assignment.Args.Title, ack.Ok ? "OK" : ack.Error, ack.Receipt);
            if (ack.Ok && submitters is not null) SendNames(connection, outcome.Assignment);
            SubmitCompleted?.Invoke(outcome);
            return outcome;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or TimeoutException)
        {
            return Fail(ex is TimeoutException ? "no-ack" : "offline");
        }
        finally
        {
            _submitAcks.TryRemove(submit.SubmissionId, out _);
            _submitGate.Release();
        }
    }

    private static async Task SendFileAsync(FramedConnection connection, string transferId, string path, CancellationToken ct)
    {
        await using var file = File.OpenRead(path);
        long total = file.Length, offset = 0;
        var buffer = new byte[BlobChunkMessage.ChunkBytes];
        int read;
        while ((read = await file.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            await connection.SendAsync(new BlobChunkMessage(transferId, offset, total, Convert.ToBase64String(buffer, 0, read)), ct).ConfigureAwait(false);
            offset += read;
        }
    }

    private void ReceiveSubmitAck(SubmitAckMessage ack)
    {
        if (_submitAcks.TryRemove(ack.SubmissionId ?? "", out var tcs)) tcs.TrySetResult(ack);
    }
}
