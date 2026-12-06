using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QLPM.Core.Protocol;
using QLPM.Core.Security;

namespace QLPM.Tests;

public class CommandSecurityTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);
    private readonly ECDsa _teacherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly FakeTime _time = new(T0);
    private readonly CommandSigner _signer;

    public CommandSecurityTests() => _signer = new CommandSigner(_teacherKey, _time);

    public void Dispose() => _teacherKey.Dispose();

    private CommandVerifier Verifier(string? fp = null, string machine = "PC01", ReplayCache? cache = null) =>
        new(fp ?? _signer.Fingerprint, "PHONG-1", machine, cache ?? new ReplayCache(), _time);

    private SignedCommand Signed(string target = "PC01", string room = "PHONG-1", TimeSpan? lifetime = null) =>
        _signer.Sign(_signer.CreateBody(CommandTypes.AgentPing, room, target, null, lifetime));

    [Fact]
    public void Valid_Command_Passes() => Assert.True(Verifier().Verify(Signed()).Ok);

    [Fact]
    public void Broadcast_Target_Passes() => Assert.True(Verifier().Verify(Signed(CommandTypes.AllTargets)).Ok);

    [Fact]
    public void Target_Match_Is_Case_Insensitive() => Assert.True(Verifier(machine: "pc01").Verify(Signed("PC01")).Ok);

    [Fact]
    public void Untrusted_Signer_Rejected()
    {
        using var attacker = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var forged = new CommandSigner(attacker, _time);
        var cmd = forged.Sign(forged.CreateBody(CommandTypes.HelperStatus, "PHONG-1", "PC01"));
        Assert.Equal("untrusted-signer", Verifier().Verify(cmd).Error);
    }

    [Fact]
    public void Swapped_Key_With_Forged_Signature_Rejected()
    {
        // Kẻ tấn công giữ khóa công khai GV (được pin) nhưng ký bằng khóa của mình.
        using var attacker = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var forged = new CommandSigner(attacker, _time).Sign(_signer.CreateBody(CommandTypes.HelperStatus, "PHONG-1", "PC01"));
        var cmd = forged with { SignerKey = Convert.ToBase64String(_teacherKey.ExportSubjectPublicKeyInfo()) };
        Assert.Equal("bad-signature", Verifier().Verify(cmd).Error);
    }

    [Fact]
    public void Tampered_Body_Rejected()
    {
        var cmd = Signed();
        string json = Encoding.UTF8.GetString(Convert.FromBase64String(cmd.Body)).Replace("agent.ping", "helper.status");
        var tampered = cmd with { Body = Convert.ToBase64String(Encoding.UTF8.GetBytes(json)) };
        Assert.Equal("bad-signature", Verifier().Verify(tampered).Error);
    }

    [Fact]
    public void Wrong_Target_And_Room_Rejected()
    {
        Assert.Equal("wrong-target", Verifier().Verify(Signed("PC02")).Error);
        Assert.Equal("wrong-room", Verifier().Verify(Signed(room: "PHONG-2")).Error);
    }

    [Fact]
    public void Replay_Rejected()
    {
        var cache = new ReplayCache();
        var cmd = Signed();
        Assert.True(Verifier(cache: cache).Verify(cmd).Ok);
        Assert.Equal("replay", Verifier(cache: cache).Verify(cmd).Error);
    }

    [Fact]
    public void Expired_And_Future_Rejected()
    {
        var cmd = Signed(); // hạn 2 phút
        _time.Now = T0 + TimeSpan.FromMinutes(2) + CommandVerifier.MaxClockSkew + TimeSpan.FromSeconds(1);
        Assert.Equal("expired", Verifier().Verify(cmd).Error);

        _time.Now = T0 - CommandVerifier.MaxClockSkew - TimeSpan.FromSeconds(1);
        Assert.Equal("not-yet-valid", Verifier().Verify(cmd).Error);
    }

    [Fact]
    public void Small_Clock_Skew_Tolerated()
    {
        var cmd = Signed();
        _time.Now = T0 - TimeSpan.FromMinutes(3); // máy HS chậm 3 phút
        Assert.True(Verifier().Verify(cmd).Ok);
    }

    [Fact]
    public void Overlong_Lifetime_Rejected() =>
        Assert.Equal("bad-lifetime", Verifier().Verify(Signed(lifetime: TimeSpan.FromHours(1))).Error);

    [Fact]
    public void Garbage_Rejected()
    {
        Assert.Equal("malformed", Verifier().Verify(new SignedCommand("@@@", "x", "y")).Error);
        Assert.Equal("malformed", Verifier().Verify(null).Error);
    }

    [Fact]
    public void Unconfigured_Verifier_Rejects_Everything() =>
        Assert.Equal("not-configured", Verifier(fp: "").Verify(Signed()).Error);

    [Fact]
    public void Fingerprint_Normalization()
    {
        string fp = _signer.Fingerprint;
        Assert.Equal(64, fp.Length);
        Assert.True(Fingerprint.Matches(fp.ToLowerInvariant(), fp));
        Assert.True(Fingerprint.Matches(Fingerprint.Pretty(fp), fp));
        Assert.False(Fingerprint.Matches(fp[..60], fp));
        Assert.False(Fingerprint.Matches("", ""));
        Assert.False(Fingerprint.IsValid(fp[..63] + "Z"));
    }

    [Fact]
    public void Teacher_Identity_Persists_With_Same_Fingerprint()
    {
        using var dir = new TempDir();
        string path = dir.File("id.bin");
        string fp1, fp2;
        using (var a = TeacherIdentity.LoadOrCreate(path, out bool created1)) { Assert.True(created1); fp1 = a.Fingerprint; }
        using (var b = TeacherIdentity.LoadOrCreate(path, out bool created2)) { Assert.False(created2); fp2 = b.Fingerprint; }
        Assert.Equal(fp1, fp2);
        // File trên đĩa là DPAPI, không phải PFX trần
        Assert.NotEqual(0x30, File.ReadAllBytes(path)[0]);
    }
}
