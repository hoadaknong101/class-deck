using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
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
