using System.Net;
using QLPM.Core.Agent;
using QLPM.Core.Audit;
using QLPM.Core.Config;
using QLPM.Core.Discovery;
using QLPM.Core.Security;
using QLPM.Core.Teacher;

namespace QLPM.Tests;

/// <summary>
/// Cài máy HS chỉ với tên phòng (không có student.json): liệt kê phòng ("*"), ghép đôi lần đầu với máy GV duy nhất của
/// phòng, từ chối khi trùng tên phòng, Helper từ chối lệnh khi chưa ghép, Agent chờ rồi nhận vân tay Helper ghi.
/// Mọi thứ chạy trên loopback.
/// </summary>
public class PairingTests : IAsyncLifetime
{
    private readonly TempDir _dir = new();
    private readonly List<(TeacherServer Server, TeacherIdentity Identity)> _teachers = [];
    private readonly CancellationTokenSource _cts = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        _cts.Cancel();
        foreach (var (server, identity) in _teachers)
        {
            await server.DisposeAsync();
            identity.Dispose();
        }
        _dir.Dispose();
    }

    private (TeacherServer Server, TeacherIdentity Identity) StartTeacher(string room, string name)
    {
        var identity = TeacherIdentity.CreateEphemeral(name);
        var server = new TeacherServer(identity, new TeacherSettings
        {
            RoomId = room, TeacherName = name, ListenAddress = "127.0.0.1", TlsPort = 0, DiscoveryPort = 0, HeartbeatSeconds = 1,
        }, new AuditLog(_dir.File($"audit-{name}.jsonl")), Log.Null);
        server.Start();
        _teachers.Add((server, identity));
        return (server, identity);
    }

    private static IPEndPoint Lo(TeacherServer s) => new(IPAddress.Loopback, s.DiscoveryPort);

    private static StudentConfig Unpaired(string room, TeacherServer s) => new()
    {
        RoomId = room, TeacherFingerprint = "", TeacherPort = s.TlsPort, DiscoveryPort = s.DiscoveryPort,
    };

    private static TeacherPairing Pairing(params TeacherServer[] servers) => new()
    {
        Targets = servers.Select(Lo).ToList(),
        BindAddress = IPAddress.Loopback,
        OwnAddresses = new HashSet<IPAddress>(),
        AllowLoopback = true,
        RoundTimeout = TimeSpan.FromMilliseconds(600),
        PauseBetweenRounds = TimeSpan.FromMilliseconds(100),
    };

    [Fact]
    public void Unpaired_Config_Is_Valid_But_Trusts_No_One()
    {
        var cfg = new StudentConfig { RoomId = "PHONG-TIN-1", TeacherFingerprint = "" };
        Assert.Empty(cfg.Validate());
        Assert.False(cfg.IsPaired);
        Assert.Empty(cfg.TrustedTeacherFingerprints());

        // Helper dùng danh sách này để kiểm chữ ký: chưa ghép thì mọi lệnh đều bị từ chối.
        using var teacher = TeacherIdentity.CreateEphemeral("gv");
        var verdict = new CommandVerifier(cfg.TrustedTeacherFingerprints(), "PHONG-TIN-1", "PC01", new ReplayCache())
            .Verify(teacher.Signer.Sign(teacher.Signer.CreateBody(CommandTypes.HelperStatus, "PHONG-TIN-1", "PC01")));
        Assert.False(verdict.Ok);

        Assert.Contains(new StudentConfig { RoomId = "P1", TeacherFingerprint = "123" }.Validate(), e => e.StartsWith("teacherFingerprint"));
    }

    [Fact]
    public async Task Star_Lists_Every_Open_Room()
    {
        var a = StartTeacher("PHONG-TIN-1", "GV-A");
        var b = StartTeacher("PHONG-TIN-2", "GV-B");
        var rooms = await TeacherDiscovery.CollectAsync(DiscoveryPacket.AnyRoom, 0, TimeSpan.FromMilliseconds(800), Log.Null, default,
            [Lo(a.Server), Lo(b.Server)], IPAddress.Loopback);
        Assert.Equal(["PHONG-TIN-1", "PHONG-TIN-2"], rooms.Select(r => r.Room).Order());
        var ra = rooms.Single(r => r.Room == "PHONG-TIN-1");
        Assert.Equal("GV-A", ra.Name);
        Assert.Equal(a.Identity.Fingerprint, ra.Fingerprint);
        Assert.Equal(a.Server.TlsPort, ra.Port);

        // Hỏi đúng tên phòng thì Console phòng khác im lặng.
        var only = await TeacherDiscovery.CollectAsync("PHONG-TIN-2", 0, TimeSpan.FromMilliseconds(800), Log.Null, default,
            [Lo(a.Server), Lo(b.Server)], IPAddress.Loopback);
        Assert.Equal("GV-B", Assert.Single(only).Name);
    }

    [Fact]
    public async Task Pairs_With_The_Only_Teacher_Of_The_Room_After_Proving_Its_Key()
    {
        var a = StartTeacher("PHONG-TIN-1", "GV-A");
        var other = StartTeacher("PHONG-KHAC", "GV-B");
        var cfg = Unpaired("PHONG-TIN-1", a.Server);

        var result = await Pairing(a.Server, other.Server).TryPairAsync(cfg, Log.Null, default);
        Assert.Equal(PairingResult.Paired, result.Status);
        Assert.Equal(a.Identity.Fingerprint, result.Teacher!.Fingerprint);

        Assert.Null(TeacherPairing.Apply(cfg, "PHONG-TIN-1", result.Teacher));
        Assert.True(cfg.IsPaired);
        Assert.Equal(a.Identity.Fingerprint, cfg.TeacherFingerprint);
        Assert.Equal("127.0.0.1", cfg.TeacherHints![0]);
        // Đã ghép thì không ghép lại (đổi khóa chỉ bằng lệnh đã ký).
        Assert.Equal("already-paired", TeacherPairing.Apply(cfg, "PHONG-TIN-1", result.Teacher));
    }

    [Fact]
    public async Task Refuses_When_Two_Teachers_Claim_The_Same_Room()
    {
        var a = StartTeacher("PHONG-1", "GV-A");
        var b = StartTeacher("PHONG-1", "GV-B");
        var result = await Pairing(a.Server, b.Server).TryPairAsync(Unpaired("PHONG-1", a.Server), Log.Null, default);
        Assert.Equal(PairingResult.Ambiguous, result.Status);
        Assert.Null(result.Teacher);
        Assert.Equal(2, result.Seen.Select(s => s.Fingerprint).Distinct().Count());
    }

    [Fact]
    public async Task Refuses_Console_On_This_Machine_And_Unproven_Keys()
    {
        var a = StartTeacher("PHONG-TIN-1", "GV-A");
        var cfg = Unpaired("PHONG-TIN-1", a.Server);

        // Console trên chính máy HS (loopback / địa chỉ của máy): không bao giờ ghép.
        var self = await new TeacherPairing
        {
            Targets = [Lo(a.Server)], BindAddress = IPAddress.Loopback, RoundTimeout = TimeSpan.FromMilliseconds(500),
        }.TryPairAsync(cfg, Log.Null, default);
        Assert.Equal(PairingResult.NotFound, self.Status);

        // Máy trả lời không chứng minh được khóa (TLS ra khóa khác) thì không ghép.
        var unproven = await new TeacherPairing
        {
            Targets = [Lo(a.Server)], BindAddress = IPAddress.Loopback, OwnAddresses = new HashSet<IPAddress>(), AllowLoopback = true,
            RoundTimeout = TimeSpan.FromMilliseconds(500), PauseBetweenRounds = TimeSpan.Zero,
            ProveKey = (_, _) => Task.FromResult(false),
        }.TryPairAsync(cfg, Log.Null, default);
        Assert.Equal(PairingResult.ProofFailed, unproven.Status);
        Assert.False(cfg.IsPaired);
    }

    [Fact]
    public async Task Real_Tls_Proof_Rejects_A_Claimed_Fingerprint_That_Is_Not_The_Servers()
    {
        var a = StartTeacher("PHONG-TIN-1", "GV-A");
        using var liar = TeacherIdentity.CreateEphemeral("gia");
        var claimed = new TeacherAnnouncement("PHONG-TIN-1", "GV-GIA", liar.Fingerprint, IPAddress.Loopback, a.Server.TlsPort);
        Assert.False(await TeacherPairing.ProveKeyAsync(claimed, default));
        var honest = claimed with { Fingerprint = a.Identity.Fingerprint };
        Assert.True(await TeacherPairing.ProveKeyAsync(honest, default));
    }

    [Fact]
    public async Task Unpaired_Agent_Waits_Then_Connects_Once_Helper_Writes_The_Key()
    {
        var a = StartTeacher("PHONG-TIN-1", "GV-A");
        var cfg = Unpaired("PHONG-TIN-1", a.Server);
        StudentConfig? onDisk = null;
        var agent = new AgentClient(new AgentOptions
        {
            Config = cfg,
            ReloadConfig = () => onDisk,
            MachineName = "PC-MOI",
            UserName = "HS\\hocsinh",
            HelperPipeName = "QLPM.Test." + Guid.NewGuid().ToString("N"),
            DiscoveryTimeout = TimeSpan.FromMilliseconds(500),
            MaxBackoff = TimeSpan.FromSeconds(1),
            DiscoveryTargets = [Lo(a.Server)],
            DiscoveryBindAddress = IPAddress.Loopback,
            AssignmentRoot = _dir.File("bai-tap"),
            LessonRoot = _dir.File("lessons"),
            TeacherFilesRoot = _dir.File("tep-gv"),
        }, Log.Null);
        _ = Task.Run(() => agent.RunAsync(_cts.Token));

        await Task.Delay(1500);
        Assert.DoesNotContain(a.Server.Students, s => s.MachineName == "PC-MOI"); // chưa ghép: không tự tin Console nào

        var paired = Unpaired("PHONG-TIN-1", a.Server);
        paired.TeacherFingerprint = a.Identity.Fingerprint; // Helper ghép xong, ghi file
        onDisk = paired;
        await Wait.UntilAsync(() => a.Server.Students.Any(s => s.MachineName == "PC-MOI"), TimeSpan.FromSeconds(15), "Agent kết nối sau khi ghép");

        // Lệnh ký bằng khóa GV vừa ghép phải được nhận (trước đây bộ kiểm lệnh vẫn giữ danh sách khóa rỗng lúc chưa ghép:
        // kết nối được nhưng mọi lệnh bị từ chối, ô máy mãi "Chờ ảnh màn hình").
        var ping = await a.Server.SendCommandAsync("PC-MOI", CommandTypes.AgentPing, timeout: TimeSpan.FromSeconds(10));
        Assert.True(ping.Ok, ping.Error);
    }

    [Fact]
    public void Default_Sweep_Covers_Neighbour_Networks_But_Not_Own_Lan()
    {
        var local = new List<(IPAddress, int)> { (IPAddress.Parse("192.168.1.20"), 24) };
        var cfg = new StudentConfig { RoomId = "P1", DiscoveryPort = 47744 };
        var sweep = DiscoveryPlan.SweepTargets(cfg, local).Select(t => t.Address.ToString()).ToList();
        Assert.Contains("192.168.0.5", sweep);
        Assert.Contains("192.168.3.200", sweep);
        Assert.DoesNotContain(sweep, a => a.StartsWith("192.168.1."));
        Assert.DoesNotContain("192.168.4.1", sweep);

        // Khai báo dải thì dùng dải đó, vẫn bỏ mạng của máy này.
        cfg.DiscoveryNetworks = ["192.168.1.0/23"];
        sweep = DiscoveryPlan.SweepTargets(cfg, local).Select(t => t.Address.ToString()).ToList();
        Assert.All(sweep, a => Assert.StartsWith("192.168.0.", a));
    }
}
