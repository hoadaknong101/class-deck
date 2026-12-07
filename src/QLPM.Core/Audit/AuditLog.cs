using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QLPM.Core.Protocol;

namespace QLPM.Core.Audit;

public sealed record AuditEntry(long Seq, DateTimeOffset Ts, string Action, JsonElement Data, string Prev, string Hash);

/// <summary>
/// Nhật ký append-only dạng JSON Lines, mỗi dòng móc nối hash với dòng trước (hash chain).
/// Sửa hay xóa một dòng ở giữa sẽ bị <see cref="Verify"/> phát hiện. Chưa chống được việc xóa đuôi file
/// (cần gửi hash cuối ra ngoài máy, để cho M3).
/// </summary>
public sealed class AuditLog
{
    public static readonly string GenesisHash = new('0', 64);

    private readonly string _path;
    private readonly object _lock = new();
    private string _prev = GenesisHash;
    private long _seq;

    public AuditLog(string path)
    {
        _path = path;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        if (File.Exists(path))
        {
            string? last = File.ReadLines(path).LastOrDefault(l => !string.IsNullOrWhiteSpace(l));
            if (last is not null)
            {
                var entry = JsonSerializer.Deserialize<AuditEntry>(last, QlpmJson.Options)!;
                _prev = entry.Hash;
                _seq = entry.Seq;
            }
        }
    }

    public string FilePath => _path;

    public AuditEntry Append(string action, object? data = null)
    {
        lock (_lock)
        {
            var element = JsonSerializer.SerializeToElement(data, QlpmJson.Options);
            var entry = new AuditEntry(_seq + 1, DateTimeOffset.UtcNow, action, element, _prev, "");
            entry = entry with { Hash = ComputeHash(entry) };
            File.AppendAllText(_path, JsonSerializer.Serialize(entry, QlpmJson.Options) + "\n", Encoding.UTF8);
            _seq = entry.Seq;
            _prev = entry.Hash;
            return entry;
        }
    }

    /// <summary>Đọc các dòng nhật ký (bỏ dòng hỏng). Đọc chung được khi Console đang ghi.</summary>
    public static List<AuditEntry> ReadAll(string path)
    {
        var list = new List<AuditEntry>();
        if (!File.Exists(path)) return list;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try { if (JsonSerializer.Deserialize<AuditEntry>(line, QlpmJson.Options) is { } e) list.Add(e); }
            catch (JsonException) { }
        }
        return list;
    }

    /// <summary>Kiểm tra toàn bộ chuỗi. Trả về số thứ tự dòng hỏng đầu tiên, hoặc null nếu toàn vẹn.</summary>
    public static long? Verify(string path)
    {
        string prev = GenesisHash;
        long expectedSeq = 1, lineNo = 0;
        foreach (string line in File.ReadLines(path))
        {
            lineNo++;
            if (string.IsNullOrWhiteSpace(line)) continue;
            AuditEntry? e;
            try { e = JsonSerializer.Deserialize<AuditEntry>(line, QlpmJson.Options); }
            catch (JsonException) { return lineNo; }
            if (e is null || e.Seq != expectedSeq || e.Prev != prev || e.Hash != ComputeHash(e)) return lineNo;
            prev = e.Hash;
            expectedSeq++;
        }
        return null;
    }

    private static string ComputeHash(AuditEntry e)
    {
        string material = string.Join('|',
            e.Seq.ToString(CultureInfo.InvariantCulture),
            e.Ts.ToString("O", CultureInfo.InvariantCulture),
            e.Action,
            e.Data.GetRawText(),
            e.Prev);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
    }
}
