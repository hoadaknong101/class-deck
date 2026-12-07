namespace QLPM.Core.Teacher;

/// <summary>
/// Gửi khung hình chiếu (đã mã hóa sẵn) tới nhiều máy, mỗi máy một hàng đợi một chỗ:
/// <list type="bullet">
/// <item>Máy đang bận nhận khung trước thì chỉ giữ khung MỚI NHẤT (bỏ khung giữa), nên một máy chậm không làm chậm cả lớp
/// và không dồn ứ bộ nhớ.</item>
/// <item><see cref="PublishAsync"/> xong khi đủ <c>quorum</c> (mặc định 80%) số máy đã nhận khung này hoặc khung mới hơn:
/// bộ chụp dựa vào đó để tự hãm khi mạng nghẽn thật, nhưng không chờ vài máy chậm.</item>
/// <item>Máy mới vào giữa chừng nhận ngay khung gần nhất.</item>
/// </list>
/// </summary>
public sealed class FrameFanout : IDisposable
{
    private readonly Func<string, byte[], CancellationToken, Task<bool>> _send;
    private readonly double _quorum;
    private readonly object _lock = new();
    private readonly Dictionary<string, Viewer> _viewers = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Delivery> _outstanding = [];
    private readonly CancellationTokenSource _cts = new();
    private long _generation;
    private Frame? _last;
    private long _bytesSent, _framesSkipped, _framesDelivered;

    /// <param name="send">Gửi một khung tới một máy; false (hoặc ném lỗi) = máy rớt, bị bỏ khỏi danh sách.</param>
    public FrameFanout(Func<string, byte[], CancellationToken, Task<bool>> send, double quorum = 0.8)
    {
        _send = send;
        _quorum = Math.Clamp(quorum, 0.1, 1.0);
    }

    private sealed record Frame(long Generation, byte[] Payload);

    private sealed class Viewer
    {
        public long Delivered;
        public Frame? Pending;
        public bool Busy, Removed;
    }

    private sealed class Delivery(long generation, int needed)
    {
        public long Generation { get; } = generation;
        public int Needed = needed;
        public int Done;
        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>Máy bị bỏ vì gửi lỗi (rớt mạng). Gọi ngoài khóa.</summary>
    public event Action<string>? ViewerDropped;

    public int Count { get { lock (_lock) return _viewers.Count; } }
    public IReadOnlyList<string> Viewers { get { lock (_lock) return _viewers.Keys.ToList(); } }
    public bool Contains(string viewer) { lock (_lock) return _viewers.ContainsKey(viewer); }

    /// <summary>Tổng byte đã gửi (mọi máy cộng lại).</summary>
    public long BytesSent => Interlocked.Read(ref _bytesSent);
    /// <summary>Số lần một máy bỏ qua khung vì còn bận nhận khung trước.</summary>
    public long FramesSkipped => Interlocked.Read(ref _framesSkipped);
    /// <summary>Số khung đã tới máy (mọi máy cộng lại).</summary>
    public long FramesDelivered => Interlocked.Read(ref _framesDelivered);

    public void Add(string viewer)
    {
        lock (_lock)
        {
            if (_cts.IsCancellationRequested || _viewers.ContainsKey(viewer)) return;
            // Không tính vào các khung đã phát trước khi vào (những khung đó không chờ máy này).
            var v = new Viewer { Delivered = _generation, Pending = _last };
            _viewers[viewer] = v;
            if (v.Pending is not null) StartPump(viewer, v);
        }
    }

    public void Remove(string viewer)
    {
        lock (_lock) RemoveLocked(viewer);
    }

    private void RemoveLocked(string viewer)
    {
        if (!_viewers.Remove(viewer, out var v)) return;
        v.Removed = true;
        v.Pending = null;
        foreach (var d in _outstanding)
            if (d.Generation > v.Delivered) d.Needed--; // không còn chờ máy này
        CompleteReadyLocked();
    }

    /// <summary>Phát một khung. Task xong khi đủ quorum máy đã nhận (hoặc không còn máy nào / đã dừng).</summary>
    public Task PublishAsync(byte[] payload, CancellationToken ct = default)
    {
        Delivery d;
        lock (_lock)
        {
            if (_cts.IsCancellationRequested) return Task.CompletedTask;
            var frame = new Frame(++_generation, payload);
            _last = frame;
            if (_viewers.Count == 0) return Task.CompletedTask;
            d = new Delivery(frame.Generation, Math.Max(1, (int)Math.Ceiling(_viewers.Count * _quorum)));
            _outstanding.Add(d);
            // Không để danh sách chờ phình ra nếu người gọi không đợi (chế độ chuyển tiếp).
            while (_outstanding.Count > 16) { _outstanding[0].Completion.TrySetResult(); _outstanding.RemoveAt(0); }
            foreach (var (id, v) in _viewers)
            {
                if (v.Pending is not null) Interlocked.Increment(ref _framesSkipped);
                v.Pending = frame;
                if (!v.Busy) StartPump(id, v);
            }
        }
        return d.Completion.Task.WaitAsync(ct);
    }

    private void StartPump(string id, Viewer v)
    {
        v.Busy = true;
        _ = Task.Run(() => PumpAsync(id, v));
    }

    private async Task PumpAsync(string id, Viewer v)
    {
        while (true)
        {
            Frame frame;
            lock (_lock)
            {
                if (v.Removed || v.Pending is null || _cts.IsCancellationRequested) { v.Busy = false; return; }
                frame = v.Pending;
                v.Pending = null;
            }

            bool ok;
            try { ok = await _send(id, frame.Payload, _cts.Token).ConfigureAwait(false); }
            catch (Exception) { ok = false; }

            bool dropped = false;
            lock (_lock)
            {
                if (ok)
                {
                    Interlocked.Add(ref _bytesSent, frame.Payload.Length);
                    Interlocked.Increment(ref _framesDelivered);
                    long previous = v.Delivered;
                    if (frame.Generation > previous)
                    {
                        v.Delivered = frame.Generation;
                        foreach (var d in _outstanding)
                            if (d.Generation > previous && d.Generation <= frame.Generation) d.Done++;
                        CompleteReadyLocked();
                    }
                }
                else if (!v.Removed && !_cts.IsCancellationRequested)
                {
                    RemoveLocked(id);
                    dropped = true;
                }
            }
            if (dropped)
            {
                ViewerDropped?.Invoke(id);
                return; // RemoveLocked đã đặt Removed; Busy không còn ý nghĩa
            }
        }
    }

    private void CompleteReadyLocked()
    {
        for (int i = _outstanding.Count - 1; i >= 0; i--)
        {
            var d = _outstanding[i];
            if (d.Done >= d.Needed)
            {
                d.Completion.TrySetResult();
                _outstanding.RemoveAt(i);
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_cts.IsCancellationRequested) return;
            _cts.Cancel();
            foreach (var d in _outstanding) d.Completion.TrySetResult();
            _outstanding.Clear();
            _viewers.Clear();
        }
    }
}
