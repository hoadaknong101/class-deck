using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using QLPM.Core.Audit;
using QLPM.Core.Classroom;
using QLPM.Core.Protocol;
using QLPM.Core.Security;

namespace QLPM.Core.Teacher;

/// <summary>
/// Đưa máy vừa kết nối lại về đúng trạng thái bài thi. Lệnh bắt đầu / cộng giờ / tạm dừng / thu bài chỉ tới được máy đang trực tuyến, nên máy
/// rớt mạng đúng lúc đó sẽ tự nộp sớm, đứng mãi ở "tạm dừng" hoặc kẹt trong phòng chờ nếu không gửi lại.
/// </summary>
public sealed class QuizResync(QuizBook book, Func<TeacherServer?> server, AuditLog audit, ILogger log)
{
    private const int MaxTries = 5;
    /// <summary>Đề có ảnh nặng vài MB mỗi máy: cả phòng cùng nhận qua mạng 100 Mbit/s hoặc Wi-Fi mất hơn 15 giây mặc định.</summary>
    public static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(60);
    // máy → phiên đã đồng bộ và số lần đã thử
    private readonly ConcurrentDictionary<string, (string Session, int Tries)> _synced = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Gọi mỗi khi máy ĐÃ DUYỆT báo trạng thái; mỗi phiên kết nối chỉ gửi một lần, lỗi mạng thì lần báo sau thử lại. Không ném lỗi.
    /// </summary>
    public async Task OnMachineAsync(StudentInfo info)
    {
        if (!info.Online) return;
        var state = _synced.GetValueOrDefault(info.MachineName);
        int tries = state.Session == info.SessionId ? state.Tries : 0;
        if (state.Session == info.SessionId && tries <= 0) return; // xong rồi, hoặc đang chạy
        // giữ chỗ trước khi gửi: heartbeat kế tiếp không gửi trùng
        if (state.Session is null ? !_synced.TryAdd(info.MachineName, (info.SessionId, 0)) : !_synced.TryUpdate(info.MachineName, (info.SessionId, 0), state)) return;
        try
        {
            if (!await SyncAsync(info).ConfigureAwait(false) && tries + 1 < MaxTries)
                _synced.TryUpdate(info.MachineName, (info.SessionId, tries + 1), (info.SessionId, 0));
        }
        catch (Exception ex)
        {
            log.LogError(ex, "{Machine}: đồng bộ lại bài thi lỗi.", info.MachineName);
        }
    }

    private async Task<bool> SyncAsync(StudentInfo info)
    {
        bool ok = true;
        foreach (var action in book.SyncActions(info.MachineName))
        {
            if (server() is not { } srv) return true;
            string id = action.QuizId;
            if (action is { Kind: QuizSyncKind.Lobby, Record: { } waiting })
            {
                if (!info.Supports(AgentCaps.QuizLobby)) continue;
                var r = await srv.SendCommandAsync(info.MachineName, CommandTypes.QuizLobby, CommandArgs.ToElement(book.LobbyArgs(waiting))).ConfigureAwait(false);
                if (r.Ok)
                    await srv.SendToManyAsync([info.MachineName], new QuizLobbyMessage(id, waiting.Joined.GetValueOrDefault(info.MachineName), book.TakenNames(waiting))).ConfigureAwait(false);
                ok &= Done(r);
            }
            else if (action is { Kind: QuizSyncKind.Start, Record: { } running })
            {
                audit.Append("quiz.resync", new { id, machine = info.MachineName });
                var r = await StartLateAsync(srv, book, running, info.MachineName).ConfigureAwait(false);
                if (r.Ok) log.LogInformation("{Machine} kết nối lại: đã gửi lại bài \"{Title}\".", info.MachineName, running.Args.Title);
                else log.LogWarning("{Machine} kết nối lại: chưa gửi lại được bài \"{Title}\": {Error}", info.MachineName, running.Args.Title, r.Error);
                ok &= Done(r);
            }
            else
            {
                // máy không giữ bài này thì trả unknown-quiz: không có gì phải thu
                ok &= Done(await srv.SendCommandAsync(info.MachineName, CommandTypes.QuizStop, CommandArgs.ToElement(new QuizStopArgs(id))).ConfigureAwait(false));
            }
        }
        return ok;
    }

    /// <summary>
    /// Phát đề cho máy vào sau. Đề đã kèm phút cộng thêm và trạng thái tạm dừng; vẫn gửi riêng hai lệnh đó vì Agent bản cũ chỉ hiểu cách này.
    /// </summary>
    public static async Task<CommandResultMessage> StartLateAsync(TeacherServer server, QuizBook book, QuizRecord record, string machine)
    {
        var result = await server.SendCommandAsync(machine, CommandTypes.QuizStart, CommandArgs.ToElement(book.ArgsFor(record, machine, late: true)), StartTimeout).ConfigureAwait(false);
        if (!result.Ok) return result;
        if (record.ExtraMinutes > 0)
            await server.SendCommandAsync(machine, CommandTypes.QuizExtend, CommandArgs.ToElement(new QuizExtendArgs(record.Args.Id, record.ExtraMinutes))).ConfigureAwait(false);
        if (record.PausedSeconds > 0 || record.IsPaused)
            await server.SendCommandAsync(machine, CommandTypes.QuizPause,
                CommandArgs.ToElement(new QuizPauseArgs(record.Args.Id, record.IsPaused, book.PausedSecondsNow(record)))).ConfigureAwait(false);
        return result;
    }

    /// <summary>Lệnh đã tới máy (kể cả khi máy từ chối). Chỉ lỗi đường truyền mới đáng gửi lại.</summary>
    private static bool Done(CommandResultMessage r) => r.Ok || r.Error is not ("timeout" or "send-failed" or "disconnected" or "offline");
}
