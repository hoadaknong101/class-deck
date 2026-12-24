using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using QLPM.Core.Protocol;
using QLPM.Core.Security;

namespace QLPM.Core.Audit;

public sealed record AuditEntry(long Seq, DateTimeOffset Ts, string Action, JsonElement Data, string Prev, string Hash);

/// <summary>
/// Nhật ký append-only dạng JSON Lines, mỗi dòng móc nối hash với dòng trước (hash chain).
/// Sửa hay xóa một dòng ở giữa sẽ bị <see cref="Verify"/> phát hiện. Cắt đuôi hay xóa cả file thì phát hiện nhờ
/// "nhân chứng": mỗi lệnh ký mang mốc (seq, hash) hiện tại, Helper máy HS lưu mốc lớn nhất (GV không xóa được) và
/// báo lại khi kết nối (<see cref="CheckAnchor"/>).
/// </summary>
public sealed partial class AuditLog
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

    /// <summary>Dòng cuối của chuỗi (seq, hash). Seq 0 = nhật ký trống.</summary>
    public AuditAnchor Head { get { lock (_lock) return new AuditAnchor(_seq, _prev); } }

    private readonly Dictionary<long, string> _checked = [];

    /// <summary>
    /// Đối chiếu một mốc (seq, hash) mà máy HS từng nhận kèm lệnh ký với nhật ký trên đĩa.
    /// Mốc vượt quá dòng cuối = nhật ký đã bị cắt đuôi hoặc xóa; hash khác = dòng đó đã bị sửa hoặc chuỗi bị viết lại.
    /// </summary>
    public AnchorCheck CheckAnchor(AuditAnchor? anchor)
    {
        if (anchor is null || anchor.Seq <= 0 || !Fingerprint.IsValid(anchor.Hash)) return AnchorCheck.Ok;
        lock (_lock)
        {
            if (anchor.Seq > _seq) return AnchorCheck.Truncated;
            if (anchor.Seq == _seq) return string.Equals(anchor.Hash, _prev, StringComparison.OrdinalIgnoreCase) ? AnchorCheck.Ok : AnchorCheck.Rewritten;
            if (_checked.TryGetValue(anchor.Seq, out var known))
                return string.Equals(known, anchor.Hash, StringComparison.OrdinalIgnoreCase) ? AnchorCheck.Ok : AnchorCheck.Rewritten;
            string? hash = null;
            using (var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                while (reader.ReadLine() is { } line)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    AuditEntry? e = null;
                    try { e = JsonSerializer.Deserialize<AuditEntry>(line, QlpmJson.Options); } catch (JsonException) { }
                    if (e?.Seq == anchor.Seq) { hash = e.Hash; break; }
                }
            }
            if (hash is null) return AnchorCheck.Truncated;
            if (_checked.Count > 4096) _checked.Clear();
            _checked[anchor.Seq] = hash;
            return string.Equals(hash, anchor.Hash, StringComparison.OrdinalIgnoreCase) ? AnchorCheck.Ok : AnchorCheck.Rewritten;
        }
    }

    public AuditEntry Append(string action, object? data = null)
    {
        lock (_lock)
        {
            // Đọc lại từ đúng chữ sẽ ghi ra file: SerializeToElement giữ "+07:00", còn lúc ghi thành "\u002B07:00", băm lệch nhau
            var element = JsonSerializer.SerializeToElement(data, QlpmJson.Options);
            element = JsonSerializer.Deserialize<JsonElement>(JsonSerializer.Serialize(element, QlpmJson.Options), QlpmJson.Options);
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
        if (!File.Exists(path)) return null; // máy GV mới: chưa có dòng nào
        string prev = GenesisHash;
        long expectedSeq = 1, lineNo = 0;
        foreach (string line in File.ReadLines(path))
        {
            lineNo++;
            if (string.IsNullOrWhiteSpace(line)) continue;
            AuditEntry? e;
            try { e = JsonSerializer.Deserialize<AuditEntry>(line, QlpmJson.Options); }
            catch (JsonException) { return lineNo; }
            if (e is null || e.Seq != expectedSeq || e.Prev != prev || (e.Hash != ComputeHash(e) && e.Hash != LegacyHash(e))) return lineNo;
            prev = e.Hash;
            expectedSeq++;
        }
        return null;
    }

    /// <summary>
    /// Bản 0.3.0 trở về trước băm ngày giờ với dấu "+" nhưng ghi ra file là "\u002B". Hai cách viết là cùng một nội dung JSON,
    /// nên nhận cả hai không che được việc sửa nhật ký.
    /// </summary>
    private static string LegacyHash(AuditEntry e) => ComputeHash(e, EscapedOffset().Replace(e.Data.GetRawText(), "$1+$2"));

    [GeneratedRegex(@"(T\d{2}:\d{2}:\d{2}(?:\.\d+)?)\\u002B(\d{2}:\d{2}"")")]
    private static partial Regex EscapedOffset();

    private static string ComputeHash(AuditEntry e) => ComputeHash(e, e.Data.GetRawText());

    private static string ComputeHash(AuditEntry e, string data)
    {
        string material = string.Join('|',
            e.Seq.ToString(CultureInfo.InvariantCulture),
            e.Ts.ToString("O", CultureInfo.InvariantCulture),
            e.Action,
            data,
            e.Prev);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
    }
}
