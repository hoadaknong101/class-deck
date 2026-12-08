using System.Text;
using System.Text.Json;
using QLPM.Core.Protocol;

namespace QLPM.Core.Agent;

/// <summary>Một lần GV quan sát/điều khiển máy này. <see cref="End"/> null = đang diễn ra.</summary>
public sealed record MonitoringEntry(string Kind, DateTimeOffset Start, DateTimeOffset? End = null)
{
    public const string Watch = "watch", View = "view", Control = "control", Projected = "projected";

    public string Describe() => Kind switch
    {
        Watch => "GV xem màn hình (ảnh thu nhỏ)",
        View => "GV xem chi tiết màn hình",
        Control => "GV điều khiển chuột/bàn phím",
        Projected => "Màn hình được chiếu cho cả lớp",
        _ => Kind,
    };
}

/// <summary>
/// Nhật ký minh bạch phía học sinh: mọi lần GV xem hay điều khiển máy, có giờ bắt đầu/kết thúc. HS mở cửa sổ QLPM
/// là thấy, kể cả khi đã lỡ không để ý dải chỉ báo. Ghi thêm ra %LocalAppData%\QLPM\monitoring.jsonl.
/// </summary>
public sealed class MonitoringJournal
{
    private const int Keep = 200;
    private readonly object _lock = new();
    private readonly List<MonitoringEntry> _entries = [];
    private readonly Dictionary<string, int> _open = [];
    private readonly string? _path;
    private readonly TimeProvider _time;

    public MonitoringJournal(string? path, TimeProvider? time = null)
    {
        _path = path;
        _time = time ?? TimeProvider.System;
    }

    public event Action? Changed;

    public IReadOnlyList<MonitoringEntry> Entries { get { lock (_lock) return [.. _entries]; } }

    /// <summary>Bật/tắt một loại quan sát. Gọi lặp với cùng trạng thái thì không ghi thêm.</summary>
    public void Set(string kind, bool active)
    {
        lock (_lock)
        {
            var now = _time.GetUtcNow();
            if (active)
            {
                if (_open.ContainsKey(kind)) return;
                _entries.Add(new MonitoringEntry(kind, now));
                _open[kind] = _entries.Count - 1;
            }
            else
            {
                if (!_open.Remove(kind, out int i)) return;
                _entries[i] = _entries[i] with { End = now };
                Append(_entries[i]);
            }
            if (_entries.Count > Keep)
            {
                int drop = _entries.Count - Keep;
                _entries.RemoveRange(0, drop);
                foreach (var k in _open.Keys.ToList()) _open[k] -= drop;
            }
        }
        Changed?.Invoke();
    }

    private void Append(MonitoringEntry e)
    {
        if (_path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            File.AppendAllText(_path, JsonSerializer.Serialize(e, QlpmJson.Options) + "\n", Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
