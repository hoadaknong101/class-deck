using QLPM.Core.Admin;
using Xunit;

namespace QLPM.Tests;

internal sealed class FakeWebBackend : IWebPolicyBackend
{
    public List<string> Calls { get; } = [];
    public BrowserPolicy? Current { get; private set; }
    public void Apply(BrowserPolicy policy) { Calls.Add("apply"); Current = policy; }
    public void Clear() { Calls.Add("clear"); Current = null; }
}

internal sealed class FakeNetBackend : INetworkBackend
{
    public NetSnapshot Current = new("Ethernet", 7, true, "192.168.1.20", 24, "192.168.1.1", true, ["192.168.1.1"]);
    public List<string> Calls { get; } = [];
    public NetSnapshot? Snapshot(string? mac) => mac is null or "001122334455" ? Current : null;
    public void Apply(NetSnapshot adapter, NetConfigArgs args) { Calls.Add($"apply {args.IpMode} {args.Address} dns {args.DnsMode}"); }
    public void Restore(NetSnapshot snapshot) => Calls.Add($"restore dhcp={snapshot.Dhcp} {snapshot.Address}");
}

public class M3Tests : IDisposable
{
    private readonly TempDir _dir = new();
    private DateTimeOffset _now = new(2026, 12, 6, 8, 0, 0, TimeSpan.Zero);

    public void Dispose() => _dir.Dispose();

    private WebPolicyManager Manager(FakeWebBackend backend) => new(backend, _dir.File("state/web.json"), Log.Null, () => _now);

    [Theory]
    [InlineData("youtube.com", "youtube.com")]
    [InlineData("https://www.YouTube.com/watch?v=1", "www.youtube.com")]
    [InlineData("*.facebook.com", "facebook.com")]
    [InlineData("tiếngviệt.vn", "xn--tingvit-5t4cyc.vn")]
    [InlineData("example.com.", "example.com")]
    public void Domains_Are_Normalized(string input, string expected) => Assert.Equal(expected, DomainRules.Normalize(input));

    [Theory]
    [InlineData("")]
    [InlineData("localhost")]
    [InlineData("bad domain.com")]
    [InlineData("-x.com")]
    [InlineData("a\";rm.com")]
    [InlineData("javascript:alert(1)")]
    public void Bad_Domains_Are_Rejected(string input) => Assert.Null(DomainRules.Normalize(input));

    [Fact]
    public void Policy_Args_Validation()
    {
        Assert.Null(new WebPolicyArgs(WebModes.BlockAll).Validate());
        Assert.Equal("no-domains", new WebPolicyArgs(WebModes.Allowlist, []).Validate());
        Assert.Equal("bad-mode", new WebPolicyArgs("everything").Validate());
        Assert.Equal("bad-lease", new WebPolicyArgs(WebModes.BlockAll, LeaseSeconds: 5).Validate());
        Assert.StartsWith("bad-domain:", new WebPolicyArgs(WebModes.Blocklist, ["ok.com", "not a domain"]).Validate());
        Assert.Null(new PowerArgs(PowerActions.Restart, 30).Validate());
        Assert.Equal("bad-action", new PowerArgs("format").Validate());
        Assert.Equal("bad-delay", new PowerArgs(PowerActions.Shutdown, 9999).Validate());
    }

    [Fact]
    public void Modes_Map_To_Browser_Policy()
    {
        var block = BrowserPolicy.From(new WebPolicyArgs(WebModes.BlockAll));
        Assert.Equal(["*"], block.Blocklist);
        Assert.True(block.BlockInternetFirewall);

        var allow = BrowserPolicy.From(new WebPolicyArgs(WebModes.Allowlist, ["https://vnexpress.net/abc", "olm.vn"]));
        Assert.Equal(["*"], allow.Blocklist);
        Assert.Contains("vnexpress.net", allow.Allowlist);
        Assert.Contains("olm.vn", allow.Allowlist);
        Assert.False(allow.BlockInternetFirewall);

        var deny = BrowserPolicy.From(new WebPolicyArgs(WebModes.Blocklist, ["youtube.com"]));
        Assert.Equal(["youtube.com"], deny.Blocklist);
        Assert.Empty(deny.Allowlist);
    }

    [Fact]
    public void Lease_Expires_And_Clears_Policy()
    {
        var backend = new FakeWebBackend();
        var manager = Manager(backend);
        manager.Set(new WebPolicyArgs(WebModes.BlockAll, LeaseSeconds: 180));
        Assert.Equal(WebModes.BlockAll, manager.Mode);
        Assert.True(backend.Current!.BlockInternetFirewall);

        _now = _now.AddSeconds(120);
        Assert.False(manager.CheckExpiry());
        manager.Set(new WebPolicyArgs(WebModes.BlockAll, LeaseSeconds: 180)); // gia hạn: không áp lại
        Assert.Equal(["clear", "apply"], backend.Calls);

        _now = _now.AddSeconds(170);
        Assert.False(manager.CheckExpiry());
        _now = _now.AddSeconds(20);
        Assert.True(manager.CheckExpiry());
        Assert.Null(backend.Current);
        Assert.Equal(WebModes.Off, manager.Mode);
    }

    [Fact]
    public void Changing_Rules_Reapplies_And_Off_Clears()
    {
        var backend = new FakeWebBackend();
        var manager = Manager(backend);
        manager.Set(new WebPolicyArgs(WebModes.Blocklist, ["a.com"]));
        manager.Set(new WebPolicyArgs(WebModes.Blocklist, ["a.com", "b.com"]));
        Assert.Equal(["a.com", "b.com"], backend.Current!.Blocklist);
        manager.Set(new WebPolicyArgs(WebModes.Off));
        Assert.Null(backend.Current);
        Assert.Equal(WebModes.Off, manager.Mode);
    }

    [Fact]
    public void Restore_Reapplies_Unexpired_And_Clears_Expired_State()
    {
        var first = new FakeWebBackend();
        Manager(first).Set(new WebPolicyArgs(WebModes.Allowlist, ["olm.vn"], LeaseSeconds: 300));

        var afterReboot = new FakeWebBackend();
        var restored = Manager(afterReboot);
        restored.Restore();
        Assert.Equal(WebModes.Allowlist, restored.Mode);
        Assert.Contains("olm.vn", afterReboot.Current!.Allowlist);

        _now = _now.AddMinutes(10);
        var late = new FakeWebBackend();
        var expired = Manager(late);
        expired.Restore();
        Assert.Equal(WebModes.Off, expired.Mode);
        Assert.Equal(["clear"], late.Calls);
        Assert.False(File.Exists(_dir.File("state/web.json")));
    }

    [Fact]
    public void Net_Args_Validation()
    {
        Assert.Null(new NetConfigArgs(AddressModes.Static, "192.168.1.50", 24, "192.168.1.1").Validate());
        Assert.Equal("gateway-not-in-subnet", new NetConfigArgs(AddressModes.Static, "192.168.1.50", 24, "10.0.0.1").Validate());
        Assert.Equal("bad-address", new NetConfigArgs(AddressModes.Static, "127.0.0.1").Validate());
        Assert.Equal("bad-address", new NetConfigArgs(AddressModes.Static, "1.2.3").Validate());
        Assert.Equal("nothing-to-change", new NetConfigArgs(AddressModes.Keep).Validate());
        Assert.Equal("bad-dns", new NetConfigArgs(AddressModes.Keep, DnsMode: AddressModes.Static, Dns: []).Validate());
        Assert.Null(new NetConfigArgs(AddressModes.Keep, DnsMode: AddressModes.Static, Dns: ["8.8.8.8", "1.1.1.1"]).Validate());
        Assert.Equal("255.255.255.0", NetConfigArgs.PrefixToMask(24));
        Assert.Equal("255.255.240.0", NetConfigArgs.PrefixToMask(20));
    }

    [Fact]
    public void Unconfirmed_Network_Change_Is_Reverted_Confirmed_Is_Kept()
    {
        var backend = new FakeNetBackend();
        var manager = new NetConfigManager(backend, Log.Null, () => _now);
        Action? apply = null;
        var args = new NetConfigArgs(AddressModes.Static, "192.168.1.50", 24, "192.168.1.1", RevertSeconds: 60);

        manager.Begin(args, a => apply = a);
        Assert.Empty(backend.Calls); // trả kết quả trước, áp sau
        apply!();
        Assert.Equal(["apply static 192.168.1.50 dns keep"], backend.Calls);
        Assert.Throws<InvalidOperationException>(() => manager.Begin(args, a => { })); // một thay đổi một lúc

        _now = _now.AddSeconds(59);
        Assert.False(manager.CheckExpiry());
        _now = _now.AddSeconds(2);
        Assert.True(manager.CheckExpiry());
        Assert.Equal("restore dhcp=True 192.168.1.20", backend.Calls[^1]);
        Assert.False(manager.Confirm("anything"));

        manager.Begin(args with { IpMode = AddressModes.Dhcp }, a => a());
        Assert.True(manager.Confirm(manager.PendingChangeId!));
        _now = _now.AddMinutes(5);
        Assert.False(manager.CheckExpiry());
        Assert.DoesNotContain(backend.Calls.Skip(2), c => c.StartsWith("restore"));
    }
}
