using System.Text.Json;
using QLPM.Core.Net;
using QLPM.Core.Protocol;

namespace QLPM.Core.Teacher;

/// <param name="Approved">GV đã duyệt máy vào phòng. Máy lạ lần đầu kết nối ở trạng thái chờ duyệt; file cũ (không có trường này) coi là đã duyệt.</param>
public sealed record RosterEntry(string MachineName, IReadOnlyList<string> MacAddresses, string LastAddress, DateTimeOffset LastSeen, bool Approved = true);

/// <summary>
/// Danh sách máy từng kết nối vào phòng (tên, MAC, IP cuối). Dùng để hiện cả máy đang tắt và bật bằng WOL.
/// Lưu ở %LocalAppData%\QLPM\rooms\{phòng}.json.
/// </summary>
public sealed class MachineRoster
{
    private readonly string _path;
    private readonly object _lock = new();
    private readonly Dictionary<string, RosterEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public MachineRoster(string path)
    {
        _path = path;
        try
        {
            if (File.Exists(path))
                foreach (var e in JsonSerializer.Deserialize<List<RosterEntry>>(File.ReadAllText(path), QlpmJson.Options) ?? [])
                    if (!string.IsNullOrWhiteSpace(e.MachineName)) _entries[e.MachineName] = e;
        }
        catch (JsonException)
        {
            // file hỏng: bắt đầu lại danh sách trống
        }
    }

    public static string PathForRoom(string roomId) => Path.Combine(QlpmPaths.UserDataDir, "rooms", roomId + ".json");

    public IReadOnlyList<RosterEntry> Entries
    {
        get { lock (_lock) return _entries.Values.OrderBy(e => e.MachineName, StringComparer.OrdinalIgnoreCase).ToList(); }
    }

    public RosterEntry? Find(string machineName)
    {
        lock (_lock) return _entries.GetValueOrDefault(machineName);
    }

    /// <summary>
    /// Cập nhật từ một máy vừa kết nối. Ghi file nếu có gì đổi. Máy chưa có trong danh sách vào ở trạng thái
    /// chờ duyệt, trừ khi <paramref name="autoApprove"/> (danh sách phòng đang trống: lần đầu dựng phòng).
    /// </summary>
    public RosterEntry Observe(StudentInfo info, bool autoApprove = false)
    {
        lock (_lock)
        {
            var macs = (info.MacAddresses ?? []).Where(m => WakeOnLan.TryParseMac(m, out _)).ToList();
            bool approved = autoApprove;
            if (_entries.TryGetValue(info.MachineName, out var old))
            {
                approved = old.Approved;
                if (macs.Count == 0) macs = [.. old.MacAddresses];
                if (old.LastAddress == info.RemoteAddress && old.MacAddresses.SequenceEqual(macs) &&
                    info.LastSeen - old.LastSeen < TimeSpan.FromHours(1))
                    return old;
            }
            var entry = new RosterEntry(info.MachineName, macs, info.RemoteAddress, info.LastSeen, approved);
            _entries[info.MachineName] = entry;
            Save();
            return entry;
        }
    }

    /// <summary>GV duyệt máy vào phòng.</summary>
    public RosterEntry? Approve(string machineName)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(machineName, out var old)) return null;
            if (old.Approved) return old;
            var entry = old with { Approved = true };
            _entries[machineName] = entry;
            Save();
            return entry;
        }
    }

    public bool Remove(string machineName)
    {
        lock (_lock)
        {
            if (!_entries.Remove(machineName)) return false;
            Save();
            return true;
        }
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        File.WriteAllText(_path, JsonSerializer.Serialize(_entries.Values.ToList(), QlpmJson.Pretty));
    }
}
