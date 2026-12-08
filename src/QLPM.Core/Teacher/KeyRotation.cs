using System.Text.Json;
using QLPM.Core.Protocol;
using QLPM.Core.Security;

namespace QLPM.Core.Teacher;

/// <summary>
/// Trạng thái đổi khóa GV ở Console (key-rotation.json): khóa mới đang chờ và các máy đã nhận nó.
/// Khóa riêng mới nằm ở file DPAPI riêng (<see cref="PendingIdentityPath"/>), không ở đây.
/// </summary>
public sealed class KeyRotationState
{
    public string NextFingerprint { get; set; } = "";
    public DateTimeOffset StartedAt { get; set; }
    /// <summary>"PHÒNG/MÁY" (in hoa) đã nhận khóa mới (Helper trả OK cho helper.trust.rotate).</summary>
    public List<string> Confirmed { get; set; } = [];

    public static string DefaultPath => Path.Combine(QlpmPaths.UserDataDir, "key-rotation.json");
    public static string PendingIdentityPath => Path.Combine(QlpmPaths.UserDataDir, "teacher-identity.next.bin");

    public static string Key(string room, string machine) => (room + "/" + machine).ToUpperInvariant();

    public bool IsConfirmed(string room, string machine) => Confirmed.Contains(Key(room, machine), StringComparer.Ordinal);

    public bool Confirm(string room, string machine)
    {
        string key = Key(room, machine);
        if (Confirmed.Contains(key, StringComparer.Ordinal)) return false;
        Confirmed.Add(key);
        return true;
    }

    public int ConfirmedIn(string room) => Confirmed.Count(c => c.StartsWith(room.ToUpperInvariant() + "/", StringComparison.Ordinal));

    /// <summary>Máy trong danh sách phòng chưa nhận khóa mới: sau khi hoàn tất, các máy này phải cài lại student.json.</summary>
    public IReadOnlyList<string> Missing(string room, IEnumerable<string> roomMachines) =>
        roomMachines.Where(m => !IsConfirmed(room, m)).OrderBy(m => m, StringComparer.OrdinalIgnoreCase).ToList();

    public static KeyRotationState? Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var state = JsonSerializer.Deserialize<KeyRotationState>(File.ReadAllText(path), QlpmJson.Options);
            return state is not null && Fingerprint.IsValid(state.NextFingerprint) ? state : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, QlpmJson.Pretty));
        File.Move(temp, path, overwrite: true);
    }
}
