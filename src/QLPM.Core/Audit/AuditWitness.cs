using System.Text;
using System.Text.Json;
using QLPM.Core.Protocol;
using QLPM.Core.Security;

namespace QLPM.Core.Audit;

/// <summary>Một mốc trong chuỗi nhật ký GV: số thứ tự và hash của dòng đó.</summary>
public sealed record AuditAnchor(long Seq, string Hash);

public enum AnchorCheck
{
    Ok,
    /// <summary>Máy HS đã thấy dòng có seq lớn hơn dòng cuối của nhật ký: đuôi nhật ký (hoặc cả file) đã bị xóa.</summary>
    Truncated,
    /// <summary>Dòng cùng seq có hash khác: nhật ký đã bị sửa rồi tính lại chuỗi.</summary>
    Rewritten,
}

/// <summary>
/// Phía máy HS (Helper, SYSTEM): ghi lại mọi lệnh ký nhận được vào nhật ký riêng của máy và giữ mốc nhật ký GV
/// lớn nhất theo từng vân tay GV. Thư mục nằm trong ProgramData\QLPM (chỉ SYSTEM/Admin ghi được), nên cả HS lẫn GV
/// từ xa đều không xóa được: GV không có lệnh nào xóa file này.
/// </summary>
public sealed class AuditWitnessStore
{
    private const long MaxLogBytes = 20L << 20;
    private readonly string _statePath;
    private readonly string _logPath;
    private readonly object _lock = new();
    private Dictionary<string, WitnessRecord> _state;

    public sealed record WitnessRecord(long Seq, string Hash, DateTimeOffset At, string CommandId);

    public AuditWitnessStore(string statePath, string logPath)
    {
        _statePath = statePath;
        _logPath = logPath;
        _state = Load(statePath);
    }

    public static AuditWitnessStore ForMachine() => new(
        Path.Combine(QlpmPaths.MachineDataDir, "state", "audit-witness.json"),
        Path.Combine(QlpmPaths.MachineDataDir, "logs", "teacher-commands.jsonl"));

    public string LogPath => _logPath;

    /// <summary>Ghi nhận một lệnh đã verify chữ ký. Trả true nếu mốc nhật ký GV tăng.</summary>
    public bool Record(string teacherFingerprint, CommandBody body, DateTimeOffset now)
    {
        lock (_lock)
        {
            AppendLog(new
            {
                at = now, id = body.Id, type = body.Type, target = body.Target, room = body.RoomId,
                teacher = teacherFingerprint, auditSeq = body.AuditSeq, auditHash = body.AuditHash,
            });
            if (body.AuditSeq is not > 0 || !Fingerprint.IsValid(body.AuditHash)) return false;
            string key = teacherFingerprint.ToUpperInvariant();
            if (_state.TryGetValue(key, out var old) && old.Seq >= body.AuditSeq) return false;
            _state[key] = new WitnessRecord(body.AuditSeq.Value, body.AuditHash!.ToUpperInvariant(), now, body.Id);
            Save();
            return true;
        }
    }

    public AuditAnchor? Get(string teacherFingerprint)
    {
        lock (_lock)
            return _state.TryGetValue(teacherFingerprint.ToUpperInvariant(), out var r) ? new AuditAnchor(r.Seq, r.Hash) : null;
    }

    /// <summary>Xoay khóa GV: mốc của khóa cũ chuyển sang khóa mới để GV không "làm mới" nhật ký bằng cách đổi khóa.</summary>
    public void Carry(string oldFingerprint, string newFingerprint)
    {
        lock (_lock)
        {
            if (!_state.TryGetValue(oldFingerprint.ToUpperInvariant(), out var r)) return;
            string key = newFingerprint.ToUpperInvariant();
            if (_state.TryGetValue(key, out var existing) && existing.Seq >= r.Seq) return;
            _state[key] = r;
            Save();
        }
    }

    private void AppendLog(object entry)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_logPath))!);
            var info = new FileInfo(_logPath);
            if (info.Exists && info.Length > MaxLogBytes)
            {
                // Giữ một bản cũ; không bao giờ cắt bản đang ghi.
                File.Move(_logPath, _logPath + ".1", overwrite: true);
            }
            File.AppendAllText(_logPath, JsonSerializer.Serialize(entry, QlpmJson.Options) + "\n", Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static Dictionary<string, WitnessRecord> Load(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<Dictionary<string, WitnessRecord>>(File.ReadAllText(path), QlpmJson.Options)
                       ?? [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return [];
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_statePath))!);
            string temp = _statePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_state, QlpmJson.Pretty));
            File.Move(temp, _statePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
