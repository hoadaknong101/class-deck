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
    public DateTimeOffset? EndsAt => Args.Mode == QuizModes.Exam ? StartedAt.AddMinutes(Args.DurationMinutes) : null;
    public Dictionary<string, List<int>> Answers { get; set; } = new(StringComparer.Ordinal);
    /// <summary>Câu trả lời ngắn HS đã gõ, theo mã câu.</summary>
    public Dictionary<string, string> Texts { get; set; } = new(StringComparer.Ordinal);
    public bool Submitted { get; set; }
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
        if (_quizzes.TryGetValue(args!.Id, out var existing)) return Ok(body, new { already = true, submitted = existing.Submitted });
        var session = new QuizSession(args, _time.GetUtcNow());
        _quizzes[args.Id] = session;
        _log.LogInformation("Mở {Mode} \"{Title}\" ({Count} câu).", args.Mode, args.Title, args.Questions.Count);
        QuizStarted?.Invoke(session);
        if (args.Lockdown is { LockSecureOptions: true }) _ = LockSecureOptionsAsync(args.Id, body, signed);
        if (session.EndsAt is { } ends)
            _ = Task.Run(async () =>
            {
                // Hết giờ trên máy HS: tự nộp (GV cũng gửi quiz.stop khi kết thúc).
                await Task.Delay(ends - _time.GetUtcNow() + TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                if (!session.Submitted) await SubmitQuizAsync(args.Id, StudentName, null, CancellationToken.None).ConfigureAwait(false);
            });
        return Ok(body, new { started = args.Id });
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

    private CommandResultMessage StopQuiz(CommandBody body, SignedCommand signed)
    {
        var args = CommandArgs.Read<QuizStopArgs>(body.Args);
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
        var message = new QuizAnswerMessage(quizId, StudentName, session.Answers, Final: true, TextsOrNull(session));
        var outcome = await SendFinalAsync(session, message, ct).ConfigureAwait(false);
        QuizFinished?.Invoke(outcome);
        return outcome;
    }

    private static Dictionary<string, string>? TextsOrNull(QuizSession s) => s.Texts.Count > 0 ? s.Texts : null;

    private async Task<QuizOutcome> SendFinalAsync(QuizSession session, QuizAnswerMessage message, CancellationToken ct)
    {
        var connection = _connection;
        if (connection is null)
        {
            _pendingFinals[message.QuizId] = message;
            _log.LogWarning("Nộp bài thi khi mất kết nối: giữ lại, gửi khi kết nối lại.");
            return new QuizOutcome(session, true, "queued", null, null);
        }
        var tcs = new TaskCompletionSource<QuizAckMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _quizAcks[message.QuizId] = tcs;
        try
        {
            await connection.SendAsync(message, ct).ConfigureAwait(false);
            var ack = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
            _pendingFinals.TryRemove(message.QuizId, out _);
            _log.LogInformation("Nộp bài thi {Id}: {Result} {Score}/{Max}", message.QuizId, ack.Ok ? "OK" : ack.Error, ack.Score, ack.MaxScore);
            return new QuizOutcome(session, ack.Ok, ack.Error, ack.Score, ack.MaxScore);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or TimeoutException)
        {
            _pendingFinals[message.QuizId] = message;
            return new QuizOutcome(session, true, "queued", null, null);
        }
        finally { _quizAcks.TryRemove(message.QuizId, out _); }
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
        foreach (var (id, message) in _pendingFinals)
        {
            if (!_quizzes.TryGetValue(id, out var session)) continue;
            _ = Task.Run(async () =>
            {
                var outcome = await SendFinalAsync(session, message, CancellationToken.None).ConfigureAwait(false);
                if (outcome.Error != "queued") QuizFinished?.Invoke(outcome);
            });
        }
    }

    private void ReceiveQuizAck(QuizAckMessage ack)
    {
        if (_quizAcks.TryRemove(ack.QuizId ?? "", out var tcs)) tcs.TrySetResult(ack);
    }
}
