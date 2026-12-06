using Microsoft.Extensions.Logging;
using QLPM.Core.Protocol;

namespace QLPM.Core.Agent;

/// <summary>Chất lượng JPEG thích ứng: gửi chậm so với chu kỳ thì giảm, gửi nhanh thì tăng dần.</summary>
public static class AdaptiveQuality
{
    public const int Min = 25, Max = 80, Start = 60;

    public static int Next(int current, TimeSpan sendTime, TimeSpan interval)
    {
        if (sendTime > interval / 2) return Math.Max(Min, current - 10);
        if (sendTime > interval / 4) return Math.Max(Min, current - 5);
        if (sendTime < interval / 10) return Math.Min(Max, current + 5);
        return current;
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

    private volatile bool _forceNext;

    /// <summary>Gửi khung kế tiếp kể cả khi màn hình không đổi (có người xem mới vào giữa chừng).</summary>
    public void ForceRefresh() => _forceNext = true;

    public Task RunAsync(ThumbnailSettings settings, CancellationToken ct)
    {
        settings = settings.Clamp();
        return RunAsync(settings.MaxWidth, TimeSpan.FromMilliseconds(settings.IntervalMs), null, ct);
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
            using (var frame = await Task.Run(() => _capturer.Capture(maxWidth), ct).ConfigureAwait(false))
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
                    int next = AdaptiveQuality.Next(Quality, sendTime, interval);
                    if (next != Quality) _log.LogDebug("Thumbnail: chất lượng {Old}→{New} (gửi {Ms} ms, {Kb} KB)", Quality, next, (int)sendTime.TotalMilliseconds, jpeg.Length / 1024);
                    Quality = next;
                    lastHash = frame.ContentHash;
                    lastSent = started;
                    lastUnavailable = false;
                }
            }

            var wait = interval - (_time.GetUtcNow() - started);
            if (wait > TimeSpan.Zero) await Task.Delay(wait, _time, ct).ConfigureAwait(false);
        }
    }
}
