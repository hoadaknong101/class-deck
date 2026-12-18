using System.Text.Json;
using QLPM.Core.Protocol;

namespace QLPM.Core.Discovery;

/// <summary>
/// Gói UDP dò GV. Agent gửi {t:"discover", room}; Console trả {t:"teacher", room, port, fp, name}.
/// Gói trả lời KHÔNG được tin: Agent chỉ dùng nó để biết địa chỉ, rồi xác minh vân tay ở bước TLS.
/// </summary>
public sealed class DiscoveryPacket
{
    public const string DiscoverType = "discover";
    public const string TeacherType = "teacher";
    public const int MaxBytes = 1024;
    /// <summary>Tên phòng trong gói hỏi khi muốn mọi Console trong mạng tự giới thiệu (liệt kê phòng).</summary>
    public const string AnyRoom = "*";

    public string T { get; set; } = "";
    public int V { get; set; } = 1;
    public string Room { get; set; } = "";
    public int Port { get; set; }
    public string? Fp { get; set; }
    public string? Name { get; set; }

    public byte[] ToBytes() => JsonSerializer.SerializeToUtf8Bytes(this, QlpmJson.Options);

    public static DiscoveryPacket? TryParse(ReadOnlySpan<byte> data)
    {
        if (data.Length is 0 or > MaxBytes) return null;
        try
        {
            var p = JsonSerializer.Deserialize<DiscoveryPacket>(data, QlpmJson.Options);
            return p is { V: 1 } ? p : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
