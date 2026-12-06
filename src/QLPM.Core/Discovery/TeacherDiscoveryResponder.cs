using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace QLPM.Core.Discovery;

/// <summary>Chạy ở Console: nghe UDP, trả lời Agent hỏi đúng tên phòng.</summary>
public sealed class TeacherDiscoveryResponder : IDisposable
{
    private readonly UdpClient _udp;
    private readonly Func<DiscoveryPacket> _replyFactory;
    private readonly ILogger _log;

    public TeacherDiscoveryResponder(IPAddress bindAddress, int port, Func<DiscoveryPacket> replyFactory, ILogger log)
    {
        _replyFactory = replyFactory;
        _log = log;
        _udp = new UdpClient(new IPEndPoint(bindAddress, port));
    }

    public int LocalPort => ((IPEndPoint)_udp.Client.LocalEndPoint!).Port;

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            UdpReceiveResult received;
            try
            {
                received = await _udp.ReceiveAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException ex)
            {
                // ICMP port unreachable từ lần gửi trước có thể làm ReceiveAsync lỗi; bỏ qua.
                _log.LogDebug("Discovery: lỗi socket {Code}", ex.SocketErrorCode);
                continue;
            }

            var request = DiscoveryPacket.TryParse(received.Buffer);
            if (request is not { T: DiscoveryPacket.DiscoverType }) continue;

            var reply = _replyFactory();
            if (!string.Equals(request.Room, reply.Room, StringComparison.OrdinalIgnoreCase)) continue;

            try
            {
                await _udp.SendAsync(reply.ToBytes(), received.RemoteEndPoint, ct).ConfigureAwait(false);
                _log.LogDebug("Discovery: trả lời {Remote}", received.RemoteEndPoint);
            }
            catch (SocketException ex)
            {
                _log.LogDebug("Discovery: không gửi được tới {Remote}: {Code}", received.RemoteEndPoint, ex.SocketErrorCode);
            }
        }
    }

    public void Dispose() => _udp.Dispose();
}
