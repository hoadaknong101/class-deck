using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using QLPM.Core.Config;

namespace QLPM.Core.Discovery;

/// <summary>
/// Danh sách nơi Agent gửi gói dò GV. Broadcast không qua được router, nên khi trường chia nhiều Wi-Fi/VLAN (mỗi mạng
/// một dải IP) máy HS ở mạng khác không thấy GV. Ngoài broadcast, Agent hỏi thẳng (unicast):
/// 1. IP GV lần trước tìm thấy (nhớ trong phiên chạy);
/// 2. IP máy GV ghi sẵn trong student.json lúc Console xuất (<see cref="StudentConfig.TeacherHints"/>);
/// 3. từng địa chỉ trong các dải mạng khai báo thêm (<see cref="StudentConfig.DiscoveryNetworks"/>), khi 1–2 không trả lời.
/// Gói trả lời vẫn phải có vân tay đã pin, nên hỏi thêm địa chỉ không làm giảm an toàn.
/// </summary>
public static class DiscoveryPlan
{
    /// <summary>Tổng số địa chỉ tối đa Agent quét trong các dải khai báo (≈ 4 dải /22). Mỗi gói ~60 byte.</summary>
    public const int MaxSweepAddresses = 4096;
    public const int MaxHints = 8;
    public const int MaxNetworks = 16;

    /// <summary>Bước nhanh: IP đã biết (unicast) + broadcast của các card + 127.0.0.1.</summary>
    public static List<IPEndPoint> QuickTargets(StudentConfig cfg, IPAddress? lastKnown, Func<string, IPAddress[]>? resolve = null)
    {
        var port = cfg.DiscoveryPort;
        var list = new List<IPEndPoint>();
        var seen = new HashSet<IPAddress>();
        void Add(IPAddress ip) { if (ip.AddressFamily == AddressFamily.InterNetwork && seen.Add(ip)) list.Add(new IPEndPoint(ip, port)); }

        if (lastKnown is not null) Add(lastKnown);
        foreach (var hint in cfg.TeacherHints ?? [])
        {
            if (IPAddress.TryParse(hint, out var ip)) { Add(ip); continue; }
            try { foreach (var a in (resolve ?? (h => Dns.GetHostAddresses(h, AddressFamily.InterNetwork)))(hint)) Add(a); }
            catch (Exception ex) when (ex is SocketException or ArgumentException) { }
        }
        foreach (var t in TeacherDiscovery.DefaultTargets(port))
            if (seen.Add(t.Address)) list.Add(t);
        return list;
    }

    /// <summary>
    /// Bước quét: mọi địa chỉ máy trong các dải khai báo (bỏ địa chỉ mạng/broadcast), tối đa <see cref="MaxSweepAddresses"/>.
    /// Không khai báo dải nào thì quét các mạng /24 lân cận: dải /22 quanh IP của từng card thật của máy này (vd. máy HS
    /// 192.168.1.20 quét 192.168.0–3.x), vì Wi-Fi khác của trường thường là dải kế bên. Luôn bỏ mạng máy này đang nối
    /// trực tiếp: broadcast đã lo, và gửi unicast tới cả mạng LAN sinh hàng trăm yêu cầu ARP.
    /// </summary>
    /// <param name="local">Mạng của máy này (test truyền vào). Null = đọc card mạng thật.</param>
    public static List<IPEndPoint> SweepTargets(StudentConfig cfg, IReadOnlyList<(IPAddress Address, int Prefix)>? local = null)
    {
        local ??= LocalPhysicalAddresses();
        var skip = local.Select(l => (Network: ToUInt(l.Address) & Mask(l.Prefix), l.Prefix)).ToList();
        bool Skipped(uint ip) => skip.Any(s => (ip & Mask(s.Prefix)) == s.Network);

        var networks = (cfg.DiscoveryNetworks is { Count: > 0 } declared ? declared : DefaultSweepNetworks(local)).ToList();
        var list = new List<IPEndPoint>();
        var seen = new HashSet<uint>();
        foreach (var text in networks)
        {
            if (!TryParseCidr(text, out var network, out var prefix)) continue;
            foreach (var host in Hosts(network, prefix))
            {
                if (list.Count >= MaxSweepAddresses) return list;
                if (!Skipped(host) && seen.Add(host)) list.Add(new IPEndPoint(ToAddress(host), cfg.DiscoveryPort));
            }
        }
        return list;
    }

    /// <summary>Dải /22 quanh từng IP (chỉ mạng /22 trở xuống: mạng lớn hơn thì broadcast đã phủ).</summary>
    public static IEnumerable<string> DefaultSweepNetworks(IReadOnlyList<(IPAddress Address, int Prefix)> local) =>
        local.Where(l => l.Prefix >= 22)
             .Select(l => $"{ToAddress(ToUInt(l.Address) & Mask(22))}/22")
             .Distinct()
             .Take(4); // ≤ 4096 địa chỉ

    /// <summary>IPv4 + độ dài tiền tố của các card Ethernet/Wi-Fi thật đang bật (bỏ Hyper-V/VPN/loopback/169.254).</summary>
    public static List<(IPAddress Address, int Prefix)> LocalPhysicalAddresses()
    {
        var list = new List<(IPAddress, int)>();
        NetworkInterface[] nics;
        try { nics = NetworkInterface.GetAllNetworkInterfaces(); }
        catch (NetworkInformationException) { return list; }
        foreach (var nic in nics)
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                Net.NetworkInfo.LooksVirtual(nic.Description) || Net.NetworkInfo.LooksVirtual(nic.Name))
                continue;
            try
            {
                foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                {
                    var a = ua.Address;
                    if (a.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(a) || a.GetAddressBytes() is [169, 254, ..]) continue;
                    list.Add((a, ua.PrefixLength is > 0 and <= 32 ? ua.PrefixLength : 24));
                }
            }
            catch (NetworkInformationException) { }
        }
        return list;
    }

    /// <summary>Mọi IPv4 của máy này (kể cả card ảo và loopback): trả lời từ các địa chỉ này không được dùng để ghép đôi.</summary>
    public static HashSet<IPAddress> OwnAddresses()
    {
        var set = new HashSet<IPAddress> { IPAddress.Loopback };
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork) set.Add(ua.Address);
        }
        catch (NetworkInformationException) { }
        return set;
    }

    private static uint Mask(int prefix) => prefix <= 0 ? 0 : prefix >= 32 ? uint.MaxValue : uint.MaxValue << (32 - prefix);

    /// <summary>"192.168.0.0/22" → mạng + độ dài tiền tố. Chỉ IPv4, tiền tố 16–32. Một IP lẻ = /32.</summary>
    public static bool TryParseCidr(string? text, out uint network, out int prefix)
    {
        network = 0; prefix = 32;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Trim().Split('/');
        if (parts.Length > 2 || !IPAddress.TryParse(parts[0], out var ip) || ip.AddressFamily != AddressFamily.InterNetwork) return false;
        if (parts.Length == 2 && (!int.TryParse(parts[1], out prefix) || prefix is < 16 or > 32)) return false;
        var mask = prefix == 0 ? 0u : uint.MaxValue << (32 - prefix);
        network = ToUInt(ip) & mask;
        return true;
    }

    /// <summary>Số địa chỉ máy của một dải (để kiểm tra giới hạn).</summary>
    public static long HostCount(int prefix) => prefix >= 31 ? 1L << (32 - prefix) : (1L << (32 - prefix)) - 2;

    internal static IEnumerable<uint> Hosts(uint network, int prefix)
    {
        if (prefix >= 31) { for (uint i = 0; i < (1u << (32 - prefix)); i++) yield return network + i; yield break; }
        var size = 1u << (32 - prefix);
        for (uint i = 1; i < size - 1; i++) yield return network + i;
    }

    /// <summary>IPv4 của máy này mà máy HS có thể dùng để hỏi thẳng: card đang bật, bỏ loopback/169.254; card thật trước card ảo.</summary>
    public static List<string> LocalTeacherHints()
    {
        var result = new List<(bool Virtual, string Ip)>();
        NetworkInterface[] nics;
        try { nics = NetworkInterface.GetAllNetworkInterfaces(); }
        catch (NetworkInformationException) { return []; }
        foreach (var nic in nics)
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            var isVirtual = nic.Name.StartsWith("vEthernet", StringComparison.OrdinalIgnoreCase) ||
                            nic.Description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) ||
                            nic.Description.Contains("VirtualBox", StringComparison.OrdinalIgnoreCase) ||
                            nic.Description.Contains("VMware", StringComparison.OrdinalIgnoreCase) ||
                            nic.Description.Contains("WSL", StringComparison.OrdinalIgnoreCase);
            foreach (var ua in nic.GetIPProperties().UnicastAddresses)
            {
                var a = ua.Address;
                if (a.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(a)) continue;
                if (a.GetAddressBytes() is [169, 254, ..]) continue;
                result.Add((isVirtual, a.ToString()));
            }
        }
        return result.OrderBy(r => r.Virtual).Select(r => r.Ip).Distinct().Take(MaxHints).ToList();
    }

    private static uint ToUInt(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
    }

    private static IPAddress ToAddress(uint v) => new([(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v]);
}
