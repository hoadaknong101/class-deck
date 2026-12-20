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
        // Độc quyền: chương trình khác không chen vào nghe lén/giành gói dò phòng ở cổng này,
        // và nếu cổng đã có người giữ thì Bind lỗi ngay (không âm thầm chia cổng).
        _udp = new UdpClient(bindAddress.AddressFamily);
        try
        {
            _udp.ExclusiveAddressUse = true;
            _udp.Client.Bind(new IPEndPoint(bindAddress, port));
        }
        catch
        {
            _udp.Dispose();
            throw;
        }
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
            // "*": trình cài máy HS hỏi "có những phòng nào" để HS chỉ cần chọn tên phòng. Trả lời chỉ chứa thông tin
            // công khai (tên phòng, tên máy GV, vân tay khóa công khai, cổng).
            if (request.Room != DiscoveryPacket.AnyRoom &&
                !string.Equals(request.Room, reply.Room, StringComparison.OrdinalIgnoreCase)) continue;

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
