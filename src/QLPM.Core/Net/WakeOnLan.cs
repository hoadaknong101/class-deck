using System.Globalization;
using System.Net;
using System.Net.Sockets;
using QLPM.Core.Discovery;

namespace QLPM.Core.Net;

/// <summary>
/// Gửi magic packet: 6 byte 0xFF rồi 16 lần MAC. Không xác thực được (bản chất WOL), và không qua router/VLAN
/// nếu không có wake-proxy (M5).
/// </summary>
public static class WakeOnLan
{
    public const int DefaultPort = 9;

    public static bool TryParseMac(string? text, out byte[] mac)
    {
        mac = [];
        if (string.IsNullOrWhiteSpace(text)) return false;
        string hex = new(text.Where(Uri.IsHexDigit).ToArray());
        if (hex.Length != 12 || text.Count(c => !Uri.IsHexDigit(c) && c is not (':' or '-' or '.' or ' ')) > 0) return false;
        mac = Enumerable.Range(0, 6).Select(i => byte.Parse(hex.AsSpan(i * 2, 2), NumberStyles.HexNumber)).ToArray();
        return mac.Any(b => b != 0) && mac.Any(b => b != 0xFF);
    }

    public static string FormatMac(ReadOnlySpan<byte> mac) => string.Join(':', mac.ToArray().Select(b => b.ToString("X2")));

    public static byte[] BuildMagicPacket(ReadOnlySpan<byte> mac)
    {
        if (mac.Length != 6) throw new ArgumentException("MAC phải có 6 byte.", nameof(mac));
        var packet = new byte[102];
        packet.AsSpan(0, 6).Fill(0xFF);
        for (int i = 0; i < 16; i++) mac.CopyTo(packet.AsSpan(6 + i * 6));
        return packet;
    }

    /// <summary>Gửi gói đánh thức cho các MAC tới các địa chỉ broadcast. Trả về số gói đã gửi được.</summary>
    public static async Task<int> SendAsync(IEnumerable<string> macs, IEnumerable<IPEndPoint>? targets = null, CancellationToken ct = default)
    {
        var targetList = (targets ?? DefaultTargets(DefaultPort)).ToList();
        using var udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        int sent = 0;
        foreach (string text in macs)
        {
            if (!TryParseMac(text, out var mac)) continue;
            byte[] packet = BuildMagicPacket(mac);
            foreach (var target in targetList)
            {
                try
                {
                    await udp.SendAsync(packet, target, ct).ConfigureAwait(false);
                    sent++;
                }
                catch (SocketException)
                {
                    // card mạng/đích không gửi được, thử đích khác
                }
            }
        }
        return sent;
    }

    /// <summary>Broadcast toàn mạng + broadcast có hướng của từng card (không gồm loopback).</summary>
    public static IEnumerable<IPEndPoint> DefaultTargets(int port) =>
        TeacherDiscovery.DefaultTargets(port).Where(t => !IPAddress.IsLoopback(t.Address));
}
