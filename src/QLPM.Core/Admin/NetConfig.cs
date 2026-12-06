using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace QLPM.Core.Admin;

public static class AddressModes
{
    public const string Keep = "keep", Dhcp = "dhcp", Static = "static";
    public static readonly IReadOnlySet<string> All = new HashSet<string> { Keep, Dhcp, Static };
}

/// <summary>
/// Tham số helper.net.config (IPv4). <see cref="AdapterMac"/> null = card đang có default gateway.
/// Thay đổi chỉ là tạm thời: nếu GV không gửi helper.net.confirm trong <see cref="RevertSeconds"/> giây
/// (vd. đặt sai IP làm máy mất kết nối), Helper tự trả về cấu hình cũ.
/// </summary>
public sealed record NetConfigArgs(
    string IpMode,
    string? Address = null,
    int PrefixLength = 24,
    string? Gateway = null,
    string DnsMode = AddressModes.Keep,
    IReadOnlyList<string>? Dns = null,
    string? AdapterMac = null,
    int RevertSeconds = 60)
{
    public string? Validate()
    {
        if (!AddressModes.All.Contains(IpMode ?? "") || !AddressModes.All.Contains(DnsMode ?? "")) return "bad-mode";
        if (IpMode == AddressModes.Keep && DnsMode == AddressModes.Keep) return "nothing-to-change";
        if (RevertSeconds is < 20 or > 600) return "bad-revert";
        if (IpMode == AddressModes.Static)
        {
            if (!IsUnicastV4(Address)) return "bad-address";
            if (PrefixLength is < 8 or > 30) return "bad-prefix";
            if (Gateway is not null && !IsUnicastV4(Gateway)) return "bad-gateway";
            if (Gateway is not null && !SameSubnet(Address!, Gateway, PrefixLength)) return "gateway-not-in-subnet";
        }
        if (DnsMode == AddressModes.Static)
        {
            var dns = Dns ?? [];
            if (dns.Count is 0 or > 4 || dns.Any(d => !IsUnicastV4(d))) return "bad-dns";
        }
        if (AdapterMac is not null && !System.Text.RegularExpressions.Regex.IsMatch(AdapterMac, "^[0-9A-Fa-f]{2}([:-]?[0-9A-Fa-f]{2}){5}$")) return "bad-mac";
        return null;
    }

    public static bool IsUnicastV4(string? s) =>
        IPAddress.TryParse(s, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork &&
        s!.Count(c => c == '.') == 3 &&
        ip.GetAddressBytes() is var b && b[0] is not (0 or 127) && b[0] < 224 && !ip.Equals(IPAddress.Broadcast);

    public static string PrefixToMask(int prefix)
    {
        uint mask = prefix == 0 ? 0 : uint.MaxValue << (32 - prefix);
        return new IPAddress(BitConverter.GetBytes(System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(mask))).ToString();
    }

    public static bool SameSubnet(string a, string b, int prefix)
    {
        uint mask = prefix == 0 ? 0 : uint.MaxValue << (32 - prefix);
        return (ToUInt(a) & mask) == (ToUInt(b) & mask);
    }

    private static uint ToUInt(string s) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(IPAddress.Parse(s).GetAddressBytes());
}

public sealed record NetConfirmArgs(string ChangeId);

/// <summary>Cấu hình IPv4 của một card tại một thời điểm, đủ để khôi phục.</summary>
public sealed record NetSnapshot(string AdapterName, int InterfaceIndex, bool Dhcp, string? Address, int PrefixLength, string? Gateway, bool DnsDhcp, IReadOnlyList<string> Dns);

public interface INetworkBackend
{
    /// <summary>Tên card (theo MAC, hoặc card có default gateway nếu mac null) và cấu hình hiện tại.</summary>
    NetSnapshot? Snapshot(string? mac);
    void Apply(NetSnapshot adapter, NetConfigArgs args);
    void Restore(NetSnapshot snapshot);
}

/// <summary>
/// Đổi IP/DNS kiểu "áp thử rồi xác nhận": áp xong mà không được xác nhận trong hạn thì tự hoàn tác,
/// để một lệnh sai không làm máy học sinh mất mạng vĩnh viễn.
/// </summary>
public sealed class NetConfigManager
{
    private readonly INetworkBackend _backend;
    private readonly ILogger _log;
    private readonly Func<DateTimeOffset> _now;
    private readonly object _lock = new();
    private Pending? _pending;

    public NetConfigManager(INetworkBackend backend, ILogger log, Func<DateTimeOffset>? now = null)
    {
        _backend = backend;
        _log = log;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public string? PendingChangeId { get { lock (_lock) return _pending?.ChangeId; } }

    /// <summary>
    /// Chụp cấu hình hiện tại và lên lịch áp. Trả về ngay (trước khi áp) vì đổi IP sẽ làm rớt kết nối của Agent.
    /// <paramref name="applyLater"/> nhận hành động áp để chạy sau khi đã trả kết quả.
    /// </summary>
    public object Begin(NetConfigArgs args, Action<Action> applyLater)
    {
        lock (_lock)
        {
            if (_pending is not null) throw new InvalidOperationException("change-pending");
            var snapshot = _backend.Snapshot(args.AdapterMac) ?? throw new InvalidOperationException("adapter-not-found");
            string id = Guid.NewGuid().ToString("N")[..12];
            var revertAt = _now().AddSeconds(args.RevertSeconds);
            _pending = new Pending(id, snapshot, revertAt);
            _log.LogWarning("Đổi mạng {Id} trên '{Adapter}': IP {IpMode} {Address}/{Prefix} gw {Gw}, DNS {DnsMode} {Dns}. Tự hoàn tác lúc {Revert:u} nếu không được xác nhận.",
                id, snapshot.AdapterName, args.IpMode, args.Address, args.PrefixLength, args.Gateway, args.DnsMode, string.Join(",", args.Dns ?? []), revertAt);
            applyLater(() =>
            {
                try { _backend.Apply(snapshot, args); }
                catch (Exception ex) { _log.LogError(ex, "Áp cấu hình mạng {Id} lỗi; hoàn tác ngay.", id); RevertIfPending(id); }
            });
            return new { changeId = id, adapter = snapshot.AdapterName, revertAt, previous = snapshot };
        }
    }

    public bool Confirm(string changeId)
    {
        lock (_lock)
        {
            if (_pending?.ChangeId != changeId) return false;
            _log.LogInformation("GV xác nhận đổi mạng {Id}; giữ cấu hình mới.", changeId);
            _pending = null;
            return true;
        }
    }

    /// <summary>Gọi định kỳ. Quá hạn mà chưa xác nhận thì khôi phục cấu hình cũ.</summary>
    public bool CheckExpiry()
    {
        string? id;
        lock (_lock) id = _pending is { } p && p.RevertAt <= _now() ? p.ChangeId : null;
        return id is not null && RevertIfPending(id);
    }

    private bool RevertIfPending(string id)
    {
        NetSnapshot snapshot;
        lock (_lock)
        {
            if (_pending?.ChangeId != id) return false;
            snapshot = _pending.Snapshot;
            _pending = null;
        }
        _log.LogWarning("Không được xác nhận: hoàn tác đổi mạng {Id} về cấu hình cũ của '{Adapter}'.", id, snapshot.AdapterName);
        _backend.Restore(snapshot);
        return true;
    }

    private sealed record Pending(string ChangeId, NetSnapshot Snapshot, DateTimeOffset RevertAt);
}
