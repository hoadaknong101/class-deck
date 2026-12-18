using System.Net;
using QLPM.Core.Agent;
using QLPM.Core.Audit;
using QLPM.Core.Config;
using QLPM.Core.Discovery;
using QLPM.Core.Net;
using QLPM.Core.Security;
using QLPM.Core.Teacher;

namespace QLPM.Tests;

/// <summary>
/// Máy HS và máy GV ở hai Wi-Fi/mạng con khác nhau: broadcast không tới, Agent hỏi thẳng từng địa chỉ trong dải IP.
/// Chạy trên loopback: "broadcast" trỏ vào cổng không ai nghe, dải IP chứa 127.0.0.1 nơi Console đang nghe.
/// </summary>
public class DiscoveryRangeTests : IAsyncLifetime
{
    private const string Room = "PHONG-WIFI";
    private readonly TempDir _dir = new();
    private readonly TeacherIdentity _identity = TeacherIdentity.CreateEphemeral();
    private readonly CancellationTokenSource _cts = new();
    private TeacherServer _server = null!;

    /// <summary>Đích "broadcast" không có ai trả lời: giả lập broadcast không qua được router.</summary>
    private static readonly IPEndPoint[] Nowhere = [new(IPAddress.Loopback, 9)];

    public Task InitializeAsync()
    {
        _server = new TeacherServer(_identity, new TeacherSettings
        {
            RoomId = Room,
            TeacherName = "GV-WIFI",
            ListenAddress = "127.0.0.1",
            TlsPort = 0,
            DiscoveryPort = 0,
            HeartbeatSeconds = 1,
        }, new AuditLog(_dir.File("audit.jsonl")), Log.Null);
        _server.Start();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _cts.Cancel();
        await _server.DisposeAsync();
        _identity.Dispose();
        _dir.Dispose();
    }

    private StudentConfig Config(string? ranges) => new()
    {
        RoomId = Room,
        TeacherFingerprint = _identity.Fingerprint,
        TeacherPort = _server.TlsPort,
        DiscoveryPort = _server.DiscoveryPort,
        DiscoveryRanges = ranges,
    };

    [Theory]
    [InlineData("192.168.1.0/24", "192.168.1.1-192.168.1.254", 254)]
    [InlineData("192.168.2.10-192.168.2.60", "192.168.2.10-192.168.2.60", 51)]
    [InlineData("192.168.3.10-60", "192.168.3.10-192.168.3.60", 51)]
    [InlineData("10.0.0.7", "10.0.0.7", 1)]
    [InlineData(" 192.168.1.0/24; 192.168.2.0/24 ,10.1.0.0/22 ", "192.168.1.1-192.168.1.254, 192.168.2.1-192.168.2.254, 10.1.0.1-10.1.3.254", 254 + 254 + 1022)]
    [InlineData("", "", 0)]
    public void Ranges_Parse_And_Normalize(string text, string normalized, int count)
    {
        var ranges = IpRanges.TryParse(text, out var error);
        Assert.Null(error);
        Assert.NotNull(ranges);
        Assert.Equal(count, ranges!.Sum(r => r.Count));
        Assert.Equal(normalized, IpRanges.Normalize(text));
    }

    [Theory]
    [InlineData("192.168.0.0/16")]          // quá lớn
    [InlineData("10.0.0.0/19")]             // 8192 địa chỉ
    [InlineData("10.0.0.0/20, 10.1.0.1-10.1.0.9")]   // 4094 + 9: tổng vượt 4096
    [InlineData("192.168.1")]
    [InlineData("192.168.1.300")]
    [InlineData("192.168.1.60-10")]
    [InlineData("may-gv.local")]
    [InlineData("192.168.1.0/33")]
    public void Bad_Ranges_Are_Refused(string text)
    {
        Assert.Null(IpRanges.TryParse(text, out var error));
        Assert.False(string.IsNullOrEmpty(error));
        var cfg = Config(text);
        Assert.Contains(cfg.Validate(), e => e.StartsWith("discoveryRanges"));
    }

    [Fact]
    public void Hosts_Skip_Local_Network_And_Duplicates()
    {
        var ranges = IpRanges.TryParse("192.168.1.0/24, 192.168.2.1-192.168.2.3, 192.168.2.2", out _)!;
        var local = new[] { Ipv4Subnet.Of(IPAddress.Parse("192.168.1.20"), 24) };
        var hosts = IpRanges.Hosts(ranges, local).Select(a => a.ToString()).ToList();
        Assert.Equal(["192.168.2.1", "192.168.2.2", "192.168.2.3"], hosts);
    }

    [Fact]
    public void Teacher_Default_Ranges_Are_Valid()
    {
        string auto = IpRanges.ForThisMachine();
        Assert.NotNull(IpRanges.TryParse(auto, out var error));
        Assert.Null(error);
    }

    [Fact]
    public void Student_Config_Keeps_Ranges_On_Save_And_Load()
    {
        var cfg = Config("192.168.1.0/24, 192.168.2.0/24");
        string path = _dir.File("student.json");
        cfg.Save(path);
        Assert.Contains("\"discoveryRanges\"", File.ReadAllText(path));
        Assert.Equal("192.168.1.0/24, 192.168.2.0/24", StudentConfig.Load(path).DiscoveryRanges);
        Assert.Empty(StudentConfig.Load(path).Validate());
    }

    [Fact]
    public async Task Broadcast_Fails_Then_Range_Scan_Finds_Teacher()
    {
        // Không có dải: không tìm thấy.
        var none = await TeacherDiscovery.FindForConfigAsync(Config(null), TimeSpan.FromMilliseconds(500), Log.Null, default,
            Nowhere, IPAddress.Loopback);
        Assert.Null(none);

        // 200 địa chỉ (nhiều đợt gửi, phần lớn không ai nghe: ICMP unreachable không được làm hỏng vòng nhận).
        var found = await TeacherDiscovery.FindForConfigAsync(Config("127.0.0.1-127.0.0.200"), TimeSpan.FromSeconds(2), Log.Null, default,
            Nowhere, IPAddress.Loopback);
        Assert.NotNull(found);
        Assert.Equal(IPAddress.Loopback, found!.Address);
        Assert.Equal(_server.TlsPort, found.Port);
    }

    [Fact]
    public async Task Last_Known_Teacher_Is_Asked_Directly()
    {
        var found = await TeacherDiscovery.FindForConfigAsync(Config(null), TimeSpan.FromSeconds(2), Log.Null, default,
            Nowhere, IPAddress.Loopback, lastTeacher: IPAddress.Loopback);
        Assert.Equal(_server.TlsPort, found?.Port);
    }

    [Fact]
    public async Task Range_Scan_Ignores_Teacher_With_Wrong_Fingerprint()
    {
        var cfg = Config("127.0.0.1");
        using var other = TeacherIdentity.CreateEphemeral();
        cfg.TeacherFingerprint = other.Fingerprint;
        var found = await TeacherDiscovery.FindForConfigAsync(cfg, TimeSpan.FromMilliseconds(700), Log.Null, default,
            Nowhere, IPAddress.Loopback);
        Assert.Null(found);
    }

    [Fact]
    public async Task Agent_In_Other_Wifi_Connects_Through_Range()
    {
        var agent = new AgentClient(new AgentOptions
        {
            Config = Config("127.0.0.1-127.0.0.20"),
            MachineName = "PC-WIFI2",
            UserName = "HS\\hocsinh",
            HelperPipeName = "QLPM.Test." + Guid.NewGuid().ToString("N"),
            DiscoveryTimeout = TimeSpan.FromSeconds(1),
            DiscoveryTargets = Nowhere,
            DiscoveryBindAddress = IPAddress.Loopback,
            AssignmentRoot = _dir.File("bai-tap"),
            LessonRoot = _dir.File("lessons"),
            TeacherFilesRoot = _dir.File("tep-gv"),
        }, Log.Null);
        _ = Task.Run(() => agent.RunAsync(_cts.Token));
        await Wait.UntilAsync(() => _server.Students.Any(s => s.MachineName == "PC-WIFI2" && s.Online), TimeSpan.FromSeconds(15),
            "Agent ở Wi-Fi khác kết nối qua dải IP");
    }
}
