using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace QLPM.Core.Net;

/// <summary>
/// Danh sách dải IPv4 để máy HS dò máy GV khi hai máy ở hai mạng con khác nhau (nhiều Wi-Fi/VLAN trong cùng mạng
/// trường, gói broadcast không qua được router). Viết dạng chuỗi, các mục cách nhau bởi dấu phẩy, chấm phẩy hoặc
/// khoảng trắng: "192.168.1.0/24", "192.168.2.10-192.168.2.60", "192.168.3.10-60", "192.168.4.7".
/// </summary>
public static class IpRanges
{
    /// <summary>
    /// Tổng số địa chỉ tối đa (một /20). Mỗi lần dò Agent gửi một gói UDP nhỏ tới từng địa chỉ: 4096 gói ≈ 300 KB,
    /// chấp nhận được cho mạng trường, và không biến máy HS thành công cụ quét mạng lớn.
    /// </summary>
    public const int MaxAddresses = 4096;

    public readonly record struct Range(uint First, uint Last)
    {
        public long Count => (long)Last - First + 1;
        public bool Contains(uint ip) => ip >= First && ip <= Last;
        public override string ToString() => First == Last ? Format(First) : $"{Format(First)}-{Format(Last)}";
    }

    private static readonly char[] Separators = [',', ';', ' ', '\t', '\r', '\n'];

    /// <summary>Đọc chuỗi dải IP. Trả null và thông báo lỗi (tiếng Việt) nếu sai cú pháp hoặc quá lớn.</summary>
    public static IReadOnlyList<Range>? TryParse(string? text, out string? error)
    {
        error = null;
        var list = new List<Range>();
        if (string.IsNullOrWhiteSpace(text)) return list;
        long total = 0;
        foreach (var item in text.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!TryParseItem(item, out var range, out error)) return null;
            total += range.Count;
            if (total > MaxAddresses)
            {
                error = $"Dải IP quá lớn: tối đa {MaxAddresses} địa chỉ (một /20), hãy ghi đúng các mạng Wi-Fi của trường.";
                return null;
            }
            list.Add(range);
        }
        return list;
    }

    private static bool TryParseItem(string item, out Range range, out string? error)
    {
        range = default;
        error = $"Không hiểu mục '{item}'. Ví dụ: 192.168.1.0/24, 192.168.2.10-192.168.2.60, 192.168.3.7.";
        int slash = item.IndexOf('/');
        int dash = item.IndexOf('-');
        if (slash >= 0)
        {
            if (!TryIp(item[..slash], out uint ip) || !int.TryParse(item[(slash + 1)..], out int prefix) || prefix is < 1 or > 32)
                return false;
            if (prefix < 20)
            {
                error = $"Mạng '{item}' quá lớn: dùng /20 trở lên (tối đa {MaxAddresses} địa chỉ).";
                return false;
            }
            uint first = ip & Ipv4Subnet.Mask(prefix), last = first | ~Ipv4Subnet.Mask(prefix);
            // Bỏ địa chỉ mạng và broadcast của mạng /30 trở xuống (không phải máy nào).
            range = prefix <= 30 ? new Range(first + 1, last - 1) : new Range(first, last);
        }
        else if (dash >= 0)
        {
            string left = item[..dash], right = item[(dash + 1)..];
            if (!TryIp(left, out uint first)) return false;
            uint last;
            if (byte.TryParse(right, out byte lastOctet) && !right.Contains('.'))
                last = (first & 0xFFFFFF00) | lastOctet; // 192.168.3.10-60
            else if (!TryIp(right, out last)) return false;
            if (last < first) return false;
            range = new Range(first, last);
        }
        else
        {
            if (!TryIp(item, out uint ip)) return false;
            range = new Range(ip, ip);
        }
        if (range.Count > MaxAddresses)
        {
            error = $"Dải '{item}' quá lớn: tối đa {MaxAddresses} địa chỉ.";
            return false;
        }
        error = null;
        return true;
    }

    private static bool TryIp(string text, out uint value)
    {
        value = 0;
        // Chỉ nhận dạng a.b.c.d đủ 4 số (IPAddress.TryParse nhận cả "10.1" hay số thập phân, dễ gây hiểu nhầm).
        var parts = text.Trim().Split('.');
        if (parts.Length != 4) return false;
        foreach (var p in parts)
        {
            if (!byte.TryParse(p, System.Globalization.NumberStyles.None, null, out byte b)) return false;
            value = value << 8 | b;
        }
        return true;
    }

    public static string Format(uint ip) => $"{ip >> 24}.{(ip >> 16) & 255}.{(ip >> 8) & 255}.{ip & 255}";

    public static IPAddress ToAddress(uint ip) => new([(byte)(ip >> 24), (byte)(ip >> 16), (byte)(ip >> 8), (byte)ip]);

    /// <summary>Viết lại danh sách dải theo dạng chuẩn (để lưu/hiện).</summary>
    public static string Normalize(string? text) =>
        TryParse(text, out _) is { } list ? string.Join(", ", list.Select(r => r.ToString())) : (text ?? "").Trim();

    /// <summary>
    /// Các địa chỉ cần gửi gói dò, bỏ những địa chỉ thuộc mạng máy này đang nối trực tiếp (đã có broadcast lo, và gửi
    /// unicast tới cả mạng LAN sẽ sinh hàng nghìn yêu cầu ARP) và địa chỉ của chính máy này.
    /// </summary>
    public static IEnumerable<IPAddress> Hosts(IReadOnlyList<Range> ranges, IReadOnlyList<Ipv4Subnet> skip)
    {
        var seen = new HashSet<uint>();
        foreach (var r in ranges)
            for (long v = r.First; v <= r.Last; v++)
            {
                uint ip = (uint)v;
                var address = ToAddress(ip);
                if (skip.Any(s => s.Contains(address)) || !seen.Add(ip)) continue;
                yield return address;
            }
    }

    /// <summary>
    /// Dải mặc định Console ghi vào student.json: mạng của từng card Ethernet/Wi-Fi thật của máy GV (mạng lớn hơn /22
    /// thì lấy /24 quanh IP máy GV). Máy HS ở Wi-Fi/mạng con khác dò thẳng các địa chỉ này nên vẫn tìm thấy GV,
    /// kể cả khi IP máy GV đổi trong cùng mạng.
    /// </summary>
    public static string ForThisMachine()
    {
        var items = new List<string>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet) ||
                    NetworkInfo.LooksVirtual(nic.Description) || NetworkInfo.LooksVirtual(nic.Name))
                    continue;
                foreach (var a in nic.GetIPProperties().UnicastAddresses)
                {
                    if (a.Address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(a.Address)) continue;
                    var bytes = a.Address.GetAddressBytes();
                    if (bytes[0] == 169 && bytes[1] == 254) continue; // APIPA: chưa nhận được IP
                    int prefix = a.PrefixLength is >= 22 and <= 30 ? a.PrefixLength : 24;
                    string cidr = Ipv4Subnet.Of(a.Address, prefix).ToString();
                    if (!items.Contains(cidr)) items.Add(cidr);
                }
            }
        }
        catch (NetworkInformationException) { }
        // Giữ trong giới hạn: máy GV có nhiều card thì bỏ bớt mạng cuối.
        while (items.Count > 0 && TryParse(string.Join(", ", items), out _) is null) items.RemoveAt(items.Count - 1);
        return string.Join(", ", items);
    }
}
