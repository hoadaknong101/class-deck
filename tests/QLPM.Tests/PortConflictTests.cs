using System.Net;
using System.Net.Sockets;
using QLPM.Core.Audit;
using QLPM.Core.Config;
using QLPM.Core.Net;
using QLPM.Core.Protocol;
using QLPM.Core.Security;
using QLPM.Core.Teacher;

namespace QLPM.Tests;

/// <summary>Console gặp cổng đã bị chương trình khác giữ: báo rõ, không chen vào, không để cổng mở dở.</summary>
public class PortConflictTests
{
    [Fact]
    public void Default_Ports_Avoid_Other_Classroom_App()
    {
        // NetClass/PN.ClassControl nghe TCP 7443 (student.json của họ) → QLPM không được trùng.
        Assert.NotEqual(7443, ProtocolConstants.DefaultTlsPort);
        Assert.NotEqual(ProtocolConstants.LegacyDiscoveryPort, ProtocolConstants.DefaultDiscoveryPort);
        Assert.NotEqual(ProtocolConstants.LegacyMulticastPort, new TeacherSettings().MulticastPort);
        // Dưới dải cổng động của Windows (49152+), nơi hệ điều hành cấp cổng tạm cho kết nối ra.
        Assert.All(new[] { ProtocolConstants.DefaultTlsPort, ProtocolConstants.DefaultDiscoveryPort, ProtocolConstants.DefaultMulticastPort },
            p => Assert.InRange(p, 1024, 49151));
    }

    [Fact]
    public void Tcp_Port_Taken_By_Another_Program_Gives_Clear_Error()
    {
        using var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();
        var port = ((IPEndPoint)other.LocalEndpoint).Port;

        using var dir = new TempDir();
        using var identity = TeacherIdentity.CreateEphemeral();
        var server = new TeacherServer(identity, new TeacherSettings
        {
            RoomId = "P1", ListenAddress = "127.0.0.1", TlsPort = port, DiscoveryPort = 0,
        }, new AuditLog(dir.File("audit.jsonl")), Log.Null);

        var ex = Assert.Throws<PortUnavailableException>(server.Start);
        Assert.Equal(ProtocolType.Tcp, ex.Protocol);
        Assert.Equal(port, ex.Port);
        Assert.Contains($"TCP {port}", ex.Message);
        Assert.Contains("tlsPort", ex.Message);
    }

    [Fact]
    public void Udp_Port_Taken_Releases_Tcp_Port_And_Gives_Clear_Error()
    {
        using var other = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var udpPort = ((IPEndPoint)other.Client.LocalEndPoint!).Port;
        int tcpPort;
        using (var probe = new TcpListener(IPAddress.Loopback, 0)) { probe.Start(); tcpPort = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop(); }

        using var dir = new TempDir();
        using var identity = TeacherIdentity.CreateEphemeral();
        var server = new TeacherServer(identity, new TeacherSettings
        {
            RoomId = "P1", ListenAddress = "127.0.0.1", TlsPort = tcpPort, DiscoveryPort = udpPort,
        }, new AuditLog(dir.File("audit.jsonl")), Log.Null);

        var ex = Assert.Throws<PortUnavailableException>(server.Start);
        Assert.Equal(ProtocolType.Udp, ex.Protocol);
        Assert.Contains("discoveryPort", ex.Message);

        // TCP đã mở trước đó phải được đóng lại, để GV đổi cổng UDP rồi mở phòng lại được ngay.
        using var again = new TcpListener(IPAddress.Loopback, tcpPort);
        again.Start();
    }

    [Fact]
    public void Other_Program_Cannot_Take_Port_On_Specific_Ip_While_Console_Listens()
    {
        // Triệu chứng Andy gặp: QLPM đang chạy, mở NetClass (cùng cổng) thì QLPM mất máy HS.
        using var dir = new TempDir();
        using var identity = TeacherIdentity.CreateEphemeral();
        var server = new TeacherServer(identity, new TeacherSettings
        {
            RoomId = "P1", ListenAddress = "0.0.0.0", TlsPort = 0, DiscoveryPort = 0,
        }, new AuditLog(dir.File("audit.jsonl")), Log.Null);
        server.Start();
        try
        {
            var intruder = new TcpListener(IPAddress.Loopback, server.TlsPort);
            Assert.Throws<SocketException>(() => intruder.Start());
            intruder.Stop();
        }
        finally
        {
            server.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    [Fact]
    public void Message_Names_The_Program_Or_Reserved_Range()
    {
        var err = new SocketException((int)SocketError.AddressAlreadyInUse);
        var msg = PortDiagnostics.Explain(ProtocolType.Tcp, 7443, err, "tlsPort", [new PortOwner(4321, "NetClass.Teacher", null)]);
        Assert.Contains("NetClass.Teacher (PID 4321)", msg);
        Assert.Contains("không chiếm cổng", msg);

        var self = PortDiagnostics.Explain(ProtocolType.Tcp, 47743, err, "tlsPort", [new PortOwner(4321, "QLPM.Console", null)]);
        Assert.Contains("QLPM Console khác", self);

        var reserved = PortDiagnostics.Explain(ProtocolType.Udp, 50010, err, "discoveryPort", [], (50000, 50059));
        Assert.Contains("50000–50059", reserved);
    }

    [Fact]
    public void Netsh_Excluded_Ranges_Are_Parsed()
    {
        const string output = """

            Protocol tcp Port Exclusion Ranges

            Start Port    End Port
            ----------    --------
                  5357        5357
                 50000       50059     *

            * - Administered port exclusions.
            """;
        Assert.Equal([(5357, 5357), (50000, 50059)], PortDiagnostics.ParseExcludedRanges(output).ToList());
    }
}
