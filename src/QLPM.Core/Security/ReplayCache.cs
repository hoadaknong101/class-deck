using System.Collections.Concurrent;

namespace QLPM.Core.Security;

/// <summary>Nhớ Id lệnh đã thực thi tới khi lệnh hết hạn. Đầy thì từ chối (fail-closed).</summary>
public sealed class ReplayCache
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _seen = new(StringComparer.Ordinal);
    private readonly int _capacity;

    public ReplayCache(int capacity = 10_000) => _capacity = capacity;

    public int Count => _seen.Count;

    public bool TryRegister(string id, DateTimeOffset keepUntil, DateTimeOffset now)
    {
        if (_seen.Count >= _capacity / 2) Purge(now);
        if (_seen.Count >= _capacity) return false;
        return _seen.TryAdd(id, keepUntil);
    }

    private void Purge(DateTimeOffset now)
    {
        foreach (var (key, until) in _seen)
            if (until < now) _seen.TryRemove(key, out _);
    }
}
