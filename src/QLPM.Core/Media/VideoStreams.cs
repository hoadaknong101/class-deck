using System.Net;
using Microsoft.Extensions.Logging;
using QLPM.Core.Agent;
using QLPM.Core.Protocol;

namespace QLPM.Core.Media;

/// <summary>Thông số nén H.264 theo mức chất lượng chiếu.</summary>
public sealed record VideoSettings(int MaxWidth, int Fps, int BitrateBps)
{
    /// <summary>Lấy từ mức chiếu: rộng và khung/giây như JPEG, bit rate cố định (multicast nên không nhân theo số máy).</summary>
    public static VideoSettings From(StreamPreset preset) => new(preset.MaxWidth, Math.Clamp((int)Math.Round(preset.Fps), 1, 30), preset.Key switch
    {
        StreamPresets.Low => 1_500_000,
        StreamPresets.High => 6_000_000,
        _ => 3_000_000,
    });
}

/// <summary>
/// Chụp màn hình → nén H.264 một lần → giao cho <c>publish</c> (multicast và/hoặc unicast). Màn hình không đổi thì chỉ
/// gửi khung "nhịp tim" (P-frame vài trăm byte) mỗi 0,5 giây để máy HS biết luồng còn sống. Khung khóa mỗi 3 giây
/// và khi có máy xin (giới hạn 1 lần/giây).
/// </summary>
public sealed class VideoStreamer
{
    private readonly IScreenCapturer _capturer;
    private readonly Func<EncodedFrame, CancellationToken, Task> _publish;
    private readonly ILogger _log;
    private readonly Func<int, int, VideoSettings, H264Encoder?> _encoderFactory;
    private readonly VideoSettings _settings;
    private H264Encoder? _encoder;
    private volatile bool _keyRequested = true;
    private DateTime _lastKeyRequestServed = DateTime.MinValue;
    private long _frames;
    private DateTime _fpsWindow = DateTime.UtcNow;
    private long _fpsFrames;

    public VideoStreamer(IScreenCapturer capturer, VideoSettings settings, Func<EncodedFrame, CancellationToken, Task> publish, ILogger log,
        Func<int, int, VideoSettings, H264Encoder?>? encoderFactory = null)
    {
        _capturer = capturer;
        _settings = settings;
        _publish = publish;
        _log = log;
        _encoderFactory = encoderFactory ?? ((w, h, s) => H264Encoder.TryCreate(w, h, s.Fps, s.BitrateBps, keyIntervalFrames: 100_000));
    }

    public Func<ScreenRect?>? Region { get; init; }
    public TimeSpan KeyEvery { get; init; } = TimeSpan.FromSeconds(3);
    public TimeSpan Heartbeat { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Không tạo được bộ nén (Windows thiếu H.264): bên gọi chuyển về JPEG.</summary>
    public bool EncoderUnavailable { get; private set; }
    public long FramesSent => Interlocked.Read(ref _frames);
    public double SentFps { get; private set; }

    /// <summary>Có máy xin khung khóa. Gộp yêu cầu: tối đa một khung khóa mỗi giây.</summary>
    public void RequestKeyFrame() => _keyRequested = true;

    private int _encoderFailures;

    public async Task RunAsync(CancellationToken ct)
    {
        try { await RunCoreAsync(ct).ConfigureAwait(false); }
        finally
        {
            // Dừng chiếu là hủy qua ct: không giải phóng ở đây thì mỗi buổi chiếu giữ lại một phiên nén của card màn hình
            _encoder?.Dispose();
            _encoder = null;
        }
    }

    private async Task RunCoreAsync(CancellationToken ct)
    {
        var interval = TimeSpan.FromSeconds(1.0 / _settings.Fps);
        ulong lastHash = 0;
        var lastSent = DateTime.MinValue;
        var lastKey = DateTime.MinValue;
        while (!ct.IsCancellationRequested)
        {
            var started = DateTime.UtcNow;
            var region = Region?.Invoke();
            using (var frame = await Task.Run(() => _capturer.Capture(_settings.MaxWidth, region), ct).ConfigureAwait(false))
            {
                bool keyDue = started - lastKey >= KeyEvery;
                bool requested = _keyRequested && started - _lastKeyRequestServed >= TimeSpan.FromSeconds(1);
                if (frame is not null && (frame.ContentHash != lastHash || keyDue || requested || started - lastSent >= Heartbeat))
                {
                    var bgra = frame.GetBgra();
                    if (bgra is null) { EncoderUnavailable = true; return; }
                    if (_encoder is null || _encoder.Width != (frame.Width & ~1) || _encoder.Height != (frame.Height & ~1))
                    {
                        _encoder?.Dispose();
                        _encoder = _encoderFactory(frame.Width, frame.Height, _settings);
                        if (_encoder is null)
                        {
                            // Lỗi tạm (vd. vừa đổi độ phân giải): thử lại vài lần trước khi bỏ hẳn.
                            if (++_encoderFailures < 3)
                            {
                                _log.LogWarning("Tạo bộ nén H.264 lỗi (lần {Attempt}), thử lại.", _encoderFailures);
                                await Task.Delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
                                continue;
                            }
                            EncoderUnavailable = true;
                            _log.LogWarning("Máy này không có bộ nén H.264 (Media Foundation); chiếu bằng JPEG.");
                            return;
                        }
                        _encoderFailures = 0;
                        keyDue = true;
                    }
                    bool forceKey = keyDue || requested;
                    if (requested) { _keyRequested = false; _lastKeyRequestServed = started; }
                    var encoded = _encoder.Encode(bgra, frame.Width * 4, forceKey);
                    if (encoded is not null)
                    {
                        if (encoded.KeyFrame) lastKey = started;
                        await _publish(encoded, ct).ConfigureAwait(false);
                        Interlocked.Increment(ref _frames);
                        lastSent = started;
                        lastHash = frame.ContentHash;
                        TrackFps(started);
                    }
                }
            }
            var wait = interval - (DateTime.UtcNow - started);
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct).ConfigureAwait(false);
        }
    }

    private void TrackFps(DateTime now)
    {
        _fpsFrames++;
        var span = now - _fpsWindow;
        if (span >= TimeSpan.FromSeconds(2))
        {
            SentFps = _fpsFrames / span.TotalSeconds;
            _fpsFrames = 0;
            _fpsWindow = now;
        }
    }
}

/// <summary>
/// Máy HS: nhận khung H.264 của buổi chiếu từ multicast và/hoặc unicast (cùng số thứ tự, bản đến sau bị bỏ), giải nén
/// theo đúng thứ tự. Mất khung giữa chừng → xóa trạng thái bộ giải nén, xin khung khóa. Không thấy gói multicast nào
/// sau <see cref="MulticastTimeout"/> → xin GV gửi unicast.
/// </summary>
public sealed class VideoViewer : IDisposable
{
    private readonly string _stream;
    private readonly Func<PresentFeedbackMessage, Task> _feedback;
    private readonly ILogger _log;
    private readonly object _lock = new();
    private readonly H264Decoder? _decoder;
    private readonly CancellationTokenSource _cts = new();
    private MulticastVideoReceiver? _receiver;
    private long _last = -1;
    private long _multicastFrames;
    private bool _unicastRequested;
    private DateTime _lastKeyRequest = DateTime.MinValue;

    public VideoViewer(PresentArgs args, Func<PresentFeedbackMessage, Task> feedback, ILogger log, IPAddress? localInterface = null,
        Func<H264Decoder?>? decoderFactory = null)
    {
        _stream = args.Stream;
        _feedback = feedback;
        _log = log;
        _decoder = (decoderFactory ?? H264Decoder.TryCreate)();
        if (args.Multicast is { } m && System.Net.IPAddress.TryParse(m.Group, out var group))
        {
            try { _receiver = new MulticastVideoReceiver(new IPEndPoint(group, m.Port), m.ToKey(args.Stream), localInterface); }
            catch (System.Net.Sockets.SocketException ex)
            {
                _log.LogWarning("Không vào được nhóm multicast {Group}:{Port}: {Message}", m.Group, m.Port, ex.Message);
            }
        }
    }

    public TimeSpan MulticastTimeout { get; init; } = TimeSpan.FromSeconds(3);
    public event Action<H264Decoder.DecodedFrame>? Picture;
    public long MulticastFrames => Interlocked.Read(ref _multicastFrames);
    public bool UnicastRequested => _unicastRequested;

    public void Start()
    {
        var token = _cts.Token;
        if (_decoder is null) { _log.LogWarning("Máy không có bộ giải nén H.264."); return; }
        if (_receiver is { } r)
            _ = Task.Run(() => r.RunAsync(f => { Interlocked.Increment(ref _multicastFrames); Accept(f); }, token), CancellationToken.None);
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(MulticastTimeout, token).ConfigureAwait(false);
                if (MulticastFrames == 0) await AskUnicastAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
        }, CancellationToken.None);
        RequestKey();
    }

    private async Task AskUnicastAsync()
    {
        if (_unicastRequested) return;
        _unicastRequested = true;
        _log.LogInformation("Không nhận được multicast của buổi chiếu; xin GV gửi qua kết nối TLS.");
        await _feedback(new PresentFeedbackMessage(_stream, KeyRequest: true, Unicast: true, MulticastFrames: MulticastFrames)).ConfigureAwait(false);
    }

    /// <summary>Khung đến qua kết nối TLS (khi multicast không tới).</summary>
    public void OnUnicast(VideoFrameMessage m)
    {
        if (m.Stream != _stream) return;
        byte[] data;
        try { data = Convert.FromBase64String(m.Data ?? ""); }
        catch (FormatException) { return; }
        Accept(new EncodedFrame(data, m.Key, m.Width, m.Height, m.Seq));
    }

    private bool _disposed;

    private void Accept(EncodedFrame f)
    {
        if (_decoder is null) return;
        H264Decoder.DecodedFrame? picture = null;
        lock (_lock)
        {
            if (_disposed) return; // khung tới muộn sau khi dừng chiếu: bộ giải nén đã giải phóng
            if (_last >= 0 && f.Sequence <= _last) return; // trùng (vừa multicast vừa unicast) hoặc đến muộn
            bool gap = _last >= 0 && f.Sequence != _last + 1;
            _last = f.Sequence;
            if (gap && !f.KeyFrame)
            {
                _decoder.Reset();
                RequestKey();
                return;
            }
            try { picture = _decoder.Decode(f.Data); }
            catch (SharpGen.Runtime.SharpGenException ex)
            {
                _log.LogDebug("Giải nén khung {Seq} lỗi: {Message}", f.Sequence, ex.Message);
                _decoder.Reset();
            }
            if (picture is null && !_decoder.HasKeyFrame) RequestKey();
        }
        if (picture is not null) Picture?.Invoke(picture);
    }

    private void RequestKey()
    {
        var now = DateTime.UtcNow;
        if (now - _lastKeyRequest < TimeSpan.FromSeconds(1)) return;
        _lastKeyRequest = now;
        _ = _feedback(new PresentFeedbackMessage(_stream, KeyRequest: true, MulticastFrames: MulticastFrames));
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
        }
        _cts.Cancel();
        _receiver?.Dispose();
        lock (_lock) _decoder?.Dispose();
        _cts.Dispose();
    }
}
