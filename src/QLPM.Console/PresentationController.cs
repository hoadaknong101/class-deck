using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using QLPM.Core.Agent;
using QLPM.Core.Protocol;
using QLPM.Core.Security;
using QLPM.Core.Teacher;

namespace QLPM.Console;

/// <summary>
/// Chiếu màn hình GV cho cả lớp: chụp màn hình máy GV, nén JPEG thích ứng, gửi cùng một khung tới mọi máy
/// đã nhận lệnh present.start. Khung không đổi thì không gửi (slide tĩnh gần như không tốn băng thông).
/// Gửi unicast từng máy qua TLS: phòng 40 máy cần mạng 1 Gbps nếu màn hình thay đổi liên tục; multicast để sau.
/// Chế độ chuyển tiếp (<see cref="RelaySource"/> khác null): không tự chụp, mà chuyển tiếp khung hình của một máy HS
/// (đẩy vào bằng <see cref="PushFrame"/>) tới các máy còn lại.
/// </summary>
public sealed class PresentationController : IAsyncDisposable
{
    public const int MaxWidth = 1280;
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(200);

    private readonly TeacherServer _server;
    private readonly ILogger _log;
    private readonly IScreenCapturer _capturer;
    private readonly ConcurrentDictionary<string, byte> _viewers = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _stream = StreamIds.New();
    private readonly bool _lockInput;
    private CancellationTokenSource? _cts;
    private ThumbnailStreamer? _streamer;
    private Task? _loop;
    private ThumbnailMessage? _lastRelayed;
    private int _relaySending;

    public PresentationController(TeacherServer server, ILogger log, bool lockInput, IScreenCapturer? capturer = null, string? relaySource = null)
    {
        _server = server;
        _log = log;
        _lockInput = lockInput;
        _capturer = capturer ?? new GdiScreenCapturer();
        RelaySource = relaySource;
    }

    /// <summary>Máy HS đang được chiếu cho cả lớp; null = chiếu màn hình GV.</summary>
    public string? RelaySource { get; }

    public int ViewerCount => _viewers.Count;

    public async Task StartAsync(IEnumerable<string> machines)
    {
        _cts = new CancellationTokenSource();
        await AddViewersAsync(machines);
        if (RelaySource is not null)
        {
            _log.LogInformation("Bắt đầu chiếu màn hình {Source} tới {Count} máy.", RelaySource, _viewers.Count);
            return;
        }
        _streamer = new ThumbnailStreamer(_capturer, SendFrameAsync, _log);
        var token = _cts.Token;
        _loop = Task.Run(async () =>
        {
            try { await _streamer.RunAsync(MaxWidth, Interval, _stream, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _log.LogError(ex, "Luồng chiếu màn hình lỗi."); }
        }, CancellationToken.None);
        _log.LogInformation("Bắt đầu chiếu màn hình GV tới {Count} máy{Lock}.", _viewers.Count, _lockInput ? " (khóa chuột/phím HS)" : "");
    }

    /// <summary>Thêm máy (vd. máy vừa kết nối giữa chừng) vào buổi chiếu.</summary>
    public async Task AddViewersAsync(IEnumerable<string> machines)
    {
        var targets = machines.Where(m => !_viewers.ContainsKey(m) &&
                                          !string.Equals(m, RelaySource, StringComparison.OrdinalIgnoreCase)).ToList();
        if (targets.Count == 0) return;
        var results = await _server.SendCommandToManyAsync(targets, CommandTypes.PresentStart,
            CommandArgs.ToElement(new PresentArgs(_stream, _lockInput)));
        foreach (var (machine, result) in results)
        {
            if (result.Ok) _viewers[machine] = 0;
            else _log.LogWarning("{Machine}: không nhận chiếu màn hình: {Error}", machine, result.Error);
        }
        _streamer?.ForceRefresh(); // máy mới cần khung đầy đủ ngay
        if (_lastRelayed is { } last)
        {
            var fresh = results.Where(r => r.Value.Ok).Select(r => r.Key).ToList();
            if (fresh.Count > 0) await _server.SendToManyAsync(fresh, last);
        }
    }

    /// <summary>
    /// Chế độ chuyển tiếp: gửi khung của máy nguồn tới cả lớp. Nếu lần gửi trước chưa xong thì bỏ khung này
    /// (khung sau sẽ thay), để máy chậm không làm dồn ứ bộ nhớ.
    /// </summary>
    public void PushFrame(ThumbnailMessage frame)
    {
        if (RelaySource is null || _cts is null || _cts.IsCancellationRequested) return;
        var relayed = frame with { Stream = _stream };
        if (relayed.Jpeg is not null) _lastRelayed = relayed;
        if (Interlocked.Exchange(ref _relaySending, 1) == 1) return;
        var token = _cts.Token;
        _ = Task.Run(async () =>
        {
            try { if (!_viewers.IsEmpty) await _server.SendToManyAsync(_viewers.Keys, relayed, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            finally { Volatile.Write(ref _relaySending, 0); }
        }, CancellationToken.None);
    }

    public void RemoveViewer(string machine) => _viewers.TryRemove(machine, out _);

    private Task SendFrameAsync(ThumbnailMessage frame, CancellationToken ct) =>
        _viewers.IsEmpty ? Task.CompletedTask : _server.SendToManyAsync(_viewers.Keys, frame, ct);

    public async ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        if (_loop is not null) { try { await _loop; } catch { } }
        var viewers = _viewers.Keys.ToList();
        _viewers.Clear();
        if (viewers.Count > 0) await _server.SendCommandToManyAsync(viewers, CommandTypes.PresentStop);
        _log.LogInformation("Dừng chiếu màn hình {Source} ({Count} máy).", RelaySource ?? "GV", viewers.Count);
        _cts?.Dispose();
    }
}
