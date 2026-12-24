using Microsoft.Extensions.Logging;
using QLPM.Core.Agent;
using QLPM.Core.Net;
using QLPM.Core.Media;
using QLPM.Core.Protocol;
using QLPM.Core.Security;
using QLPM.Core.Teacher;

namespace QLPM.Console.Features.ScreenShare;

/// <summary>
/// Chiếu màn hình GV cho cả lớp: chụp MỘT màn hình của máy GV, nén JPEG thích ứng trong khoảng của mức chất lượng,
/// mã hóa một lần rồi gửi bản sao tới từng máy (unicast TLS) qua <see cref="FrameFanout"/>.
/// Khung không đổi thì không gửi (slide tĩnh gần như không tốn băng thông).
/// <para>Băng thông: khi hình đổi liên tục, mỗi khung nhân theo số máy. Bộ chụp tự giãn nhịp để tổng không vượt
/// <see cref="PresentOptions.BudgetBps"/> (mặc định nửa tốc độ card mạng máy GV); máy chậm chỉ bị bỏ khung, không kéo cả lớp.</para>
/// Chế độ chuyển tiếp (<see cref="RelaySource"/> khác null): không tự chụp, mà chuyển tiếp khung hình của một máy HS
/// (đẩy vào bằng <see cref="PushFrame"/>) tới các máy còn lại, cũng trong ngân sách đó.
/// </summary>
public sealed class PresentationController : IAsyncDisposable
{
    /// <summary>Mức chất lượng, màn hình GV cần chiếu (id; null/"" = màn hình chính), ngân sách băng thông (bit/giây).</summary>
    /// <param name="UseH264">Chiếu màn hình GV bằng H.264 cho máy hỗ trợ (máy cũ vẫn nhận JPEG).</param>
    /// <param name="Multicast">Nhóm multicast; null = gửi H.264 qua từng kết nối TLS.</param>
    public sealed record PresentOptions(StreamPreset Preset, string? Display, long BudgetBps, bool UseH264 = false,
        System.Net.IPEndPoint? Multicast = null, int MulticastTtl = 1);

    private VideoPresentation? _video;
    private bool _jpegStarted;

    private readonly TeacherServer _server;
    private readonly ILogger _log;
    private readonly IScreenCapturer _capturer;
    private readonly FrameFanout _fanout;
    private readonly string _stream = StreamIds.New();
    private readonly bool _lockInput;
    private CancellationTokenSource? _cts;
    private ThumbnailStreamer? _streamer;
    private Task? _loop;

    // Chuyển tiếp: khung đến sớm hơn ngân sách cho phép thì giữ lại (khung mới nhất), gửi khi tới lượt.
    private readonly object _relayLock = new();
    private DateTime _relayNextAllowed;
    private byte[]? _relayHeld;
    private bool _relayTimerArmed;
    private long _relayFrames;

    public PresentationController(TeacherServer server, ILogger log, bool lockInput, PresentOptions options,
        IScreenCapturer? capturer = null, string? relaySource = null)
    {
        _server = server;
        _log = log;
        _lockInput = lockInput;
        Options = options;
        _capturer = capturer ?? new GdiScreenCapturer();
        RelaySource = relaySource;
        _fanout = new FrameFanout((machine, payload, ct) => _server.SendSerializedAsync(machine, payload, ct));
        _fanout.ViewerDropped += m => _log.LogInformation("{Machine}: rời buổi chiếu (mất kết nối).", m);
    }

    /// <summary>Máy HS đang được chiếu cho cả lớp; null = chiếu màn hình GV.</summary>
    public string? RelaySource { get; }
    public PresentOptions Options { get; }

    public int ViewerCount => _fanout.Count + (_video?.ViewerCount ?? 0);

    /// <summary>Số máy nhận H.264 và trong đó bao nhiêu máy phải nhận qua TLS (không tới được multicast).</summary>
    public (int Video, int Unicast) VideoViewers => _video is null ? (0, 0) : (_video.ViewerCount, _video.UnicastCount);

    /// <summary>Số liệu để hiện trên giao diện: khung/giây gửi đi và Mbps (đo trong khoảng giữa hai lần gọi).</summary>
    public (double Fps, double Mbps) SampleStats()
    {
        var now = DateTime.UtcNow;
        long bytes = _fanout.BytesSent + (_video?.BytesSent ?? 0), frames = RelaySource is null ? 0 : Interlocked.Read(ref _relayFrames);
        double seconds = (now - _statsAt).TotalSeconds;
        double mbps = seconds > 0 ? Math.Max(0, bytes - _statsBytes) * 8 / seconds / 1e6 : 0;
        double fps = RelaySource is null ? (_video is { ViewerCount: > 0 } v ? v.SentFps : _streamer?.SentFps ?? 0) : seconds > 0 ? (frames - _statsFrames) / seconds : 0;
        (_statsAt, _statsBytes, _statsFrames) = (now, bytes, frames);
        return (fps, mbps);
    }
    private DateTime _statsAt = DateTime.UtcNow;
    private long _statsBytes, _statsFrames;

    public async Task StartAsync(IEnumerable<string> machines)
    {
        _cts = new CancellationTokenSource();
        var preset = Options.Preset;
        if (RelaySource is null && Options.UseH264 && VideoPresentation.EncoderAvailable())
        {
            string? d = Options.Display;
            _video = new VideoPresentation(_server, _capturer, VideoSettings.From(preset), _lockInput, Options.Multicast, _log,
                () => TeacherRegion(d), multicastTtl: Options.MulticastTtl);
            var video = _video;
            video.Stopped += () => _ = Task.Run(() => FallBackToJpegAsync(video));
            _video.Start();
        }
        await AddViewersAsync(machines);
        if (RelaySource is not null)
        {
            _log.LogInformation("Bắt đầu chiếu màn hình {Source} tới {Count} máy (mức {Preset}).", RelaySource, ViewerCount, preset.Name);
            return;
        }
        if (_video is not null)
            _log.LogInformation("Chiếu màn hình GV bằng H.264 tới {Video} máy ({Mode}), JPEG tới {Jpeg} máy cũ.",
                _video.ViewerCount, Options.Multicast is { } g ? $"multicast {g}" : "qua TLS", _fanout.Count);
    }

    /// <summary>Bộ nén H.264 hỏng giữa buổi chiếu: chuyển các máy đang xem sang JPEG thay vì để đứng hình.</summary>
    private async Task FallBackToJpegAsync(VideoPresentation video)
    {
        try
        {
            if (Interlocked.CompareExchange(ref _video, null, video) != video) return; // đã dừng chiếu
            var viewers = video.Viewers;
            await video.DisposeAsync();
            if (_cts is not { IsCancellationRequested: false }) return;
            _log.LogWarning("Chuyển {Count} máy sang chiếu bằng JPEG.", viewers.Count);
            await AddViewersAsync(viewers);
        }
        catch (Exception ex) { _log.LogError(ex, "Không chuyển được sang chiếu bằng JPEG."); }
    }

    /// <summary>Luồng JPEG cho máy chưa hỗ trợ H.264 (hoặc khi tắt H.264): chỉ chạy khi có máy cần.</summary>
    private void StartJpegLoop()
    {
        if (_jpegStarted || _cts is null || RelaySource is not null) return;
        _jpegStarted = true;
        var preset = Options.Preset;
        string? display = Options.Display;
        _streamer = new ThumbnailStreamer(_capturer, SendFrameAsync, _log)
        {
            QualityRange = (preset.MinJpeg, preset.MaxJpeg),
            Region = () => TeacherRegion(display),
            PaceAfterSend = jpegBytes => Bandwidth.MinInterval(Bandwidth.WireBytes(jpegBytes), ViewerCount, Options.BudgetBps),
        };
        var token = _cts.Token;
        _loop = Task.Run(async () =>
        {
            try { await _streamer.RunAsync(preset.MaxWidth, TimeSpan.FromMilliseconds(preset.IntervalMs), _stream, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _log.LogError(ex, "Luồng chiếu màn hình lỗi."); }
        }, CancellationToken.None);
        var chosen = Displays.Resolve(Displays.Enumerate(), display);
        _log.LogInformation("Bắt đầu chiếu màn hình GV ({Display}) tới {Count} máy, mức {Preset}: tối đa {Width}px, {Fps:0} khung/s, giới hạn {Budget}{Lock}.",
            chosen is null ? "toàn màn hình" : $"{chosen.Width}×{chosen.Height}", ViewerCount, preset.Name, preset.MaxWidth, preset.Fps,
            Bandwidth.FormatBps(Options.BudgetBps), _lockInput ? ", khóa chuột/phím HS" : "");
    }

    /// <summary>Vùng màn hình GV cần chụp; máy chỉ một màn hình thì chụp cả màn hình ảo như trước.</summary>
    private static ScreenRect? TeacherRegion(string? display)
    {
        var list = Displays.Enumerate();
        return list.Count <= 1 ? null : Displays.Resolve(list, string.IsNullOrEmpty(display) ? Displays.Primary : display)?.Bounds;
    }

    /// <summary>Thêm máy (vd. máy vừa kết nối giữa chừng) vào buổi chiếu.</summary>
    public async Task AddViewersAsync(IEnumerable<string> machines)
    {
        var targets = machines.Where(m => !_fanout.Contains(m) && _video?.Contains(m) != true &&
                                          !string.Equals(m, RelaySource, StringComparison.OrdinalIgnoreCase)).ToList();
        if (targets.Count == 0) return;
        if (_video is { } video)
        {
            var capable = _server.Students.Where(s => s.Supports(AgentCaps.H264)).Select(s => s.MachineName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var videoTargets = targets.Where(capable.Contains).ToList();
            if (videoTargets.Count > 0) await video.AddViewersAsync(videoTargets);
            targets = targets.Except(videoTargets, StringComparer.OrdinalIgnoreCase).ToList();
            if (targets.Count == 0) return;
        }
        if (RelaySource is null) StartJpegLoop();
        var results = await _server.SendCommandToManyAsync(targets, CommandTypes.PresentStart,
            CommandArgs.ToElement(new PresentArgs(_stream, _lockInput)));
        foreach (var (machine, result) in results)
        {
            if (result.Ok) _fanout.Add(machine); // máy mới nhận ngay khung gần nhất
            else _log.LogWarning("{Machine}: không nhận chiếu màn hình: {Error}", machine, result.Error);
        }
    }

    /// <summary>
    /// Chế độ chuyển tiếp: gửi khung của máy nguồn tới cả lớp. Khung tới nhanh hơn ngân sách băng thông thì giữ khung
    /// mới nhất và gửi khi tới lượt (khung cuối luôn tới nơi, hình tĩnh không bị kẹt ở khung cũ).
    /// </summary>
    public void PushFrame(ThumbnailMessage frame)
    {
        if (RelaySource is null || _cts is null || _cts.IsCancellationRequested || frame.Jpeg is null) return;
        byte[] payload = FramedConnection.Serialize(frame with { Stream = _stream });
        TimeSpan delay;
        lock (_relayLock)
        {
            var now = DateTime.UtcNow;
            if (now >= _relayNextAllowed && !_relayTimerArmed)
            {
                PublishRelayLocked(payload, now);
                return;
            }
            _relayHeld = payload;
            if (_relayTimerArmed) return;
            _relayTimerArmed = true;
            delay = _relayNextAllowed - now;
        }
        var token = _cts.Token;
        _ = Task.Run(async () =>
        {
            try { if (delay > TimeSpan.Zero) await Task.Delay(delay, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            lock (_relayLock)
            {
                _relayTimerArmed = false;
                if (_relayHeld is { } held) { _relayHeld = null; PublishRelayLocked(held, DateTime.UtcNow); }
            }
        }, CancellationToken.None);
    }

    private void PublishRelayLocked(byte[] payload, DateTime now)
    {
        Interlocked.Increment(ref _relayFrames);
        _relayNextAllowed = now + Bandwidth.MinInterval(payload.Length, ViewerCount, Options.BudgetBps);
        _ = _fanout.PublishAsync(payload); // không chờ: máy chậm tự bỏ khung giữa
    }

    public void RemoveViewer(string machine)
    {
        _fanout.Remove(machine);
        _video?.RemoveViewer(machine);
    }

    private Task SendFrameAsync(ThumbnailMessage frame, CancellationToken ct) =>
        _fanout.Count == 0 ? Task.CompletedTask : _fanout.PublishAsync(FramedConnection.Serialize(frame), ct);

    public async ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        if (_loop is not null) { try { await _loop; } catch { } }
        if (Interlocked.Exchange(ref _video, null) is { } video) await video.DisposeAsync();
        var viewers = _fanout.Viewers;
        _fanout.Dispose();
        if (viewers.Count > 0) await _server.SendCommandToManyAsync(viewers, CommandTypes.PresentStop);
        _log.LogInformation("Dừng chiếu màn hình {Source} ({Count} máy, đã gửi {MB:0} MB, {Skipped} lần máy chậm bỏ khung).",
            RelaySource ?? "GV", viewers.Count, _fanout.BytesSent / 1e6, _fanout.FramesSkipped);
        _cts?.Dispose();
    }
}
