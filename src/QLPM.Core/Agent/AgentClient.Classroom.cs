using System.Collections.Concurrent;
using System.IO.Compression;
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

    private string AssignmentRoot => _options.AssignmentRoot
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "QLPM", "Bài tập");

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
                ZipFile.CreateFromDirectory(assignment.Folder, zip, CompressionLevel.Optimal, includeBaseDirectory: false);
                string name = AssignmentLimits.SafeFolderName(assignment.Args.Title, "bai-lam") + ".zip";
                await SubmitAsync(assignment.Args.Id, StudentName, [(zip, name)], collected: true, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning("Thu bài lỗi: {Message}", ex.Message);
                SubmitCompleted?.Invoke(new SubmitOutcome(assignment, false, "io-error", null, true, 0));
            }
            finally { try { File.Delete(zip); } catch (IOException) { } }
        });
        return Ok(body, new { collecting = assignment.Args.Title });
    }

    public Task<SubmitOutcome> SubmitAsync(string assignmentId, string studentName, IReadOnlyList<string> paths, CancellationToken ct) =>
        SubmitAsync(assignmentId, studentName, paths.Select(p => (p, Path.GetFileName(p))).ToList(), collected: false, ct);

    /// <summary>Gửi file lên GV (blob nối tiếp rồi <see cref="SubmitMessage"/>) và chờ GV xác nhận kèm mã kiểm tra.</summary>
    private async Task<SubmitOutcome> SubmitAsync(string assignmentId, string studentName, IReadOnlyList<(string Path, string Name)> files,
        bool collected, CancellationToken ct)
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

        var list = new List<AssignmentFile>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, name) in files)
        {
            var info = new FileInfo(path);
            if (!info.Exists) return Fail("no-file");
            string unique = name;
            for (int i = 2; !names.Add(unique); i++) unique = $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}";
            list.Add(new AssignmentFile(StreamIds.New(), unique, info.Length, Admin.DeployArgs.HashFile(path)));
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
                await SendFileAsync(connection, list[i].TransferId, files[i].Path, ct).ConfigureAwait(false);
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
