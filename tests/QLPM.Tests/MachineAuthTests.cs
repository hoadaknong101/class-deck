using System.Net;
using System.Security.Cryptography;
using QLPM.Core.Agent;
using QLPM.Core.Audit;
using QLPM.Core.Config;
using QLPM.Core.Helper;
using QLPM.Core.Protocol;
using QLPM.Core.Security;
using QLPM.Core.Teacher;

namespace QLPM.Tests;

/// <summary>Xác thực máy HS bằng khóa riêng (Helper giữ), duyệt một lần, nhân chứng nhật ký GV, lịch sử quan sát.</summary>
public class MachineAuthTests : IAsyncLifetime
{
    private const string Room = "PHONG-AUTH";
    private readonly TempDir _dir = new();
    private readonly TeacherIdentity _identity = TeacherIdentity.CreateEphemeral();
    private readonly string _pipe = "QLPM.Test." + Guid.NewGuid().ToString("N");
    private readonly CancellationTokenSource _cts = new();
    private readonly ECDsa _machineKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private TeacherServer _server = null!;
    private AuditLog _audit = null!;

    public Task InitializeAsync()
    {
        _audit = new AuditLog(_dir.File("audit.jsonl"));
        _server = NewServer(_audit);
        _server.Start();
        return Task.CompletedTask;
    }

    private TeacherServer NewServer(AuditLog audit) => new(_identity, new TeacherSettings
    {
        RoomId = Room, TeacherName = "GV", ListenAddress = "127.0.0.1", TlsPort = 0, DiscoveryPort = 0, HeartbeatSeconds = 1,
    }, audit, Log.Null);

    public async Task DisposeAsync()
    {
        _cts.Cancel();
        await _server.DisposeAsync();
        _identity.Dispose();
        _machineKey.Dispose();
        _dir.Dispose();
    }

    private StudentConfig Config(TeacherServer? server = null) => new()
    {
        RoomId = Room, TeacherFingerprint = _identity.Fingerprint, TeacherHost = "127.0.0.1",
        TeacherPort = (server ?? _server).TlsPort, DiscoveryPort = (server ?? _server).DiscoveryPort,
    };

    private AgentClient StartAgent(string machine = "PC01", Func<MachineAuthRequest, CancellationToken, Task<(MachineAuthProof?, string?)>>? signer = null,
        TeacherServer? server = null, CancellationToken? ct = null)
    {
        var agent = new AgentClient(new AgentOptions
        {
            Config = Config(server), MachineName = machine, UserName = "HS\\hs", HelperPipeName = _pipe,
            DiscoveryTimeout = TimeSpan.FromSeconds(1), DiscoveryTargets = [new IPEndPoint(IPAddress.Loopback, 1)], DiscoveryBindAddress = IPAddress.Loopback,
            MachineSigner = signer, MaxBackoff = TimeSpan.FromSeconds(1),
        }, Log.Null);
        _ = Task.Run(() => agent.RunAsync(ct ?? _cts.Token));
        return agent;
    }

    private AuditWitnessStore StartHelper(string machine = "PC01")
    {
        var witness = new AuditWitnessStore(_dir.File("witness.json"), _dir.File("teacher-commands.jsonl"));
        var cfg = Config();
        var helper = new HelperPipeServer(_pipe, () => cfg, (body, _, _) => Task.FromResult(PipeResponse.Success(new { handled = body.Type })),
            Log.Null, machineName: machine)
        {
            MachineKey = () => _machineKey,
            Witness = witness,
        };
        _ = Task.Run(() => helper.RunAsync(_cts.Token));
        // Đợi pipe mở: Agent kết nối trước khi Helper sẵn sàng sẽ (đúng) báo helper-unreachable.
        var probe = new HelperPipeClient(_pipe);
        SpinWait.SpinUntil(probe.Exists, TimeSpan.FromSeconds(5));
        return witness;
    }

    private string MachineFp => Fingerprint.Of(_machineKey.ExportSubjectPublicKeyInfo());

    // ───── Chữ ký thách thức ─────

    [Fact]
    public void Proof_Binds_Nonce_Teacher_Room_And_Machine()
    {
        var req = new MachineAuthRequest(MachineAuth.NewNonce(), Room, _identity.Fingerprint, "PC01");
        var proof = MachineAuth.Sign(_machineKey, req);
        Assert.Equal(MachineFp, MachineAuth.Verify(req, proof));
        Assert.Null(MachineAuth.Verify(req with { Nonce = MachineAuth.NewNonce() }, proof));
        Assert.Null(MachineAuth.Verify(req with { MachineName = "PC02" }, proof));
        Assert.Null(MachineAuth.Verify(req with { RoomId = "KHAC" }, proof));
        Assert.Null(MachineAuth.Verify(req, proof with { Signature = "AAAA" }));
        Assert.Equal(MachineFp, MachineAuth.Verify(req with { MachineName = "pc01" }, proof)); // không phân biệt hoa thường
    }

    [Fact]
    public void Machine_Key_Persists_Encrypted()
    {
        string path = _dir.File("machine-key.bin");
        using var a = MachineKeyStore.LoadOrCreate(path, out bool created);
        Assert.True(created);
        using var b = MachineKeyStore.LoadOrCreate(path, out created);
        Assert.False(created);
        Assert.Equal(a.ExportSubjectPublicKeyInfo(), b.ExportSubjectPublicKeyInfo());
        // File không chứa khóa dạng PKCS#8 thô.
        Assert.DoesNotContain(Convert.ToBase64String(a.ExportPkcs8PrivateKey()), Convert.ToBase64String(File.ReadAllBytes(path)));
    }

    // ───── Duyệt một lần, phát hiện mạo tên ─────

    private static StudentInfo Info(string machine, string auth, string? key) => new("s", machine, "u", "10.0.0.5", "1", "w", DateTimeOffset.UtcNow,
        DateTimeOffset.UtcNow, 0, null, true, AuthStatus: auth, MachineKey: key);

    [Fact]
    public void Roster_Pins_Key_On_Approval_And_Flags_Impostor()
    {
        var roster = new MachineRoster(_dir.File("room.json"));
        string real = new('A', 64), fake = new('B', 64);
        var first = Info("PC05", MachineAuthStatus.Verified, real);
        roster.Observe(first, autoApprove: false);
        Assert.Equal(MachineTrust.NewMachine, roster.Evaluate(first, requireAuth: true));

        roster.Approve("PC05", real);
        Assert.Equal(MachineTrust.Trusted, roster.Evaluate(first, true));

        var impostor = Info("PC05", MachineAuthStatus.Verified, fake) with { RemoteAddress = "10.0.0.99" };
        roster.Observe(impostor);
        Assert.Equal(MachineTrust.KeyMismatch, roster.Evaluate(impostor, true));
        Assert.Equal("10.0.0.5", roster.Find("PC05")!.LastAddress); // máy giả không ghi đè IP máy thật
        Assert.Equal(MachineTrust.KeyMismatch, roster.Evaluate(Info("PC05", MachineAuthStatus.Failed, null), true));
        Assert.Equal(MachineTrust.Unverified, roster.Evaluate(Info("PC05", MachineAuthStatus.Unsupported, null), requireAuth: false));

        // Đọc lại từ đĩa: khóa vẫn được pin.
        var reopened = new MachineRoster(_dir.File("room.json"));
        Assert.Equal(real, reopened.Find("PC05")!.MachineKey);
        // GV xác nhận máy đã cài lại: duyệt khóa mới.
        reopened.Approve("PC05", fake);
        Assert.Equal(MachineTrust.Trusted, reopened.Evaluate(impostor, true));
    }

    [Fact]
    public void Roster_Upgrades_Old_Approved_Entry_On_First_Verified_Login()
    {
        var roster = new MachineRoster(_dir.File("room.json"));
        roster.Observe(Info("PC07", MachineAuthStatus.Unsupported, null), autoApprove: true); // máy duyệt từ trước, chưa có khóa
        Assert.Equal(MachineTrust.Unverified, roster.Evaluate(Info("PC07", MachineAuthStatus.Unsupported, null), true));
        Assert.Equal(MachineTrust.Trusted, roster.Evaluate(Info("PC07", MachineAuthStatus.Unsupported, null), false));

        string key = new('C', 64);
        roster.Observe(Info("PC07", MachineAuthStatus.Verified, key));
        Assert.Equal(key, roster.Find("PC07")!.MachineKey);
        Assert.Equal(MachineTrust.Unverified, roster.Evaluate(Info("PC07", MachineAuthStatus.Unsupported, null), requireAuth: false));
    }

    // ───── Đầu-cuối ─────

    [Fact]
    public async Task Agent_Proves_Key_Through_Helper()
    {
        StartHelper();
        StartAgent();
        await Wait.UntilAsync(() => _server.Students.Any(), TimeSpan.FromSeconds(10), "kết nối");
        var s = _server.Students.Single();
        Assert.Equal(MachineAuthStatus.Verified, s.AuthStatus);
        Assert.Equal(MachineFp, s.MachineKey);
    }

    [Fact]
    public async Task Agent_Without_Helper_Is_Unverified_Quickly()
    {
        var started = DateTime.UtcNow;
        StartAgent();
        await Wait.UntilAsync(() => _server.Students.Any(), TimeSpan.FromSeconds(10), "kết nối");
        Assert.Equal(MachineAuthStatus.UnavailablePrefix + "helper-unreachable", _server.Students.Single().AuthStatus);
        Assert.Null(_server.Students.Single().MachineKey);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5), "không chờ hết giờ pipe khi Helper không chạy");
    }

    [Fact]
    public async Task Forged_Proof_Is_Failed()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        // Kẻ giả mạo dùng lại chữ ký cũ (nonce khác) → sai.
        var stale = MachineAuth.Sign(_machineKey, new MachineAuthRequest(MachineAuth.NewNonce(), Room, _identity.Fingerprint, "PC01"));
        StartAgent(signer: (_, _) => Task.FromResult<(MachineAuthProof?, string?)>((stale, null)));
        await Wait.UntilAsync(() => _server.Students.Any(), TimeSpan.FromSeconds(10), "kết nối");
        Assert.Equal(MachineAuthStatus.Failed, _server.Students.Single().AuthStatus);
    }

    [Fact]
    public async Task Helper_Refuses_To_Sign_For_Other_Teacher_Or_Machine()
    {
        StartHelper();
        var client = new HelperPipeClient(_pipe);
        await Wait.UntilAsync(client.Exists, TimeSpan.FromSeconds(5), "pipe");
        var ok = await client.AuthAsync(new MachineAuthRequest("n", Room, _identity.Fingerprint, "PC01"), TimeSpan.FromSeconds(3), default);
        Assert.NotNull(ok.Proof);
        var otherTeacher = await client.AuthAsync(new MachineAuthRequest("n", Room, new string('F', 64), "PC01"), TimeSpan.FromSeconds(3), default);
        Assert.Equal("untrusted-signer", otherTeacher.Error);
        var otherMachine = await client.AuthAsync(new MachineAuthRequest("n", Room, _identity.Fingerprint, "PC99"), TimeSpan.FromSeconds(3), default);
        Assert.Equal("wrong-machine", otherMachine.Error);
    }

    [Fact]
    public async Task Unauthorized_Machine_Gets_No_Commands()
    {
        _server.Authorize = info => info.AuthStatus == MachineAuthStatus.Verified;
        StartAgent("PC-LA");
        await Wait.UntilAsync(() => _server.Students.Any(), TimeSpan.FromSeconds(10), "kết nối");
        var r = await _server.SendCommandAsync("PC-LA", CommandTypes.AgentPing);
        Assert.False(r.Ok);
        Assert.Equal("not-approved", r.Error);
    }

    // ───── Nhân chứng nhật ký ─────

    [Fact]
    public void Anchor_Check_Detects_Truncation_And_Rewrite()
    {
        string path = _dir.File("a.jsonl");
        var log = new AuditLog(path);
        log.Append("x", new { i = 1 });
        var mid = log.Append("x", new { i = 2 });
        var head = log.Append("x", new { i = 3 });
        Assert.Equal(AnchorCheck.Ok, log.CheckAnchor(new AuditAnchor(mid.Seq, mid.Hash)));
        Assert.Equal(AnchorCheck.Ok, log.CheckAnchor(new AuditAnchor(head.Seq, head.Hash)));
        Assert.Equal(AnchorCheck.Truncated, log.CheckAnchor(new AuditAnchor(head.Seq + 5, head.Hash)));
        Assert.Equal(AnchorCheck.Rewritten, log.CheckAnchor(new AuditAnchor(mid.Seq, new string('0', 63) + "1")));

        // Xóa 2 dòng cuối rồi mở lại: mốc dòng 3 vượt quá đuôi.
        File.WriteAllLines(path, File.ReadAllLines(path).Take(1));
        Assert.Equal(AnchorCheck.Truncated, new AuditLog(path).CheckAnchor(new AuditAnchor(head.Seq, head.Hash)));
        // Xóa cả file.
        File.Delete(path);
        Assert.Equal(AnchorCheck.Truncated, new AuditLog(path).CheckAnchor(new AuditAnchor(mid.Seq, mid.Hash)));
    }

    [Fact]
    public void Witness_Store_Is_Monotonic_And_Carries_Over_Key_Rotation()
    {
        var store = new AuditWitnessStore(_dir.File("w.json"), _dir.File("w.jsonl"));
        string fp = _identity.Fingerprint;
        CommandBody Body(long seq) => new(Guid.NewGuid().ToString("N"), "agent.ping", Room, "PC01", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(1),
            AuditSeq: seq, AuditHash: new string('A', 64));
        Assert.True(store.Record(fp, Body(10), DateTimeOffset.UtcNow));
        Assert.False(store.Record(fp, Body(4), DateTimeOffset.UtcNow)); // GV mới (đã xóa nhật ký) không hạ được mốc
        Assert.Equal(10, new AuditWitnessStore(_dir.File("w.json"), _dir.File("w.jsonl")).Get(fp)!.Seq);
        string next = new('E', 64);
        store.Carry(fp, next);
        Assert.Equal(10, store.Get(next)!.Seq);
        Assert.Equal(2, File.ReadAllLines(_dir.File("w.jsonl")).Length); // mọi lệnh đều vào nhật ký máy HS
    }

    [Fact]
    public async Task Truncated_Teacher_Log_Is_Detected_When_Machine_Reconnects()
    {
        var witness = StartHelper();
        using var agentRun = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        StartAgent(ct: agentRun.Token);
        await Wait.UntilAsync(() => _server.Students.Any(), TimeSpan.FromSeconds(10), "kết nối");
        for (int i = 0; i < 3; i++) Assert.True((await _server.SendCommandAsync("PC01", CommandTypes.AgentPing)).Ok);
        long seen = AuditLog.ReadAll(_audit.FilePath).Last(e => e.Action == "command.issued").Seq;
        await Wait.UntilAsync(() => witness.Get(_identity.Fingerprint)?.Seq == seen, TimeSpan.FromSeconds(5), "Helper ghi mốc của lệnh cuối");

        // GV tắt Console, xóa nhật ký rồi mở Console mới với cùng khóa.
        agentRun.Cancel();
        await _server.DisposeAsync();
        SharedFile.Delete(_audit.FilePath);
        var fresh = new AuditLog(_audit.FilePath);
        _server = NewServer(fresh);
        var tamper = new TaskCompletionSource<(AnchorCheck, AuditAnchor)>();
        _server.AuditTamperDetected += (_, kind, anchor) => tamper.TrySetResult((kind, anchor));
        _server.Start();

        StartAgent(server: _server);
        var (check, reported) = await tamper.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(AnchorCheck.Truncated, check);
        Assert.Equal(seen, reported.Seq);
        Assert.Contains(AuditLog.ReadAll(fresh.FilePath), e => e.Action == "audit.tamper");
    }

    [Fact]
    public void Journal_Records_Watch_And_Control_Sessions()
    {
        var time = new FakeTime(DateTimeOffset.Parse("2026-12-08T08:00:00Z"));
        var journal = new MonitoringJournal(_dir.File("mon.jsonl"), time);
        journal.Set(MonitoringEntry.Watch, true);
        journal.Set(MonitoringEntry.Watch, true); // lặp không ghi thêm
        time.Now = time.Now.AddMinutes(5);
        journal.Set(MonitoringEntry.Control, true);
        time.Now = time.Now.AddMinutes(2);
        journal.Set(MonitoringEntry.Control, false);
        var e = journal.Entries;
        Assert.Equal(2, e.Count);
        Assert.Null(e[0].End);
        Assert.Equal(TimeSpan.FromMinutes(2), e[1].End - e[1].Start);
        Assert.Single(File.ReadAllLines(_dir.File("mon.jsonl")));
    }
}
