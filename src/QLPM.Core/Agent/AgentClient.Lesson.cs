using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using QLPM.Core.Classroom;
using QLPM.Core.Protocol;
using QLPM.Core.Security;

namespace QLPM.Core.Agent;

/// <summary>Bài giảng đã giải nén trên máy HS, sẵn sàng mở bằng WebView2.</summary>
public sealed record LessonSession(LessonArgs Args, string Folder, string Entry);

public sealed partial class AgentClient
{
    private readonly ConcurrentDictionary<string, LessonSession> _lessons = new(StringComparer.Ordinal);
    private long _lastReportTick;

    /// <summary>Mở bài giảng: UI tạo cửa sổ WebView2 trỏ vào <see cref="LessonSession.Folder"/>.</summary>
    public event Action<LessonSession>? LessonOpened;
    /// <summary>GV đóng bài giảng (id).</summary>
    public event Action<string>? LessonClosed;

    private string LessonRoot => _options.LessonRoot
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QLPM", "lessons");

    private CommandResultMessage OpenLesson(CommandBody body)
    {
        var args = CommandArgs.Read<LessonArgs>(body.Args);
        string? error = args is null ? "bad-args" : args.Validate();
        if (error is not null) return new CommandResultMessage(body.Id, false, error);
        var p = args!.Package;
        string? temp = _transfers.Complete(p.TransferId, p.Size);
        if (temp is null) return new CommandResultMessage(body.Id, false, "file-incomplete");
        try
        {
            if (!string.Equals(Admin.DeployArgs.HashFile(temp), p.Sha256, StringComparison.OrdinalIgnoreCase))
                return new CommandResultMessage(body.Id, false, "hash-mismatch");
            string folder = Path.Combine(LessonRoot, args.Id);
            string entry = LessonPackage.Extract(temp, p.Name, args.Entry, folder);
            var session = new LessonSession(args, folder, entry);
            _lessons[args.Id] = session;
            _log.LogInformation("Mở bài giảng \"{Title}\" ({Entry}).", args.Title, entry);
            LessonOpened?.Invoke(session);
            return Ok(body, new { entry });
        }
        catch (InvalidDataException ex)
        {
            return new CommandResultMessage(body.Id, false, "bad-package:" + ex.Message);
        }
        finally { _transfers.Delete(p.TransferId); }
    }

    private CommandResultMessage CloseLesson(CommandBody body)
    {
        var args = CommandArgs.Read<LessonCloseArgs>(body.Args);
        if (args is null || !_lessons.TryRemove(args.Id, out _)) return new CommandResultMessage(body.Id, false, "unknown-lesson");
        LessonClosed?.Invoke(args.Id);
        return Ok(body);
    }

    /// <summary>Trang bài giảng gọi qlpm.report(obj): chuyển về GV. Tối đa ~5 lần/giây, ≤ 4 KB.</summary>
    public bool ReportLesson(string lessonId, string json)
    {
        if (!_lessons.ContainsKey(lessonId) || json.Length > LessonReportMessage.MaxBytes) return false;
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastReportTick) < 200) return false;
        Interlocked.Exchange(ref _lastReportTick, now);
        JsonElement data;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            data = doc.RootElement.Clone();
        }
        catch (JsonException) { return false; }
        var connection = _connection;
        if (connection is null) return false;
        _ = connection.SendAsync(new LessonReportMessage(lessonId, StudentName, data), CancellationToken.None)
            .ContinueWith(_ => { }, TaskScheduler.Default);
        return true;
    }
}
