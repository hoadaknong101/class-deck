using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using QLPM.Core.Agent;
using QLPM.Core.Media;
using QLPM.Core.Net;
using QLPM.Core.Protocol;
using QLPM.Core.Security;

namespace QLPM.Core.Teacher;

/// <summary>
/// Chiếu màn hình GV bằng H.264: nén MỘT lần, gửi MỘT lần qua multicast (mã hóa AES-GCM, khóa mới mỗi buổi) cho cả lớp,
/// nên băng thông không nhân theo số máy. Máy nào không nhận được multicast (switch chặn, khác VLAN, tường lửa) tự xin
/// và được chuyển sang nhận cùng khung đó qua kết nối TLS (unicast). Multicast tắt thì mọi máy nhận unicast.
/// </summary>
public sealed class VideoPresentation : IAsyncDisposable
{
    private readonly TeacherServer _server;
    private readonly ILogger _log;
    private readonly bool _lockInput;
    private readonly IPEndPoint? _group;
    private readonly MulticastKey? _key;
    private readonly MulticastVideoSender? _sender;
    private readonly FrameFanout _unicast;
    private readonly VideoStreamer _streamer;
    private readonly HashSet<string> _viewers = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;

    public VideoPresentation(TeacherServer server, IScreenCapturer capturer, VideoSettings settings, bool lockInput, IPEndPoint? multicastGroup,
        ILogger log, Func<ScreenRect?>? region = null, IPAddress? multicastInterface = null, int multicastTtl = 1,
        Func<int, int, VideoSettings, H264Encoder?>? encoderFactory = null)
    {
        _server = server;
        _log = log;
        _lockInput = lockInput;
        Stream = StreamIds.New();
        _group = multicastGroup;
        if (multicastGroup is not null)
        {
            _key = MulticastKey.New(Stream);
            _sender = new MulticastVideoSender(multicastGroup, _key, multicastInterface, multicastTtl);
        }
        _unicast = new FrameFanout((machine, payload, ct) => _server.SendSerializedAsync(machine, payload, ct));
        _unicast.ViewerDropped += m => { lock (_viewers) _viewers.Remove(m); };
        _streamer = new VideoStreamer(capturer, settings, PublishAsync, log, encoderFactory) { Region = region };
        _server.PresentFeedback += OnFeedback;
    }

    public string Stream { get; }
    /// <summary>Test: giả lập mạng chặn multicast.</summary>
    internal bool DropMulticastForTest { get; set; }
    public int ViewerCount { get { lock (_viewers) return _viewers.Count; } }
    public int UnicastCount => _unicast.Count;
    public IReadOnlyList<string> Viewers { get { lock (_viewers) return [.. _viewers]; } }
    public long BytesSent => (_sender?.BytesSent ?? 0) + _unicast.BytesSent;
    public double SentFps => _streamer.SentFps;
    public long FramesSent => _streamer.FramesSent;
    public bool EncoderUnavailable => _streamer.EncoderUnavailable;
    public bool Contains(string machine) { lock (_viewers) return _viewers.Contains(machine); }

    /// <summary>Có bộ nén H.264 trên máy này không (Windows N thiếu Media Feature Pack thì không).</summary>
    public static bool EncoderAvailable()
    {
        try { using var e = H264Encoder.TryCreate(64, 64, 10, 500_000, 30); return e is not null; }
        catch (Exception) { return false; }
    }

    public void Start() => _loop = Task.Run(async () =>
    {
        try { await _streamer.RunAsync(_cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _log.LogError(ex, "Luồng chiếu H.264 lỗi."); }
        if (!_cts.IsCancellationRequested) Stopped?.Invoke();
    }, CancellationToken.None);

    /// <summary>Luồng H.264 tự dừng giữa buổi chiếu (bộ nén hỏng): bên gọi chuyển các máy sang JPEG. Gọi từ luồng nền.</summary>
    public event Action? Stopped;

    /// <summary>Gửi present.start (codec h264 + khóa multicast) tới các máy. Trả máy đã nhận.</summary>
    public async Task<IReadOnlyList<string>> AddViewersAsync(IEnumerable<string> machines)
    {
        var targets = machines.Where(m => !Contains(m)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (targets.Count == 0) return [];
        var args = new PresentArgs(Stream, _lockInput, AgentCaps.H264, _group is null ? null : MulticastArgs.From(_group, _key!));
        var results = await _server.SendCommandToManyAsync(targets, CommandTypes.PresentStart, CommandArgs.ToElement(args)).ConfigureAwait(false);
        var accepted = new List<string>();
        foreach (var (machine, result) in results)
        {
            if (!result.Ok) { _log.LogWarning("{Machine}: không nhận chiếu màn hình: {Error}", machine, result.Error); continue; }
            lock (_viewers) _viewers.Add(machine);
            if (_group is null) _unicast.Add(machine);
            accepted.Add(machine);
        }
        if (accepted.Count > 0) _streamer.RequestKeyFrame(); // máy mới cần khung khóa để bắt đầu
        return accepted;
    }

    public void RemoveViewer(string machine)
    {
        lock (_viewers) _viewers.Remove(machine);
        _unicast.Remove(machine);
    }

    private void OnFeedback(string machine, PresentFeedbackMessage fb)
    {
        if (fb.Stream != Stream || !Contains(machine)) return;
        if (fb.Unicast && !_unicast.Contains(machine))
        {
            _log.LogInformation("{Machine}: không nhận được multicast, chuyển sang gửi qua kết nối TLS.", machine);
            _unicast.Add(machine);
        }
        if (fb.KeyRequest || fb.Unicast) _streamer.RequestKeyFrame();
    }

    private async Task PublishAsync(EncodedFrame frame, CancellationToken ct)
    {
        if (_sender is not null && !DropMulticastForTest)
        {
            try { await _sender.SendAsync(frame, ct).ConfigureAwait(false); }
            catch (System.Net.Sockets.SocketException ex) { _log.LogDebug("Gửi multicast lỗi: {Message}", ex.Message); }
        }
        if (_unicast.Count > 0)
        {
            var message = new VideoFrameMessage(Stream, frame.Sequence, frame.KeyFrame, frame.Width, frame.Height, Convert.ToBase64String(frame.Data));
            _ = _unicast.PublishAsync(FramedConnection.Serialize(message), ct); // máy chậm tự bỏ khung rồi xin khung khóa
        }
    }

    public async ValueTask DisposeAsync()
    {
        _server.PresentFeedback -= OnFeedback;
        _cts.Cancel();
        if (_loop is not null) { try { await _loop.ConfigureAwait(false); } catch { } }
        var viewers = Viewers;
        _unicast.Dispose();
        _sender?.Dispose();
        if (viewers.Count > 0) await _server.SendCommandToManyAsync(viewers, CommandTypes.PresentStop).ConfigureAwait(false);
        _log.LogInformation("Dừng chiếu H.264 ({Count} máy, {Unicast} máy nhận qua TLS, đã gửi {MB:0.0} MB, {Frames} khung).",
            viewers.Count, _unicast.Count, BytesSent / 1e6, FramesSent);
        _cts.Dispose();
    }
}
