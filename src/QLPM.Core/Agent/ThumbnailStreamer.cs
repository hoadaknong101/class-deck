using Microsoft.Extensions.Logging;
using QLPM.Core.Protocol;

namespace QLPM.Core.Agent;

/// <summary>Chất lượng JPEG thích ứng: gửi chậm so với chu kỳ thì giảm, gửi nhanh thì tăng dần.</summary>
public static class AdaptiveQuality
{
    public const int Min = 25, Max = 80, Start = 60;

    public static int Next(int current, TimeSpan sendTime, TimeSpan interval) => Next(current, sendTime, interval, Min, Max);

    /// <summary>Như trên, trong khoảng [<paramref name="min"/>, <paramref name="max"/>] của mức chất lượng đang chọn.</summary>
    public static int Next(int current, TimeSpan sendTime, TimeSpan interval, int min, int max)
    {
        int next = current;
        if (sendTime > interval / 2) next = current - 10;
        else if (sendTime > interval / 4) next = current - 5;
        else if (sendTime < interval / 10) next = current + 5;
        return Math.Clamp(next, min, Math.Max(min, max));
    }
}

/// <summary>
/// Vòng chụp → (bỏ qua nếu không đổi) → nén → gửi. Chỉ chụp khung tiếp khi khung trước đã gửi xong
/// (tự điều tiết theo băng thông). Khung không đổi vẫn gửi lại mỗi <see cref="RefreshEvery"/> để GV biết máy còn sống.
/// </summary>
public sealed class ThumbnailStreamer
{
    public static readonly TimeSpan RefreshEvery = TimeSpan.FromSeconds(10);

    private readonly IScreenCapturer _capturer;
    private readonly Func<ThumbnailMessage, CancellationToken, Task> _send;
    private readonly ILogger _log;
    private readonly TimeProvider _time;

    public ThumbnailStreamer(IScreenCapturer capturer, Func<ThumbnailMessage, CancellationToken, Task> send, ILogger log, TimeProvider? time = null)
    {
        _capturer = capturer;
        _send = send;
        _log = log;
        _time = time ?? TimeProvider.System;
    }

    public int Quality { get; private set; } = AdaptiveQuality.Start;

    /// <summary>Khoảng chất lượng JPEG cho bộ nén thích ứng (theo mức chất lượng GV chọn). Mặc định 25–80.</summary>
    public (int Min, int Max) QualityRange
    {
        get => _range;
        init
        {
            int min = Math.Clamp(value.Min, 10, 95), max = Math.Clamp(value.Max, min, 95);
            _range = (min, max);
            Quality = Math.Clamp((min + max) / 2 + 5, min, max);
        }
    }
    private readonly (int Min, int Max) _range = (AdaptiveQuality.Min, AdaptiveQuality.Max);

    /// <summary>Vùng chụp, hỏi lại mỗi khung (màn hình có thể đổi độ phân giải/rút ra). Null = toàn màn hình ảo.</summary>
    public Func<ScreenRect?>? Region { get; init; }

    /// <summary>
    /// Sau khi gửi xong một khung (tham số: số byte JPEG), trả khoảng tối thiểu tới lần chụp kế tiếp.
    /// Dùng để giữ băng thông chiếu cả lớp dưới ngân sách mà không phải hạ chất lượng ảnh.
    /// </summary>
    public Func<int, TimeSpan>? PaceAfterSend { get; init; }

    /// <summary>Khung/giây thực gửi (trung bình trượt), để hiện trên giao diện.</summary>
    public double SentFps => _time.GetUtcNow() - _lastFrameAt > TimeSpan.FromSeconds(3) ? 0 : _sentFps;
    private double _sentFps;
    private DateTimeOffset _lastFrameAt;

    private volatile bool _forceNext;

    /// <summary>Gửi khung kế tiếp kể cả khi màn hình không đổi (có người xem mới vào giữa chừng).</summary>
    public void ForceRefresh() => _forceNext = true;

    public Task RunAsync(ThumbnailSettings settings, CancellationToken ct)
    {
        settings = settings.Clamp();
        return RunAsync(settings.MaxWidth, TimeSpan.FromMilliseconds(settings.IntervalMs), null, ct);
    }

    private DateTimeOffset _fpsWindowStart;
    private int _fpsFrames;

    private void TrackFps(DateTimeOffset now)
    {
        if (now - _lastFrameAt > TimeSpan.FromSeconds(3)) { _fpsWindowStart = now; _fpsFrames = 0; } // sau lúc đứng hình: đếm lại
        _lastFrameAt = now;
        _fpsFrames++;
        var span = now - _fpsWindowStart;
        if (span >= TimeSpan.FromSeconds(2))
        {
            _sentFps = _fpsFrames / span.TotalSeconds;
            _fpsFrames = 0;
            _fpsWindowStart = now;
        }
    }

    /// <param name="stream">null = ảnh lưới; khác null = khung của phiên điều khiển.</param>
    public async Task RunAsync(int maxWidth, TimeSpan interval, string? stream, CancellationToken ct)
    {
        long seq = 0;
        ulong lastHash = 0;
        bool lastUnavailable = false;
        DateTimeOffset lastSent = DateTimeOffset.MinValue;

        while (!ct.IsCancellationRequested)
        {
            var started = _time.GetUtcNow();
            var pace = interval;
            var region = Region?.Invoke();
            using (var frame = await Task.Run(() => _capturer.Capture(maxWidth, region), ct).ConfigureAwait(false))
            {
                bool stale = started - lastSent >= RefreshEvery || _forceNext;
                _forceNext = false;
                if (frame is null)
                {
                    if (!lastUnavailable || stale)
                    {
                        await _send(new ThumbnailMessage(++seq, 0, 0, 0, null, "locked", stream), ct).ConfigureAwait(false);
                        lastSent = started;
                        lastUnavailable = true;
                    }
                }
                else if (frame.ContentHash != lastHash || lastUnavailable || stale)
                {
                    byte[] jpeg = frame.EncodeJpeg(Quality);
                    var sendStart = _time.GetTimestamp();
                    await _send(new ThumbnailMessage(++seq, frame.Width, frame.Height, Quality, Convert.ToBase64String(jpeg), null, stream), ct).ConfigureAwait(false);
                    var sendTime = _time.GetElapsedTime(sendStart);
                    int next = AdaptiveQuality.Next(Quality, sendTime, interval, _range.Min, _range.Max);
                    if (next != Quality) _log.LogDebug("Thumbnail: chất lượng {Old}→{New} (gửi {Ms} ms, {Kb} KB)", Quality, next, (int)sendTime.TotalMilliseconds, jpeg.Length / 1024);
                    Quality = next;
                    lastHash = frame.ContentHash;
                    lastSent = started;
                    lastUnavailable = false;
                    if (PaceAfterSend?.Invoke(jpeg.Length) is { } minNext && minNext > pace) pace = minNext;
                    TrackFps(started);
                }
            }

            var wait = pace - (_time.GetUtcNow() - started);
            if (wait > TimeSpan.Zero) await Task.Delay(wait, _time, ct).ConfigureAwait(false);
        }
    }
}
