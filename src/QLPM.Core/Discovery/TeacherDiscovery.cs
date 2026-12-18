using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using QLPM.Core.Config;
using QLPM.Core.Net;
using QLPM.Core.Security;

namespace QLPM.Core.Discovery;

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
        using var udp = new UdpClient(new IPEndPoint(bindAddress ?? IPAddress.Any, 0)) { EnableBroadcast = true };
        IgnoreIcmpUnreachable(udp.Client);
        byte[] request = new DiscoveryPacket { T = DiscoveryPacket.DiscoverType, Room = roomId }.ToBytes();

        int sent = 0;
        foreach (var target in targets ?? DefaultTargets(discoveryPort))
        {
            try
            {
                await udp.SendAsync(request, target, ct).ConfigureAwait(false);
            }
            catch (SocketException ex)
            {
                log.LogDebug("Discovery: không gửi được tới {Target}: {Code}", target, ex.SocketErrorCode);
            }
            // Dò theo dải IP có thể tới hàng nghìn địa chỉ: gửi từng đợt để không dồn gói vào card mạng/router.
            if (++sent % SendBatch == 0) await Task.Delay(2, ct).ConfigureAwait(false);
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
                if (reply is not { T: DiscoveryPacket.TeacherType } ||
                    !string.Equals(reply.Room, roomId, StringComparison.OrdinalIgnoreCase) ||
                    reply.Port is < 1 or > 65535)
                    continue;

                if (!pinnedFingerprints.Any(p => Fingerprint.Matches(reply.Fp, p)))
                {
                    log.LogWarning("Discovery: bỏ qua máy {Remote} tự xưng GV phòng {Room} nhưng vân tay không khớp.",
                        received.RemoteEndPoint.Address, roomId);
                    continue;
                }

                return new IPEndPoint(received.RemoteEndPoint.Address, reply.Port);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null; // hết thời gian chờ
        }
    }

    private const int SendBatch = 64;

    /// <summary>
    /// Dò GV theo student.json: (1) broadcast trong mạng LAN của máy này, kèm gói unicast tới máy GV lần trước;
    /// (2) chưa thấy thì gửi unicast tới từng địa chỉ trong <see cref="StudentConfig.DiscoveryRanges"/>, cho trường hợp
    /// máy GV ở Wi-Fi/mạng con khác mà broadcast không qua được router.
    /// </summary>
    /// <param name="broadcastTargets">Thay cho broadcast ở bước 1 (test). Null = <see cref="DefaultTargets"/>.</param>
    /// <param name="lastTeacher">Địa chỉ máy GV lần kết nối trước (nếu có): hỏi thẳng ngay ở bước 1.</param>
    public static async Task<IPEndPoint?> FindForConfigAsync(
        StudentConfig config,
        TimeSpan timeout,
        ILogger log,
        CancellationToken ct,
        IEnumerable<IPEndPoint>? broadcastTargets = null,
        IPAddress? bindAddress = null,
        IPAddress? lastTeacher = null)
    {
        var fingerprints = config.TrustedTeacherFingerprints();
        var first = (broadcastTargets ?? DefaultTargets(config.DiscoveryPort)).ToList();
        if (lastTeacher is not null)
            first.Add(new IPEndPoint(lastTeacher, config.DiscoveryPort));
        var found = await FindAsync(config.RoomId, fingerprints, config.DiscoveryPort, timeout, log, ct, first, bindAddress)
            .ConfigureAwait(false);
        if (found is not null) return found;

        var ranges = IpRanges.TryParse(config.DiscoveryRanges, out _);
        if (ranges is not { Count: > 0 }) return null;
        IReadOnlyList<Ipv4Subnet> local;
        try { local = Ipv4Subnet.Local(); }
        catch (NetworkInformationException) { local = []; }
        var hosts = IpRanges.Hosts(ranges, local).Select(ip => new IPEndPoint(ip, config.DiscoveryPort)).ToList();
        if (hosts.Count == 0) return null;
        log.LogDebug("Discovery: broadcast không thấy GV, dò {Count} địa chỉ trong dải {Ranges}.", hosts.Count, config.DiscoveryRanges);
        return await FindAsync(config.RoomId, fingerprints, config.DiscoveryPort, timeout, log, ct, hosts, bindAddress)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Windows báo "ICMP port unreachable" của một gói UDP đã gửi bằng lỗi ở lần nhận kế tiếp (WSAECONNRESET).
    /// Khi dò hàng nghìn địa chỉ, lỗi này làm vòng nhận quay liên tục: tắt đi (SIO_UDP_CONNRESET = false).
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
