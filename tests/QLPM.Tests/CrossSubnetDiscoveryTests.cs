using System.Net;
using QLPM.Core.Config;
using QLPM.Core.Discovery;

namespace QLPM.Tests;

/// <summary>Máy HS ở Wi-Fi/VLAN khác máy GV: broadcast không qua router, nên Agent hỏi thẳng IP GV và quét dải khai báo.</summary>
public class CrossSubnetDiscoveryTests
{
    private static StudentConfig Cfg(List<string>? hints = null, List<string>? nets = null) => new()
    {
        RoomId = "P1", TeacherFingerprint = new string('A', 64), DiscoveryPort = 47744, TeacherHints = hints, DiscoveryNetworks = nets,
    };

    [Fact]
    public void Quick_Targets_Ask_Known_Teacher_Ips_Before_Broadcast()
    {
        var targets = DiscoveryPlan.QuickTargets(Cfg(["10.20.0.5", "may-gv"]), IPAddress.Parse("10.30.0.9"),
            host => host == "may-gv" ? [IPAddress.Parse("10.20.0.6")] : []);
        Assert.Equal(["10.30.0.9", "10.20.0.5", "10.20.0.6"], targets.Take(3).Select(t => t.Address.ToString()));
        Assert.All(targets, t => Assert.Equal(47744, t.Port));
        Assert.Contains(targets, t => t.Address.Equals(IPAddress.Broadcast));
        Assert.Equal(targets.Count, targets.Select(t => t.Address).Distinct().Count());
    }

    [Fact]
    public void Unresolvable_Hint_Is_Skipped()
    {
        var targets = DiscoveryPlan.QuickTargets(Cfg(["khong-co-may-nay"]), null, _ => throw new System.Net.Sockets.SocketException());
        Assert.Contains(targets, t => t.Address.Equals(IPAddress.Broadcast));
    }

    [Fact]
    public void Sweep_Lists_Hosts_Of_Declared_Networks_With_Cap()
    {
        var sweep = DiscoveryPlan.SweepTargets(Cfg(nets: ["192.168.1.0/24", "192.168.1.128/25", "10.0.0.7"]));
        Assert.Equal(254 + 1, sweep.Count); // /25 nằm trong /24 → không lặp; IP lẻ = 1 địa chỉ
        Assert.Equal("192.168.1.1", sweep[0].Address.ToString());
        Assert.DoesNotContain(sweep, t => t.Address.ToString() is "192.168.1.0" or "192.168.1.255");

        var big = DiscoveryPlan.SweepTargets(Cfg(nets: ["10.0.0.0/16"]));
        Assert.Equal(DiscoveryPlan.MaxSweepAddresses, big.Count);
    }

    [Theory]
    [InlineData("192.168.0.0/22", true)]
    [InlineData("192.168.3.77/22", true)] // chuẩn hóa về 192.168.0.0
    [InlineData("10.0.0.0/8", false)]     // quá rộng (tiền tố < 16)
    [InlineData("abc/24", false)]
    [InlineData("::1/128", false)]
    public void Cidr_Parsing(string text, bool ok)
    {
        Assert.Equal(ok, DiscoveryPlan.TryParseCidr(text, out var net, out _));
        if (ok) Assert.Equal(0xC0A80000u, net);
    }

    [Fact]
    public void Config_Validation_Limits_Hints_And_Networks()
    {
        Assert.Empty(Cfg(["192.168.1.10"], ["192.168.0.0/22"]).Validate());
        Assert.NotEmpty(Cfg(nets: ["192.168.0.0/22", "192.168.4.0/22", "192.168.8.0/22", "192.168.12.0/22", "192.168.16.0/24"]).Validate());
        Assert.NotEmpty(Cfg(nets: ["10.0.0.0/8"]).Validate());
        Assert.NotEmpty(Cfg(["a b"]).Validate());
    }

    [Fact]
    public void Exported_Fields_Roundtrip_And_Old_Files_Still_Load()
    {
        using var dir = new TempDir();
        Cfg(["192.168.1.10"], ["192.168.0.0/22"]).Save(dir.File("s.json"));
        var back = StudentConfig.Load(dir.File("s.json"));
        Assert.Equal(["192.168.1.10"], back.TeacherHints!);
        Assert.Equal(["192.168.0.0/22"], back.DiscoveryNetworks!);
        File.WriteAllText(dir.File("old.json"), $$"""{"roomId":"P1","teacherFingerprint":"{{new string('b', 64)}}"}""");
        Assert.Null(StudentConfig.Load(dir.File("old.json")).TeacherHints);
    }

    [Fact]
    public async Task Agent_Finds_Teacher_Through_Unicast_Hint()
    {
        using var identity = QLPM.Core.Security.TeacherIdentity.CreateEphemeral();
        using var responder = new TeacherDiscoveryResponder(IPAddress.Loopback, 0, () => new DiscoveryPacket
        {
            T = DiscoveryPacket.TeacherType, Room = "P1", Port = 47743, Fp = identity.Fingerprint, Name = "GV",
        }, Log.Null);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var run = responder.RunAsync(cts.Token);

        var cfg = new StudentConfig { RoomId = "P1", TeacherFingerprint = identity.Fingerprint, DiscoveryPort = responder.LocalPort, TeacherHints = ["127.0.0.1"] };
        // Chỉ gửi tới gợi ý (bỏ broadcast) để chắc là tìm được nhờ unicast.
        var targets = DiscoveryPlan.QuickTargets(cfg, null).Where(t => t.Address.Equals(IPAddress.Loopback)).ToList();
        var found = await TeacherDiscovery.FindAsync("P1", identity.Fingerprint, cfg.DiscoveryPort, TimeSpan.FromSeconds(3), Log.Null, cts.Token, targets);
        Assert.Equal(new IPEndPoint(IPAddress.Loopback, 47743), found);
        cts.Cancel();
        await run;
    }
}
