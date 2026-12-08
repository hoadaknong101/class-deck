using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace QLPM.Core.Net;

/// <summary>agent.wake: máy HS đang bật phát gói đánh thức trong mạng LAN/VLAN của nó, thay cho Console ở mạng khác.</summary>
public sealed record AgentWakeArgs(IReadOnlyList<string> Macs)
{
    /// <summary>Tối đa mỗi lệnh: đủ cho một phòng, không biến máy HS thành nguồn phát gói hàng loạt.</summary>
    public const int MaxMacs = 64;

    public string? Validate()
    {
        if (Macs is null || Macs.Count == 0) return "no-macs";
        if (Macs.Count > MaxMacs) return "too-many-macs";
        return Macs.All(m => WakeOnLan.TryParseMac(m, out _)) ? null : "bad-mac";
    }
}

/// <summary>Một mạng IPv4 (địa chỉ mạng + độ dài tiền tố).</summary>
public readonly record struct Ipv4Subnet(uint Network, int Prefix)
{
    public static uint ToUInt(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
    }

    public static uint Mask(int prefix) => prefix <= 0 ? 0 : prefix >= 32 ? uint.MaxValue : uint.MaxValue << (32 - prefix);

    public static Ipv4Subnet Of(IPAddress ip, int prefix) => new(ToUInt(ip) & Mask(prefix), Math.Clamp(prefix, 0, 32));

    public bool Contains(IPAddress ip) => ip.AddressFamily == AddressFamily.InterNetwork && (ToUInt(ip) & Mask(Prefix)) == Network;

    /// <summary>Broadcast có hướng (vd. 10.0.2.255 cho 10.0.2.0/24).</summary>
    public IPAddress Broadcast
    {
        get
        {
            uint b = Network | ~Mask(Prefix);
            return new IPAddress(new[] { (byte)(b >> 24), (byte)(b >> 16), (byte)(b >> 8), (byte)b });
        }
    }

    public override string ToString()
    {
        uint n = Network;
        return $"{n >> 24}.{(n >> 16) & 255}.{(n >> 8) & 255}.{n & 255}/{Prefix}";
    }

    public static bool TryParseAddress(string? text, out IPAddress ip)
    {
        ip = IPAddress.None;
        if (string.IsNullOrWhiteSpace(text)) return false;
        // "10.0.2.15:51234" (địa chỉ kết nối) hoặc "10.0.2.15"
        string host = text.Trim();
        if (IPEndPoint.TryParse(host, out var ep)) host = ep.Address.ToString();
        if (!IPAddress.TryParse(host, out var parsed)) return false;
        if (parsed.IsIPv4MappedToIPv6) parsed = parsed.MapToIPv4();
        if (parsed.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(parsed)) return false;
        ip = parsed;
        return true;
    }

    /// <summary>Các mạng IPv4 máy này đang nối trực tiếp (theo mặt nạ thật của card mạng).</summary>
    public static IReadOnlyList<Ipv4Subnet> Local()
    {
        var list = new List<Ipv4Subnet>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            try
            {
                foreach (var a in nic.GetIPProperties().UnicastAddresses)
                    if (a.Address.AddressFamily == AddressFamily.InterNetwork && a.PrefixLength is > 0 and <= 32)
                        list.Add(Of(a.Address, a.PrefixLength));
            }
            catch (NetworkInformationException) { }
        }
        return list.Distinct().ToList();
    }
}

/// <summary>Máy cần bật: MAC đã biết và địa chỉ lần cuối thấy (để biết nó ở mạng nào).</summary>
public sealed record WakeTarget(string Machine, IReadOnlyList<string> Macs, string? LastAddress);

/// <summary>Máy HS đang bật có thể phát hộ: địa chỉ hiện tại của nó.</summary>
public sealed record WakeRelayCandidate(string Machine, string Address);

/// <summary>
/// Kế hoạch bật máy. <see cref="Local"/>: Console tự phát (cùng mạng). <see cref="ByRelay"/>: nhờ máy HS đang bật cùng
/// mạng phát hộ. <see cref="Directed"/>: khác mạng và không có máy nào ở đó đang bật: Console thử broadcast có hướng
/// tới mạng đó (đa số router chặn, xem docs §17).
/// </summary>
public sealed record WakePlan(
    IReadOnlyList<WakeTarget> Local,
    IReadOnlyDictionary<string, IReadOnlyList<WakeTarget>> ByRelay,
    IReadOnlyList<(WakeTarget Target, IPAddress Broadcast)> Directed);

public static class WakePlanner
{
    /// <param name="localSubnets">Mạng của máy GV (mặt nạ thật).</param>
    /// <param name="remotePrefix">Độ dài tiền tố giả định cho mạng của máy HS (Console không biết mặt nạ của mạng khác), thường 24.</param>
    public static WakePlan Plan(IEnumerable<WakeTarget> targets, IEnumerable<WakeRelayCandidate> relays,
        IReadOnlyList<Ipv4Subnet> localSubnets, int remotePrefix = 24)
    {
        remotePrefix = Math.Clamp(remotePrefix, 8, 30);
        var targetList = targets.Where(t => t.Macs.Count > 0).ToList();
        var targetNames = targetList.Select(t => t.Machine).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Máy phát hộ: đang bật, không nằm trong danh sách cần bật; theo tên để kết quả ổn định.
        var relayBySubnet = relays
            .Where(r => !targetNames.Contains(r.Machine))
            .Select(r => Ipv4Subnet.TryParseAddress(r.Address, out var ip) ? (r.Machine, Ip: ip) : (r.Machine, Ip: (IPAddress?)null))
            .Where(r => r.Ip is not null)
            .GroupBy(r => Ipv4Subnet.Of(r.Ip!, remotePrefix))
            .ToDictionary(g => g.Key, g => g.Select(r => r.Machine).OrderBy(m => m, StringComparer.OrdinalIgnoreCase).ToList());

        var local = new List<WakeTarget>();
        var byRelay = new Dictionary<string, List<WakeTarget>>(StringComparer.OrdinalIgnoreCase);
        var directed = new List<(WakeTarget, IPAddress)>();
        foreach (var target in targetList)
        {
            if (!Ipv4Subnet.TryParseAddress(target.LastAddress, out var ip) || localSubnets.Any(s => s.Contains(ip)))
            {
                local.Add(target); // cùng mạng, hoặc chưa biết ở đâu: phát tại chỗ như trước
                continue;
            }
            var subnet = Ipv4Subnet.Of(ip, remotePrefix);
            if (relayBySubnet.TryGetValue(subnet, out var candidates))
            {
                // Chia đều: máy phát hộ đang có ít MAC nhất, chưa đầy giới hạn mỗi lệnh.
                string? relay = candidates.Where(c => Load(c) + target.Macs.Count <= AgentWakeArgs.MaxMacs).MinBy(Load);
                if (relay is not null)
                {
                    if (!byRelay.TryGetValue(relay, out var list)) byRelay[relay] = list = [];
                    list.Add(target);
                    continue;
                }
            }
            directed.Add((target, subnet.Broadcast));
        }

        int Load(string relay) => byRelay.TryGetValue(relay, out var l) ? l.Sum(t => t.Macs.Count) : 0;
        return new WakePlan(local, byRelay.ToDictionary(p => p.Key, p => (IReadOnlyList<WakeTarget>)p.Value, StringComparer.OrdinalIgnoreCase), directed);
    }
}
