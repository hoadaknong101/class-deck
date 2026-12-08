using System.Text.Json;
using QLPM.Core.Net;
using QLPM.Core.Protocol;
using QLPM.Core.Security;

namespace QLPM.Core.Teacher;

/// <param name="Approved">GV đã duyệt máy vào phòng. Máy lạ lần đầu kết nối ở trạng thái chờ duyệt; file cũ (không có trường này) coi là đã duyệt.</param>
/// <param name="MachineKey">Vân tay khóa máy đã duyệt (pin). Null = chưa pin (máy duyệt trước khi có xác thực máy, hoặc chưa từng xác thực).</param>
public sealed record RosterEntry(string MachineName, IReadOnlyList<string> MacAddresses, string LastAddress, DateTimeOffset LastSeen, bool Approved = true,
    string? MachineKey = null);

/// <summary>Mức tin cậy của một phiên kết nối, tính từ danh sách đã duyệt và kết quả xác thực khóa máy.</summary>
public enum MachineTrust
{
    /// <summary>Đã duyệt và (nếu có pin) đúng khóa: nhận lệnh bình thường.</summary>
    Trusted,
    /// <summary>Máy lạ hoặc chưa được duyệt.</summary>
    NewMachine,
    /// <summary>Tên máy đã duyệt nhưng khóa máy khác (hoặc chữ ký sai): có thể máy giả mạo, hoặc máy đã cài lại.</summary>
    KeyMismatch,
    /// <summary>Không chứng minh được khóa máy (Agent cũ, Helper không chạy) trong khi phòng yêu cầu xác thực.</summary>
    Unverified,
}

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
            bool verified = info.AuthStatus == MachineAuthStatus.Verified && info.MachineKey is not null;
            bool approved = autoApprove;
            string? key = autoApprove && verified ? info.MachineKey : null;
            if (_entries.TryGetValue(info.MachineName, out var old))
            {
                approved = old.Approved;
                key = old.MachineKey;
                // Máy đã duyệt từ trước khi có xác thực máy: pin khóa ở lần xác thực đầu tiên.
                if (old.Approved && old.MachineKey is null && verified) key = info.MachineKey;
                if (macs.Count == 0) macs = [.. old.MacAddresses];
                if (old.LastAddress == info.RemoteAddress && old.MacAddresses.SequenceEqual(macs) && key == old.MachineKey &&
                    info.LastSeen - old.LastSeen < TimeSpan.FromHours(1))
                    return old;
                // Khóa lạ mạo tên máy đã duyệt: không ghi đè IP/MAC của máy thật.
                if (Evaluate(old, info, requireAuth: false) == MachineTrust.KeyMismatch) return old;
            }
            var entry = new RosterEntry(info.MachineName, macs, info.RemoteAddress, info.LastSeen, approved, key);
            _entries[info.MachineName] = entry;
            Save();
            return entry;
        }
    }

    /// <summary>Mức tin cậy của phiên <paramref name="info"/> theo danh sách hiện tại.</summary>
    /// <param name="requireAuth">Phòng bắt buộc xác thực khóa máy: máy chưa pin khóa mà không chứng minh được thì không tin.</param>
    public MachineTrust Evaluate(StudentInfo info, bool requireAuth)
    {
        lock (_lock) return Evaluate(_entries.GetValueOrDefault(info.MachineName), info, requireAuth);
    }

    public static MachineTrust Evaluate(RosterEntry? entry, StudentInfo info, bool requireAuth)
    {
        if (entry is null || !entry.Approved) return MachineTrust.NewMachine;
        if (info.AuthStatus == MachineAuthStatus.Failed) return MachineTrust.KeyMismatch;
        bool verified = info.AuthStatus == MachineAuthStatus.Verified && info.MachineKey is not null;
        if (entry.MachineKey is not null)
            return !verified ? MachineTrust.Unverified
                : Fingerprint.Matches(entry.MachineKey, info.MachineKey) ? MachineTrust.Trusted : MachineTrust.KeyMismatch;
        return verified || !requireAuth ? MachineTrust.Trusted : MachineTrust.Unverified;
    }

    /// <summary>
    /// GV duyệt máy vào phòng. <paramref name="machineKey"/> = khóa máy phiên đang kết nối đã chứng minh: được pin
    /// (thay khóa cũ khi GV xác nhận máy đã cài lại). Null = giữ khóa đang pin.
    /// </summary>
    public RosterEntry? Approve(string machineName, string? machineKey = null)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(machineName, out var old)) return null;
            string? key = machineKey ?? old.MachineKey;
            if (old.Approved && key == old.MachineKey) return old;
            var entry = old with { Approved = true, MachineKey = key };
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
