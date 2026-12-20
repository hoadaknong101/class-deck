using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using QLPM.Core.Security;

namespace QLPM.Core.Discovery;

/// <summary>Một Console trả lời gói dò: phòng, tên máy GV, vân tay khóa công khai, địa chỉ. Chưa được tin.</summary>
public sealed record TeacherAnnouncement(string Room, string Name, string Fingerprint, IPAddress Address, int Port)
{
    public IPEndPoint EndPoint => new(Address, Port);
    /// <summary>8 ký tự đầu của vân tay, để đối chiếu bằng mắt với Console (Cài đặt > Khóa giáo viên).</summary>
    public string ShortCode => Fingerprint.Length >= 8 ? Fingerprint[..4] + " " + Fingerprint[4..8] : Fingerprint;
}

/// <summary>Chạy ở Agent: broadcast hỏi GV của phòng, nhận trả lời có vân tay khớp với vân tay đã pin.</summary>
public static class TeacherDiscovery
{
    public static Task<IPEndPoint?> FindAsync(
        string roomId,
        string pinnedFingerprint,
        int discoveryPort,
        TimeSpan timeout,
        ILogger log,
        CancellationToken ct,
        IEnumerable<IPEndPoint>? targets = null,
        IPAddress? bindAddress = null) =>
        FindAsync(roomId, [pinnedFingerprint], discoveryPort, timeout, log, ct, targets, bindAddress);

    /// <param name="pinnedFingerprints">Khóa GV hiện tại, và khóa mới nếu GV đang đổi khóa.</param>
    public static async Task<IPEndPoint?> FindAsync(
        string roomId,
        IReadOnlyList<string> pinnedFingerprints,
        int discoveryPort,
        TimeSpan timeout,
        ILogger log,
        CancellationToken ct,
        IEnumerable<IPEndPoint>? targets = null,
        IPAddress? bindAddress = null)
    {
        TeacherAnnouncement? found = null;
        await ExchangeAsync(roomId, discoveryPort, timeout, log, ct, targets, bindAddress, a =>
        {
            if (!string.Equals(a.Room, roomId, StringComparison.OrdinalIgnoreCase)) return false;
            if (!pinnedFingerprints.Any(p => Fingerprint.Matches(a.Fingerprint, p)))
            {
                log.LogWarning("Discovery: bỏ qua máy {Remote} tự xưng GV phòng {Room} nhưng vân tay không khớp.", a.Address, roomId);
                return false;
            }
            found = a;
            return true; // đủ: dừng chờ
        }).ConfigureAwait(false);
        return found?.EndPoint;
    }

    /// <summary>
    /// Hỏi mọi Console trả lời trong <paramref name="timeout"/>: với <paramref name="roomId"/> = "*" là mọi phòng trong
    /// mạng (trình cài máy HS liệt kê phòng), với tên phòng là mọi máy tự xưng GV phòng đó (ghép đôi lần đầu, phát hiện
    /// trùng tên phòng). KHÔNG lọc theo vân tay: kết quả chỉ để hiển thị/ghép đôi, chưa được tin.
    /// </summary>
    public static async Task<IReadOnlyList<TeacherAnnouncement>> CollectAsync(
        string roomId,
        int discoveryPort,
        TimeSpan timeout,
        ILogger log,
        CancellationToken ct,
        IEnumerable<IPEndPoint>? targets = null,
        IPAddress? bindAddress = null)
    {
        var list = new List<TeacherAnnouncement>();
        await ExchangeAsync(roomId, discoveryPort, timeout, log, ct, targets, bindAddress, a =>
        {
            if (roomId != DiscoveryPacket.AnyRoom && !string.Equals(a.Room, roomId, StringComparison.OrdinalIgnoreCase)) return false;
            if (!list.Any(x => x.Address.Equals(a.Address) && x.Port == a.Port && x.Fingerprint == a.Fingerprint && x.Room == a.Room))
                list.Add(a);
            return false; // chờ đủ thời gian để thấy mọi máy trả lời
        }).ConfigureAwait(false);
        return list;
    }

    /// <summary>Gửi gói hỏi tới các đích rồi nhận trả lời tới khi hết giờ hoặc <paramref name="onReply"/> trả true.</summary>
    private static async Task ExchangeAsync(
        string roomId, int discoveryPort, TimeSpan timeout, ILogger log, CancellationToken ct,
        IEnumerable<IPEndPoint>? targets, IPAddress? bindAddress, Func<TeacherAnnouncement, bool> onReply)
    {
        using var udp = new UdpClient(new IPEndPoint(bindAddress ?? IPAddress.Any, 0)) { EnableBroadcast = true };
        IgnoreIcmpUnreachable(udp.Client);
        byte[] request = new DiscoveryPacket { T = DiscoveryPacket.DiscoverType, Room = roomId }.ToBytes();

        var sent = 0;
        foreach (var target in targets ?? DefaultTargets(discoveryPort))
        {
            // Quét cả dải mạng (hàng nghìn gói): nghỉ một chút sau mỗi 256 gói để không tràn bộ đệm card/Wi-Fi.
            if (++sent % 256 == 0) await Task.Delay(5, ct).ConfigureAwait(false);
            try
            {
                await udp.SendAsync(request, target, ct).ConfigureAwait(false);
            }
            catch (SocketException ex)
            {
                log.LogDebug("Discovery: không gửi được tới {Target}: {Code}", target, ex.SocketErrorCode);
            }
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        try
        {
            while (true)
            {
                UdpReceiveResult received;
                try
                {
                    received = await udp.ReceiveAsync(timeoutCts.Token).ConfigureAwait(false);
                }
                catch (SocketException)
                {
                    continue; // ICMP unreachable từ một đích broadcast/loopback
                }

                var reply = DiscoveryPacket.TryParse(received.Buffer);
                if (reply is not { T: DiscoveryPacket.TeacherType } || reply.Port is < 1 or > 65535 ||
                    !Fingerprint.IsValid(reply.Fp) || string.IsNullOrWhiteSpace(reply.Room))
                    continue;
                var address = received.RemoteEndPoint.Address;
                if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
                var announcement = new TeacherAnnouncement(reply.Room, (reply.Name ?? "").Trim(), Fingerprint.Normalize(reply.Fp), address, reply.Port);
                if (onReply(announcement)) return;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // hết thời gian chờ
        }
    }

    /// <summary>
    /// Windows báo "ICMP port unreachable" của một gói UDP đã gửi bằng lỗi ở lần nhận kế tiếp (WSAECONNRESET).
    /// Khi quét hàng nghìn địa chỉ, lỗi này làm vòng nhận quay liên tục: tắt đi (SIO_UDP_CONNRESET = false).
    /// </summary>
    private static void IgnoreIcmpUnreachable(Socket socket)
    {
        if (!OperatingSystem.IsWindows()) return;
        const int SioUdpConnReset = unchecked((int)0x9800000C);
        try { socket.IOControl(SioUdpConnReset, [0, 0, 0, 0], null); }
        catch (SocketException) { }
    }

    /// <summary>255.255.255.255, broadcast có hướng của từng card IPv4 đang bật, và 127.0.0.1 (GV cùng máy).</summary>
    public static IEnumerable<IPEndPoint> DefaultTargets(int port)
    {
        var seen = new HashSet<IPAddress> { IPAddress.Broadcast, IPAddress.Loopback };
        yield return new IPEndPoint(IPAddress.Broadcast, port);

        foreach (var nic in SafeInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up ||
                nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;
            foreach (var ua in nic.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask is null) continue;
                var bcast = DirectedBroadcast(ua.Address, ua.IPv4Mask);
                if (seen.Add(bcast)) yield return new IPEndPoint(bcast, port);
            }
        }

        yield return new IPEndPoint(IPAddress.Loopback, port);
    }

    internal static IPAddress DirectedBroadcast(IPAddress address, IPAddress mask)
    {
        byte[] a = address.GetAddressBytes(), m = mask.GetAddressBytes(), r = new byte[4];
        for (int i = 0; i < 4; i++) r[i] = (byte)(a[i] | ~m[i]);
        return new IPAddress(r);
    }

    private static NetworkInterface[] SafeInterfaces()
    {
        try { return NetworkInterface.GetAllNetworkInterfaces(); }
        catch (NetworkInformationException) { return []; }
    }
}
