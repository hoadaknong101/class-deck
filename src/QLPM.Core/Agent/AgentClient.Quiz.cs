using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using QLPM.Core.Classroom;
using QLPM.Core.Net;
using QLPM.Core.Protocol;
using QLPM.Core.Security;

namespace QLPM.Core.Agent;

/// <summary>Bài thi/bình chọn đang mở trên máy HS.</summary>
public sealed class QuizSession(QuizStartArgs args, DateTimeOffset startedAt)
{
    public QuizStartArgs Args { get; } = args;
    public DateTimeOffset StartedAt { get; } = startedAt;
    public DateTimeOffset? EndsAt => Args.Mode == QuizModes.Exam
        ? StartedAt.AddMinutes(Args.DurationMinutes + ExtraMinutes).AddSeconds(PausedSeconds) + (PausedAt is { } p ? DateTimeOffset.UtcNow - p : TimeSpan.Zero)
        : null;
    /// <summary>GV tạm dừng: đồng hồ đứng, không làm bài được.</summary>
    public DateTimeOffset? PausedAt { get; set; }
    public int PausedSeconds { get; set; }
    public bool IsPaused => PausedAt is not null;
    /// <summary>Phút GV cộng thêm (quiz.extend).</summary>
    public int ExtraMinutes { get; set; }
    /// <summary>Tên HS đã chọn ở phòng chờ ca thi: cửa sổ thi hiện tên này, không cho sửa.</summary>
    public string? FixedName { get; init; }
    public Dictionary<string, List<int>> Answers { get; set; } = new(StringComparer.Ordinal);
    /// <summary>Câu trả lời ngắn HS đã gõ, theo mã câu.</summary>
    public Dictionary<string, string> Texts { get; set; } = new(StringComparer.Ordinal);
    public bool Submitted { get; set; }
    /// <summary>Máy GV đã trả lời bản nộp cuối: true đã nhận, false từ chối, null chưa trả lời.</summary>
    public bool? Accepted { get; set; }
    /// <summary>Đã báo kết quả nộp cho giao diện (mỗi bài một lần, trừ khi lần đầu mới là "đang chờ gửi").</summary>
    internal int Reported;
}

public sealed record QuizOutcome(QuizSession Session, bool Ok, string? Error, double? Score, double? MaxScore);

public sealed partial class AgentClient
{
    private readonly ConcurrentDictionary<string, QuizSession> _quizzes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<QuizAckMessage>> _quizAcks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, QuizAnswerMessage> _pendingFinals = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<ExamEventMessage> _pendingExamEvents = new();
    private const int MaxPendingExamEvents = 500;

    /// <summary>
    /// Báo GV một sự kiện thi nghiêm ngặt. Mất mạng thì giữ (tối đa 500 tin) và gửi khi kết nối lại:
    /// rút dây mạng để gian lận rồi cắm lại thì GV vẫn thấy.
    /// </summary>
    public void ReportExamEvent(ExamEventMessage message)
    {
        var connection = _connection;
        if (connection is null) { QueueExamEvent(message); return; }
        _ = connection.SendAsync(message, CancellationToken.None).ContinueWith(t =>
        {
            if (t.IsFaulted || t.IsCanceled) QueueExamEvent(message);
        }, TaskScheduler.Default);
    }

    private void QueueExamEvent(ExamEventMessage message)
    {
        if (_pendingExamEvents.Count < MaxPendingExamEvents) _pendingExamEvents.Enqueue(message);
    }

    /// <summary>GV mở bài thi/bình chọn: UI hiện cửa sổ làm bài.</summary>
    public event Action<QuizSession>? QuizStarted;
    /// <summary>Đã nộp (HS bấm nộp, hết giờ, hoặc GV kết thúc): UI đóng cửa sổ, hiện điểm nếu có.</summary>
    public event Action<QuizOutcome>? QuizFinished;

    private CommandResultMessage StartQuiz(CommandBody body, SignedCommand signed)
    {
        var args = CommandArgs.Read<QuizStartArgs>(body.Args);
        string? error = args is null ? "bad-args" : args.Validate();
        if (error is not null) return new CommandResultMessage(body.Id, false, error);
        if (_quizzes.TryGetValue(args!.Id, out var existing) && !(existing.Submitted && existing.Accepted == false))
        {
            // GV gửi lại đề (máy vừa kết nối lại): không mở thêm, chỉ lấy theo giờ và trạng thái dừng của máy GV
            if (existing.Submitted) _ = FlushFinalAsync(existing);
            else ApplyTiming(existing, args);
            return Ok(body, new { already = true, submitted = existing.Submitted });
        }
        // ca thi: tên HS đã chọn ở phòng chờ
        string? fixedName = _lobbies.TryRemove(args.Id, out var lobby) ? lobby.Joined : null;
        fixedName ??= args.StudentName; // vào lại: tên máy GV đang giữ
        if (fixedName is not null) StudentName = fixedName;
        // vào trễ / vào lại: tính giờ từ lúc ca bắt đầu
        var session = new QuizSession(args, _time.GetUtcNow().AddSeconds(-args.ElapsedSeconds))
        {
            FixedName = fixedName,
            // phải có trước khi vòng tính giờ bên dưới chạy: thiếu phút cộng thêm thì máy vào trễ nộp ngay bài trắng
            ExtraMinutes = args.ExtraMinutes, PausedSeconds = args.PausedSeconds, PausedAt = args.Paused ? _time.GetUtcNow() : null,
            Answers = QuizScoring.Sanitize(args.Questions, args.Answers), Texts = QuizScoring.SanitizeTexts(args.Questions, args.Texts),
        };
        if (lobby is not null) QuizLobbyClosed?.Invoke(args.Id);
        _quizzes[args.Id] = session;
        _log.LogInformation("Mở {Mode} \"{Title}\" ({Count} câu).", args.Mode, args.Title, args.Questions.Count);
        QuizStarted?.Invoke(session);
        if (args.Lockdown is { LockSecureOptions: true }) _ = LockSecureOptionsAsync(args.Id, body, signed);
        if (session.EndsAt is not null)
            _ = Task.Run(async () =>
            {
                // Hết giờ trên máy HS: tự nộp (GV cũng gửi quiz.stop khi kết thúc). Xem lại mỗi giây vì GV có thể cộng giờ, tạm dừng.
                while (!session.Submitted && (session.IsPaused || session.EndsAt is { } end && end > _time.GetUtcNow()))
                    await Task.Delay(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                if (!session.Submitted) await SubmitQuizAsync(args.Id, StudentName, null, CancellationToken.None).ConfigureAwait(false);
            });
        return Ok(body, new { started = args.Id });
    }

    private void ApplyTiming(QuizSession session, QuizStartArgs args)
    {
        if (args.Mode != QuizModes.Exam || args.ElapsedSeconds == 0) return; // gửi trùng lúc bắt đầu: giữ nguyên
        bool extended = session.ExtraMinutes != args.ExtraMinutes, paused = session.IsPaused != args.Paused;
        session.ExtraMinutes = args.ExtraMinutes;
        session.PausedSeconds = args.PausedSeconds;
        session.PausedAt = args.Paused ? _time.GetUtcNow() : null;
        if (extended) QuizExtended?.Invoke(session);
        if (paused) QuizPauseChanged?.Invoke(session);
    }

    /// <summary>
    /// Thi nghiêm ngặt: chuyển chính lệnh quiz.start đã ký cho Helper để bỏ các lựa chọn trên màn hình Ctrl+Alt+Del
    /// (Helper tự kiểm chữ ký GV, không tin Agent). Không được thì báo GV.
    /// </summary>
    private async Task LockSecureOptionsAsync(string quizId, CommandBody body, SignedCommand signed)
    {
        var result = await ForwardToHelperAsync(body, signed, CancellationToken.None).ConfigureAwait(false);
        if (result.Ok) return;
        _log.LogWarning("Không bỏ được các lựa chọn Ctrl+Alt+Del cho bài thi {Id}: {Error}", quizId, result.Error);
        ReportExamEvent(new ExamEventMessage(quizId, ExamEventKinds.LockdownFailed, "màn hình Ctrl+Alt+Del: " + result.Error, 1, _time.GetUtcNow()));
    }

    /// <summary>Cộng giờ / tạm dừng: báo Helper lùi hạn khóa màn hình Ctrl+Alt+Del, nếu không khóa hết hạn trước khi thi xong. Helper bản cũ trả unknown-command.</summary>
    private void KeepSecureOptionsLocked(QuizSession session, CommandBody body, SignedCommand signed)
    {
        if (session is { Submitted: false, Args.Lockdown: { LockSecureOptions: true } }) _ = ForwardToHelperAsync(body, signed, CancellationToken.None);
    }

    private CommandResultMessage StopQuiz(CommandBody body, SignedCommand signed)
    {
        var args = CommandArgs.Read<QuizStopArgs>(body.Args);
        if (args is not null && _lobbies.TryRemove(args.Id, out _))
        {
            // ca thi kết thúc / bị hủy khi máy này còn ở phòng chờ
            QuizLobbyClosed?.Invoke(args.Id);
            if (!_quizzes.ContainsKey(args.Id)) return Ok(body, new { stopped = args.Id, lobby = true });
        }
        if (args is null || !_quizzes.TryGetValue(args.Id, out var session)) return new CommandResultMessage(body.Id, false, "unknown-quiz");
        if (session.Args.Lockdown is { LockSecureOptions: true })
            _ = ForwardToHelperAsync(body, signed, CancellationToken.None); // Helper trả lại màn hình Ctrl+Alt+Del
        if (!session.Submitted) _ = SubmitQuizAsync(args.Id, StudentName, null, CancellationToken.None);
        return Ok(body, new { stopped = args.Id, wasSubmitted = session.Submitted });
    }

    /// <summary>HS chọn đáp án: lưu tạm trên máy GV (mất điện giữa giờ vẫn còn).</summary>
    public void SaveQuizAnswers(string quizId, string studentName, Dictionary<string, List<int>> answers, Dictionary<string, string>? texts = null)
    {
        if (!_quizzes.TryGetValue(quizId, out var session) || session.Submitted) return;
        session.Answers = answers;
        if (texts is not null) session.Texts = texts;
        if (!string.IsNullOrWhiteSpace(studentName)) StudentName = studentName.Trim();
        var connection = _connection;
        if (connection is null) return;
        _ = connection.SendAsync(new QuizAnswerMessage(quizId, StudentName, answers, Final: false, TextsOrNull(session)), CancellationToken.None)
            .ContinueWith(_ => { }, TaskScheduler.Default);
    }

    /// <summary>Nộp bài thi. <paramref name="answers"/> null = dùng câu trả lời đã lưu. Mất mạng thì giữ lại và gửi khi kết nối lại.</summary>
    public async Task<QuizOutcome> SubmitQuizAsync(string quizId, string studentName, Dictionary<string, List<int>>? answers, CancellationToken ct,
        Dictionary<string, string>? texts = null)
    {
        if (!_quizzes.TryGetValue(quizId, out var session))
            return new QuizOutcome(new QuizSession(new QuizStartArgs(quizId, "?", []), _time.GetUtcNow()), false, "unknown-quiz", null, null);
        lock (session)
        {
            if (session.Submitted) return new QuizOutcome(session, false, "already-submitted", null, null);
            session.Submitted = true;
            if (answers is not null) session.Answers = answers;
            if (texts is not null) session.Texts = texts;
        }
        if (!string.IsNullOrWhiteSpace(studentName)) StudentName = studentName.Trim();
        // Giữ bản nộp tới khi máy GV trả lời. Cất TRƯỚC khi gửi: rớt mạng giữa chừng thì lần kết nối lại đã thấy nó trong hàng chờ.
        _pendingFinals[quizId] = new QuizAnswerMessage(quizId, StudentName, session.Answers, Final: true, TextsOrNull(session));
        var outcome = await SendFinalAsync(session, ct).ConfigureAwait(false);
        Report(outcome);
        if (outcome.Error == Queued) _ = RetryFinalAsync(session);
        return outcome;
    }

    private const string Queued = "queued";

    private static Dictionary<string, string>? TextsOrNull(QuizSession s) => s.Texts.Count > 0 ? s.Texts : null;

    /// <summary>Báo giao diện: một lần khi nộp, và thêm một lần khi bài đang chờ cuối cùng được trả lời.</summary>
    private void Report(QuizOutcome outcome)
    {
        int level = outcome.Error == Queued ? 1 : 2;
        int before = outcome.Session.Reported;
        if (before >= level || Interlocked.CompareExchange(ref outcome.Session.Reported, level, before) != before) return;
        QuizFinished?.Invoke(outcome);
    }

    private async Task<QuizOutcome> SendFinalAsync(QuizSession session, CancellationToken ct)
    {
        string id = session.Args.Id;
        var queued = new QuizOutcome(session, true, Queued, null, null);
        if (!_pendingFinals.TryGetValue(id, out var message)) return queued; // lần gửi khác vừa được trả lời và đã báo
        var connection = _connection;
        if (connection is null)
        {
            _log.LogWarning("Nộp bài thi khi mất kết nối: giữ lại, gửi khi kết nối lại.");
            return queued;
        }
        // Hai lần gửi có thể chồng nhau (gửi lại khi vừa kết nối): cùng chờ một phản hồi, máy GV nhận trùng vẫn trả lời như nhau
        var tcs = _quizAcks.GetOrAdd(id, _ => new TaskCompletionSource<QuizAckMessage>(TaskCreationOptions.RunContinuationsAsynchronously));
        try
        {
            await connection.SendAsync(message, ct).ConfigureAwait(false);
            var ack = await tcs.Task.WaitAsync(_options.QuizAckTimeout, ct).ConfigureAwait(false);
            _pendingFinals.TryRemove(id, out _);
            _quizAcks.TryRemove(new(id, tcs));
            session.Accepted = ack.Ok;
            _log.LogInformation("Nộp bài thi {Id}: {Result} {Score}/{Max}", id, ack.Ok ? "OK" : ack.Error, ack.Score, ack.MaxScore);
            return new QuizOutcome(session, ack.Ok, ack.Error, ack.Score, ack.MaxScore);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or TimeoutException) { return queued; }
    }

    /// <summary>
    /// Bài đã nộp mà chưa có phản hồi: thử lại tới khi máy GV trả lời. Kết nối lại cũng gửi ngay (<see cref="ResendPendingQuizzes"/>); vòng này
    /// lo trường hợp kết nối vẫn còn mà phản hồi bị mất, hoặc máy đang chờ GV duyệt.
    /// </summary>
    private async Task RetryFinalAsync(QuizSession session)
    {
        for (var wait = _options.QuizAckTimeout / 3; _pendingFinals.ContainsKey(session.Args.Id); wait = wait * 2 < _options.QuizAckTimeout * 2 ? wait * 2 : _options.QuizAckTimeout * 2)
        {
            await Task.Delay(wait).ConfigureAwait(false);
            await FlushFinalAsync(session).ConfigureAwait(false);
        }
    }

    private async Task FlushFinalAsync(QuizSession session)
    {
        if (_connection is null || !_pendingFinals.ContainsKey(session.Args.Id)) return;
        try
        {
            var outcome = await SendFinalAsync(session, CancellationToken.None).ConfigureAwait(false);
            if (outcome.Error != Queued) Report(outcome);
        }
        catch (Exception ex) { _log.LogWarning("Gửi lại bài thi {Id} lỗi: {Error}", session.Args.Id, ex.Message); }
    }

    /// <summary>Gọi ngay sau khi kết nối lại: gửi các bài thi đã nộp lúc mất mạng.</summary>
    private void ResendPendingQuizzes(FramedConnection connection)
    {
        if (!_pendingExamEvents.IsEmpty)
            _ = Task.Run(async () =>
            {
                while (_pendingExamEvents.TryDequeue(out var ev))
                {
                    try { await connection.SendAsync(ev, CancellationToken.None).ConfigureAwait(false); }
                    catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { QueueExamEvent(ev); return; }
                }
            });
        foreach (var id in _pendingFinals.Keys)
            if (_quizzes.TryGetValue(id, out var session)) _ = Task.Run(() => FlushFinalAsync(session));
    }

    /// <summary>
    /// Phản hồi tới sau khi lần gửi đã hết hạn chờ vẫn được giữ cho lần thử kế tiếp lấy. Bỏ đi thì máy GV trả lời chậm hơn hạn chờ sẽ làm
    /// máy HS gửi lại mãi và đứng ở "đang chờ gửi" dù bài đã được nhận.
    /// </summary>
    private void ReceiveQuizAck(QuizAckMessage ack)
    {
        if (_quizAcks.TryGetValue(ack.QuizId ?? "", out var tcs)) tcs.TrySetResult(ack);
    }

    // ───────────── Phòng chờ ca thi ─────────────

    private readonly ConcurrentDictionary<string, QuizLobby> _lobbies = new(StringComparer.Ordinal);

    /// <summary>GV mở ca thi: UI hiện danh sách tên để HS chọn.</summary>
    public event Action<QuizLobby>? QuizLobbyOpened;
    /// <summary>Trạng thái phòng chờ đổi (đã chọn / bị từ chối / tên bạn khác vừa chọn).</summary>
    public event Action<QuizLobby>? QuizLobbyUpdated;
    /// <summary>Phòng chờ đóng: bắt đầu làm bài (QuizStarted theo sau) hoặc GV hủy / thu bài.</summary>
    public event Action<string>? QuizLobbyClosed;
    /// <summary>GV cộng thêm giờ cho bài đang làm.</summary>
    public event Action<QuizSession>? QuizExtended;
    /// <summary>GV tạm dừng / cho làm tiếp.</summary>
    public event Action<QuizSession>? QuizPauseChanged;
    /// <summary>GV công bố điểm / mở bài chữa.</summary>
    public event Action<QuizReviewMessage>? QuizReviewReceived;

    private CommandResultMessage PauseQuiz(CommandBody body, SignedCommand signed)
    {
        var args = CommandArgs.Read<QuizPauseArgs>(body.Args);
        string? error = args is null ? "bad-args" : args.Validate();
        if (error is not null) return new CommandResultMessage(body.Id, false, error);
        if (!_quizzes.TryGetValue(args!.Id, out var session)) return new CommandResultMessage(body.Id, false, "unknown-quiz");
        KeepSecureOptionsLocked(session, body, signed);
        session.PausedSeconds = args.PausedSeconds;
        if (args.Paused) session.PausedAt ??= _time.GetUtcNow();
        else session.PausedAt = null;
        _log.LogInformation("Bài thi {Id}: {State}.", args.Id, args.Paused ? "tạm dừng" : "làm tiếp");
        QuizPauseChanged?.Invoke(session);
        return Ok(body, new { paused = args.Paused });
    }

    private void ReceiveQuizReview(QuizReviewMessage review)
    {
        if (review.Items is { Count: > QuizStartArgs.MaxQuestions } || !ReviewModes.IsValid(review.Mode)) return;
        QuizReviewReceived?.Invoke(review);
    }

    private CommandResultMessage OpenQuizLobby(CommandBody body)
    {
        var args = CommandArgs.Read<QuizLobbyArgs>(body.Args);
        string? error = args is null ? "bad-args" : args.Validate();
        if (error is not null) return new CommandResultMessage(body.Id, false, error);
        // bài ở máy này đã bị từ chối (HS đổi sang máy khác) thì máy được dùng lại cho HS mới
        if (_quizzes.TryGetValue(args!.Id, out var existing) && existing.Accepted != false) return Ok(body, new { already = true });
        var lobby = _lobbies.GetOrAdd(args.Id, _ => new QuizLobby(args));
        lobby.Taken = args.Taken ?? [];
        _log.LogInformation("Phòng chờ ca thi \"{Title}\" ({Count} tên).", args.Title, args.Roster.Count);
        QuizLobbyOpened?.Invoke(lobby);
        return Ok(body, new { lobby = args.Id });
    }

    /// <summary>HS bấm tên mình (null: chọn lại). Kết quả về qua <see cref="QuizLobbyUpdated"/>.</summary>
    public bool JoinQuizLobby(string quizId, string? studentName)
    {
        if (!_lobbies.TryGetValue(quizId, out var lobby)) return false;
        var connection = _connection;
        if (connection is null)
        {
            lobby.Error = "offline";
            QuizLobbyUpdated?.Invoke(lobby);
            return false;
        }
        lobby.Pending = true;
        _ = connection.SendAsync(new QuizJoinMessage(quizId, studentName), CancellationToken.None).ContinueWith(t =>
        {
            if (!t.IsFaulted && !t.IsCanceled) return;
            lobby.Pending = false;
            lobby.Error = "offline";
            QuizLobbyUpdated?.Invoke(lobby);
        }, TaskScheduler.Default);
        return true;
    }

    private void ReceiveQuizLobby(QuizLobbyMessage message)
    {
        if (!_lobbies.TryGetValue(message.QuizId ?? "", out var lobby)) return;
        lobby.Pending = false;
        lobby.Joined = message.Joined;
        lobby.Taken = message.Taken ?? [];
        lobby.Error = message.Error;
        QuizLobbyUpdated?.Invoke(lobby);
    }

    private CommandResultMessage ExtendQuiz(CommandBody body, SignedCommand signed)
    {
        var args = CommandArgs.Read<QuizExtendArgs>(body.Args);
        string? error = args is null ? "bad-args" : args.Validate();
        if (error is not null) return new CommandResultMessage(body.Id, false, error);
        if (!_quizzes.TryGetValue(args!.Id, out var session)) return new CommandResultMessage(body.Id, false, "unknown-quiz");
        KeepSecureOptionsLocked(session, body, signed);
        session.ExtraMinutes = args.ExtraMinutes;
        QuizExtended?.Invoke(session);
        return Ok(body, new { extended = args.ExtraMinutes, endsAt = session.EndsAt });
    }
}

/// <summary>Phòng chờ một ca thi trên máy HS.</summary>
public sealed class QuizLobby(QuizLobbyArgs args)
{
    public QuizLobbyArgs Args { get; } = args;
    /// <summary>Tên máy GV đã nhận cho máy này.</summary>
    public string? Joined { get; set; }
    /// <summary>Tên đã có máy chọn (kể cả máy này).</summary>
    public List<string> Taken { get; set; } = [];
    /// <summary>Lỗi lần chọn gần nhất (<see cref="QuizJoinErrors"/>, hoặc "offline").</summary>
    public string? Error { get; set; }
    /// <summary>Đã gửi lựa chọn, chờ GV trả lời.</summary>
    public bool Pending { get; set; }
}
