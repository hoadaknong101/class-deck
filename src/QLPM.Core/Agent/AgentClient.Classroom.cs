using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using QLPM.Core.Classroom;
using QLPM.Core.Net;
using QLPM.Core.Protocol;
using QLPM.Core.Security;

namespace QLPM.Core.Agent;

/// <summary>Bài GV đã giao tới máy này.</summary>
public sealed record ReceivedAssignment(AssignmentArgs Args, string Folder, DateTimeOffset ReceivedAt);

/// <summary>Kết quả nộp bài (HS tự nộp hoặc GV thu).</summary>
public sealed record SubmitOutcome(ReceivedAssignment Assignment, bool Ok, string? Error, string? Receipt, bool Collected, int FileCount);

public sealed partial class AgentClient
{
    private readonly ConcurrentDictionary<string, ReceivedAssignment> _assignments = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<SubmitAckMessage>> _submitAcks = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _submitGate = new(1, 1);

    /// <summary>GV giao bài: file đã nằm trong <see cref="ReceivedAssignment.Folder"/>.</summary>
    public event Action<ReceivedAssignment>? AssignmentReceived;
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

        string folder = Path.Combine(AssignmentRoot, AssignmentLimits.SafeFolderName(args!.Title, "Bai tap"));
        Directory.CreateDirectory(folder);
        foreach (var file in args.Files)
        {
            string? temp = file.Size == 0 ? _transfers.CompleteEmpty(file.TransferId) : _transfers.Complete(file.TransferId, file.Size);
            if (temp is null) return new CommandResultMessage(body.Id, false, "file-incomplete");
            if (!string.Equals(Admin.DeployArgs.HashFile(temp), file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                _transfers.Delete(file.TransferId);
                return new CommandResultMessage(body.Id, false, "hash-mismatch");
            }
            File.Move(temp, UniquePath(folder, file.Name));
        }
        var received = new ReceivedAssignment(args, folder, _time.GetUtcNow());
        _assignments[args.Id] = received;
        SaveAssignments();
        _log.LogInformation("Nhận bài \"{Title}\" ({Count} file) vào {Folder}.", args.Title, args.Files.Count, folder);
        AssignmentReceived?.Invoke(received);
        return Ok(body, new { folder, files = args.Files.Count });
    }

    /// <summary>Không ghi đè bài làm dở của HS nếu GV giao lại cùng tên file.</summary>
    private static string UniquePath(string folder, string name)
    {
        string path = Path.Combine(folder, name);
        for (int i = 2; File.Exists(path); i++)
            path = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}");
        return path;
    }

    private CommandResultMessage Collect(CommandBody body)
    {
        var args = CommandArgs.Read<CollectArgs>(body.Args);
        if (args is null || !_assignments.TryGetValue(args.AssignmentId, out var assignment))
            return new CommandResultMessage(body.Id, false, "unknown-assignment");
        _ = Task.Run(async () =>
        {
            string zip = Path.Combine(Path.GetTempPath(), "QLPM-collect-" + StreamIds.New() + ".zip");
            try
            {
                int skipped = ZipFolder(assignment.Folder, zip);
                if (skipped > 0) _log.LogWarning("Thu bài \"{Title}\": bỏ {Count} file không đọc được.", assignment.Args.Title, skipped);
                string name = AssignmentLimits.SafeFolderName(assignment.Args.Title, "bai-lam") + ".zip";
                await SubmitAsync(assignment.Args.Id, StudentName, [(zip, name)], collected: true, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Thu bài lỗi: {Message}", ex.Message);
                SubmitCompleted?.Invoke(new SubmitOutcome(assignment, false, "io-error", null, true, 0));
            }
            finally { try { File.Delete(zip); } catch (IOException) { } }
        });
        return Ok(body, new { collecting = assignment.Args.Title });
    }

    /// <summary>
    /// Nén thư mục bài (kể cả thư mục con). Mở file cho phép chương trình khác đang ghi (Word/Excel đang mở bài),
    /// bỏ file khóa tạm của Office (~$…) và file .tmp; file vẫn không đọc được thì bỏ qua thay vì hỏng cả lần thu.
    /// </summary>
    /// <returns>Số file bị bỏ vì không đọc được.</returns>
    internal static int ZipFolder(string folder, string zipPath)
    {
        int skipped = 0;
        using var zipStream = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Create);
        foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            string name = Path.GetFileName(file);
            if (IsOfficeTempFile(name)) continue;
            try
            {
                using var source = OpenShared(file);
                var entry = archive.CreateEntry(Path.GetRelativePath(folder, file).Replace('\\', '/'), CompressionLevel.Optimal);
                entry.LastWriteTime = File.GetLastWriteTime(file);
                using var target = entry.Open();
                source.CopyTo(target);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped++; }
        }
        return skipped;
    }

    /// <summary>~$bai.docx (Word/Excel giữ khóa riêng khi đang mở), ~WRL1234.tmp, *.tmp: không phải bài làm.</summary>
    internal static bool IsOfficeTempFile(string name) =>
        name.StartsWith("~$", StringComparison.Ordinal) || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);

    /// <summary>Mở đọc kể cả khi Word/Excel đang mở file để ghi (Explorer sao chép được thì ta cũng đọc được).</summary>
    internal static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public Task<SubmitOutcome> SubmitAsync(string assignmentId, string studentName, IReadOnlyList<string> paths, CancellationToken ct) =>
        SubmitAsync(assignmentId, studentName, paths.Select(p => (p, Path.GetFileName(p))).ToList(), collected: false, ct);

    /// <summary>
    /// Gửi file lên GV (blob nối tiếp rồi <see cref="SubmitMessage"/>) và chờ GV xác nhận kèm mã kiểm tra.
    /// Không bao giờ ném lỗi: mọi lỗi thành <see cref="SubmitOutcome.Error"/>.
    /// </summary>
    private async Task<SubmitOutcome> SubmitAsync(string assignmentId, string studentName, IReadOnlyList<(string Path, string Name)> files,
        bool collected, CancellationToken ct)
    {
        // Chụp lại file vào thư mục tạm trước: HS hay nộp khi Word vẫn đang mở bài (File.OpenRead sẽ lỗi "đang được dùng"),
        // và Word tự lưu giữa chừng thì SHA-256 tính trước và nội dung gửi sau sẽ lệch nhau.
        string snapshotDir = Path.Combine(Path.GetTempPath(), "QLPM-submit-" + StreamIds.New());
        try
        {
            return await SubmitCoreAsync(assignmentId, studentName, files, collected, snapshotDir, ct).ConfigureAwait(false);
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
        bool collected, string snapshotDir, CancellationToken ct)
    {
        if (!_assignments.TryGetValue(assignmentId, out var assignment))
            return new SubmitOutcome(new ReceivedAssignment(new AssignmentArgs(assignmentId, "?", null, []), "", _time.GetUtcNow()), false, "unknown-assignment", null, collected, 0);
        SubmitOutcome Fail(string error)
        {
            var o = new SubmitOutcome(assignment, false, error, null, collected, files.Count);
            SubmitCompleted?.Invoke(o);
            return o;
        }
        if (files.Count == 0) return Fail("no-files");
        studentName = (studentName ?? "").Trim();
        if (studentName.Length is 0 or > 80) return Fail("bad-student-name");
        StudentName = studentName;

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
        var submit = new SubmitMessage(assignmentId, StreamIds.New(), studentName, list, collected);
        var tcs = new TaskCompletionSource<SubmitAckMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _submitAcks[submit.SubmissionId] = tcs;
        try
        {
            for (int i = 0; i < files.Count; i++)
                if (list[i].Size > 0) await SendFileAsync(connection, list[i].TransferId, sendPaths[i], ct).ConfigureAwait(false);
            await connection.SendAsync(submit, ct).ConfigureAwait(false);
            var ack = await tcs.Task.WaitAsync(TimeSpan.FromMinutes(2), ct).ConfigureAwait(false);
            var outcome = new SubmitOutcome(assignment, ack.Ok, ack.Error, ack.Receipt, collected, list.Count);
            _log.LogInformation("Nộp bài \"{Title}\": {Result} {Receipt}", assignment.Args.Title, ack.Ok ? "OK" : ack.Error, ack.Receipt);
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
