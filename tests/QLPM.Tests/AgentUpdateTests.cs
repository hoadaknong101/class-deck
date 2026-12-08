using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using QLPM.Core.Admin;
using QLPM.Core.Agent;
using QLPM.Core.Audit;
using QLPM.Core.Config;
using QLPM.Core.Helper;
using QLPM.Core.Protocol;
using QLPM.Core.Security;
using QLPM.Core.Teacher;

namespace QLPM.Tests;

public sealed class AgentUpdateTests : IDisposable
{
    private static readonly string Publisher = new('A', 64);
    private static readonly AgentUpdateContext Context = new([Publisher], new Version(0, 1, 0));
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static PackageInfo Good(string? trust = null, string version = "0.2.0.0") =>
        new(trust, "QLPM Dev", Publisher, "QLPM Học sinh", Version.Parse(version));

    [Fact]
    public void Policy_Requires_Pinned_Publisher_Newer_Version_And_Student_Product()
    {
        Assert.Null(AgentUpdatePolicy.Check(Good(), Context, false));
        Assert.Null(AgentUpdatePolicy.Check(Good("untrusted-root"), Context, false)); // tự ký, nhưng khóa đã pin
        Assert.Equal("untrusted-bad-digest", AgentUpdatePolicy.Check(Good("bad-digest"), Context, false));
        Assert.Equal("untrusted-no-signature", AgentUpdatePolicy.Check(Good("no-signature"), Context, false));
        Assert.Equal("untrusted-expired", AgentUpdatePolicy.Check(Good("expired"), Context, false));
        // Ký hợp lệ bởi CA tin được nhưng KHÔNG phải người ký QLPM: vẫn từ chối
        Assert.Equal("untrusted-publisher", AgentUpdatePolicy.Check(Good() with { SignerFingerprint = new string('B', 64) }, Context, false));
        Assert.Equal("no-publisher", AgentUpdatePolicy.Check(Good(), Context with { Publishers = [] }, false));
        Assert.Equal("not-qlpm-student", AgentUpdatePolicy.Check(Good() with { ProductName = "QLPM Giáo viên" }, Context, false));
        Assert.Equal("no-version", AgentUpdatePolicy.Check(Good() with { Version = null }, Context, false));
        Assert.Equal("same-version", AgentUpdatePolicy.Check(Good(version: "0.1.0.0"), Context, false));
        Assert.Equal("downgrade", AgentUpdatePolicy.Check(Good(version: "0.0.9.0"), Context, false));
        Assert.Null(AgentUpdatePolicy.Check(Good(version: "0.0.9.0"), Context, allowDowngrade: true));
    }

    [Fact]
    public void Update_Args_Are_Locked_Down()
    {
        var ok = new DeployArgs(StreamIds.New(), "QLPM-HocSinh-Setup-0.2.0.exe", 10, new string('0', 64), PackageKinds.Exe, AgentUpdate: true);
        Assert.Null(ok.Validate());
        Assert.Equal("bad-kind", (ok with { Kind = PackageKinds.Msi, FileName = "x.msi" }).Validate());
        Assert.Equal("unsigned-update", (ok with { AllowUnsigned = true }).Validate());
        Assert.Equal("bad-arguments", (ok with { Arguments = "/DIR=C:\\Users\\Public" }).Validate());
        Assert.Equal("bad-arguments", (ok with { Interactive = true }).Validate());
        Assert.Equal("bad-arguments", (ok with { AgentUpdate = false, AllowDowngrade = true }).Validate());
    }

    private (string Path, DeployArgs Args) Package()
    {
        string path = _dir.File("src-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(path, "inno-setup");
        return (path, new DeployArgs(StreamIds.New(), "QLPM-HocSinh-Setup-0.2.0.exe", new FileInfo(path).Length, DeployArgs.HashFile(path), PackageKinds.Exe, AgentUpdate: true));
    }

    [Fact]
    public async Task Accepted_Update_Starts_Detached_With_Fixed_Arguments_And_Keeps_Its_Folder()
    {
        var backend = new FakePackageBackend { Info = Good("untrusted-root") };
        var installer = new PackageInstaller(_dir.File("work"), backend, Log.Null) { UpdateContext = () => Context, UpdateStartDelay = TimeSpan.Zero };
        var (path, args) = Package();
        var r = await installer.InstallAsync(args, path, default);
        Assert.True(r.Ok, r.Error);
        Assert.Equal("0.2.0.0", r.Data!.Value.GetProperty("to").GetString());
        Assert.True(r.Data!.Value.GetProperty("selfSigned").GetBoolean());
        await Wait.UntilAsync(() => backend.Detached.Count == 1, TimeSpan.FromSeconds(5), "chạy bộ cài");
        string run = backend.Detached[0];
        Assert.StartsWith("QLPM-HocSinh-Setup-0.2.0.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /LOG=", run);
        Assert.Empty(backend.Runs); // không chờ bộ cài (nó sẽ dừng chính Helper)
        string folder = Path.Combine(_dir.File("work"), PackageInstaller.UpdateDirPrefix + args.TransferId);
        Assert.True(Directory.Exists(folder));

        Assert.Equal(0, installer.CleanupUpdates(TimeSpan.FromHours(1))); // còn mới: chưa dọn
        Assert.Equal(1, installer.CleanupUpdates(TimeSpan.Zero));
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task Rejected_Update_Runs_Nothing_And_Cleans_Up()
    {
        var backend = new FakePackageBackend { Info = Good() with { SignerFingerprint = new string('C', 64) } };
        var installer = new PackageInstaller(_dir.File("work"), backend, Log.Null) { UpdateContext = () => Context, UpdateStartDelay = TimeSpan.Zero };
        var (path, args) = Package();
        Assert.Equal("untrusted-publisher", (await installer.InstallAsync(args, path, default)).Error);
        Assert.Equal("hash-mismatch", (await installer.InstallAsync(args with { Sha256 = new string('1', 64) }, path, default)).Error);
        Assert.Equal("not-supported", (await new PackageInstaller(_dir.File("work"), backend, Log.Null).InstallAsync(args, path, default)).Error);
        await Task.Delay(100);
        Assert.Empty(backend.Detached);
        Assert.Empty(Directory.GetDirectories(_dir.File("work")));
    }

    // ───── Authenticode thật: ký bằng chứng chỉ tự ký trong bộ nhớ (không đụng kho chứng chỉ của máy) ─────

    [Fact]
    public void Authenticode_Reads_Self_Signed_Publisher_And_Detects_Tampering()
    {
        string exe = _dir.File("signed.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "whoami.exe"), exe); // PE bất kỳ: bản sao không có chữ ký nhúng
        Assert.Equal("no-signature", Authenticode.Inspect(exe).Trust);

        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=QLPM Test Signing", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.3")], false)); // codeSigning
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        string pfx = _dir.File("sign.pfx");
        File.WriteAllBytes(pfx, cert.Export(X509ContentType.Pkcs12, "qlpm-test"));
        Sign(exe, pfx, "qlpm-test");

        var info = Authenticode.Inspect(exe);
        Assert.Equal("untrusted-root", info.Trust);
        Assert.Equal(Fingerprint.Of(cert), info.SignerFingerprint);
        Assert.Equal("QLPM Test Signing", info.SignerName);
        Assert.NotNull(info.Version);
        // Không phải bộ cài QLPM, dù người ký đã pin
        Assert.Equal("not-qlpm-student", AgentUpdatePolicy.Check(info, new([Fingerprint.Of(cert)], new Version(0, 1)), false));

        // Sửa một byte trong phần mã sau khi ký
        byte[] bytes = File.ReadAllBytes(exe);
        bytes[0x400] ^= 0xFF;
        File.WriteAllBytes(exe, bytes);
        Assert.Equal("bad-digest", Authenticode.Inspect(exe).Trust);
    }

    /// <summary>Set-AuthenticodeSignature (Windows PowerShell) với chứng chỉ nạp từ PFX vào bộ nhớ.</summary>
    private static void Sign(string file, string pfx, string password)
    {
        string script = "$ErrorActionPreference='Stop';" +
            $"$c=[Security.Cryptography.X509Certificates.X509Certificate2]::new('{pfx}','{password}','EphemeralKeySet');" +
            $"$r=Set-AuthenticodeSignature -FilePath '{file}' -Certificate $c -HashAlgorithm SHA256;" +
            "if(-not $r.SignerCertificate){throw $r.StatusMessage}";
        var psi = new ProcessStartInfo("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", script])
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var p = Process.Start(psi)!;
        string err = p.StandardError.ReadToEnd();
        p.WaitForExit(60_000);
        Assert.True(p.ExitCode == 0, "Ký thử lỗi: " + err);
    }
}

public sealed class TeacherKeyRotationTests
{
    private static readonly string A = new('A', 64), B = new('B', 64), C = new('C', 64);

    [Fact]
    public void Config_Trusts_Both_Keys_Until_The_New_One_Signs()
    {
        var cfg = new StudentConfig { RoomId = "P1", TeacherFingerprint = A };
        Assert.Equal([A], cfg.TrustedTeacherFingerprints());
        Assert.Equal("same-key", cfg.BeginTeacherRotation(A));
        Assert.Equal("bad-fingerprint", cfg.BeginTeacherRotation("xyz"));
        Assert.Null(cfg.BeginTeacherRotation(B.ToLowerInvariant()));
        Assert.Equal([A, B], cfg.TrustedTeacherFingerprints());

        Assert.False(cfg.PromoteIfNext(A)); // khóa cũ ký: chưa chuyển
        Assert.False(cfg.PromoteIfNext(C));
        Assert.True(cfg.PromoteIfNext(B));
        Assert.Equal([B], cfg.TrustedTeacherFingerprints());
        Assert.Equal(A, cfg.PreviousTeacherFingerprint);
        Assert.Null(cfg.NextTeacherFingerprint);
    }

    [Fact]
    public void Extra_Fields_Survive_Save_And_Are_Validated()
    {
        using var dir = new TempDir();
        var cfg = new StudentConfig { RoomId = "P1", TeacherFingerprint = A, NextTeacherFingerprint = B, UpdatePublishers = [C] };
        cfg.Save(dir.File("student.json"));
        var back = StudentConfig.Load(dir.File("student.json"));
        Assert.Equal(B, back.NextTeacherFingerprint);
        Assert.Equal([C], back.UpdatePublishers);
        Assert.Empty(back.Validate());
        Assert.NotEmpty(new StudentConfig { RoomId = "P1", TeacherFingerprint = A, NextTeacherFingerprint = "zz" }.Validate());
        Assert.NotEmpty(new StudentConfig { RoomId = "P1", TeacherFingerprint = A, UpdatePublishers = ["zz"] }.Validate());
        // Cấu hình cũ (5 trường) vẫn đọc được
        File.WriteAllText(dir.File("old.json"), $$"""{"roomId":"P1","teacherFingerprint":"{{A}}","teacherHost":"","teacherPort":7443,"discoveryPort":7444}""");
        Assert.Empty(StudentConfig.Load(dir.File("old.json")).Validate());
    }

    [Fact]
    public void Verifier_Accepts_Any_Pinned_Key_And_Reports_Signer()
    {
        using var oldKey = TeacherIdentity.CreateEphemeral("cu");
        using var newKey = TeacherIdentity.CreateEphemeral("moi");
        using var stranger = TeacherIdentity.CreateEphemeral("la");
        var verifier = new CommandVerifier([oldKey.Fingerprint, newKey.Fingerprint], "P1", "PC01", new ReplayCache());
        var r = verifier.Verify(newKey.Signer.Sign(newKey.Signer.CreateBody(CommandTypes.HelperStatus, "P1", "PC01")));
        Assert.True(r.Ok, r.Error);
        Assert.Equal(newKey.Fingerprint, r.SignerFingerprint);
        Assert.Equal(oldKey.Fingerprint, verifier.Verify(oldKey.Signer.Sign(oldKey.Signer.CreateBody(CommandTypes.HelperStatus, "P1", "PC01"))).SignerFingerprint);
        Assert.Equal("untrusted-signer", verifier.Verify(stranger.Signer.Sign(stranger.Signer.CreateBody(CommandTypes.HelperStatus, "P1", "PC01"))).Error);
        Assert.Equal("not-configured", new CommandVerifier(["bad"], "P1", "PC01", new ReplayCache()).Verify(
            oldKey.Signer.Sign(oldKey.Signer.CreateBody(CommandTypes.HelperStatus, "P1", "PC01"))).Error);
    }

    [Fact]
    public void Identity_Export_Import_Roundtrip_Keeps_Fingerprint()
    {
        using var dir = new TempDir();
        using var id = TeacherIdentity.CreateEphemeral("xuat");
        string pfx = dir.File("khoa.pfx");
        id.ExportPfx(pfx, "mat-khau-dai-123");
        using var back = TeacherIdentity.ImportPfx(pfx, "mat-khau-dai-123");
        Assert.Equal(id.Fingerprint, back.Fingerprint);
        Assert.ThrowsAny<CryptographicException>(() => TeacherIdentity.ImportPfx(pfx, "sai"));
        // Nạp được và ký được sau khi lưu bằng DPAPI
        string store = dir.File("teacher-identity.bin");
        back.SaveProtected(store);
        using var loaded = TeacherIdentity.LoadOrCreate(store, out bool created);
        Assert.False(created);
        Assert.Equal(id.Fingerprint, loaded.Fingerprint);
    }

    /// <summary>
    /// Đổi khóa thật: GV cũ giới thiệu khóa mới → máy tin cả hai → GV mở lại bằng khóa mới, Agent nhận máy chủ mới →
    /// lệnh đầu tiên ký bằng khóa mới làm Helper chuyển hẳn → khóa cũ bị Helper từ chối.
    /// </summary>
    [Fact]
    public async Task Rotation_End_To_End()
    {
        const string room = "PHONG-XOAY";
        using var dir = new TempDir();
        using var oldKey = TeacherIdentity.CreateEphemeral("cu");
        using var newKey = TeacherIdentity.CreateEphemeral("moi");
        using var cts = new CancellationTokenSource();
        var audit = new AuditLog(dir.File("audit.jsonl"));
        TeacherServer Server(TeacherIdentity id, int tls, int disc)
        {
            var s = new TeacherServer(id, new TeacherSettings
            {
                RoomId = room, TeacherName = "GV", ListenAddress = "127.0.0.1", TlsPort = tls, DiscoveryPort = disc, HeartbeatSeconds = 1,
            }, audit, Log.Null);
            s.Start();
            return s;
        }
        var server = Server(oldKey, 0, 0);
        int tlsPort = server.TlsPort, discPort = server.DiscoveryPort;

        // Helper: cấu hình riêng (như student.json trên đĩa), áp đúng như HelperWorker
        var helperCfg = new StudentConfig { RoomId = room, TeacherFingerprint = oldKey.Fingerprint, TeacherHost = "127.0.0.1", TeacherPort = tlsPort };
        string pipe = "QLPM.Test." + Guid.NewGuid().ToString("N");
        var helper = new HelperPipeServer(pipe, () => helperCfg, (body, _, _) =>
        {
            if (body.Type == CommandTypes.HelperTrustRotate)
            {
                var a = CommandArgs.Read<TrustRotateArgs>(body.Args)!;
                return Task.FromResult(helperCfg.BeginTeacherRotation(a.NewFingerprint) is { } e ? PipeResponse.Fail(e) : PipeResponse.Success(new { }));
            }
            return Task.FromResult(PipeResponse.Success(new { handled = body.Type }));
        }, Log.Null, machineName: "PC01") { TeacherKeyUsed = fp => helperCfg.PromoteIfNext(fp) };
        _ = Task.Run(() => helper.RunAsync(cts.Token));
        SpinWait.SpinUntil(new HelperPipeClient(pipe).Exists, TimeSpan.FromSeconds(5));

        var agentCfg = new StudentConfig { RoomId = room, TeacherFingerprint = oldKey.Fingerprint, TeacherHost = "127.0.0.1", TeacherPort = tlsPort };
        var agent = new AgentClient(new AgentOptions
        {
            Config = agentCfg, MachineName = "PC01", UserName = "HS\\hs", HelperPipeName = pipe,
            DiscoveryTimeout = TimeSpan.FromSeconds(1), MaxBackoff = TimeSpan.FromSeconds(1),
            AssignmentRoot = dir.File("bt"), LessonRoot = dir.File("bg"), TeacherFilesRoot = dir.File("tep"),
        }, Log.Null);
        _ = Task.Run(() => agent.RunAsync(cts.Token));
        try
        {
            await Wait.UntilAsync(() => server.Students.FirstOrDefault()?.HelperStatus == HelperStatuses.Ok, TimeSpan.FromSeconds(10), "Agent thấy Helper");

            var rotate = await server.SendCommandAsync("PC01", CommandTypes.HelperTrustRotate, CommandArgs.ToElement(new TrustRotateArgs(newKey.Fingerprint)));
            Assert.True(rotate.Ok, rotate.Error);
            Assert.Equal(newKey.Fingerprint, helperCfg.NextTeacherFingerprint);
            Assert.Equal(newKey.Fingerprint, agentCfg.NextTeacherFingerprint);
            Assert.True((await server.SendCommandAsync("PC01", CommandTypes.HelperStatus)).Ok); // khóa cũ vẫn dùng được
            Assert.Equal(oldKey.Fingerprint, helperCfg.TeacherFingerprint);

            // GV bấm "Hoàn tất": mở lại phòng bằng khóa mới, cùng cổng
            await server.DisposeAsync();
            server = Server(newKey, tlsPort, discPort);
            await Wait.UntilAsync(() => server.Students.FirstOrDefault()?.HelperStatus == HelperStatuses.Ok, TimeSpan.FromSeconds(15), "Agent vào máy chủ khóa mới");
            Assert.Equal(newKey.Fingerprint, agentCfg.TeacherFingerprint); // Agent thôi tin khóa cũ
            Assert.Null(agentCfg.NextTeacherFingerprint);

            var status = await server.SendCommandAsync("PC01", CommandTypes.HelperStatus);
            Assert.True(status.Ok, status.Error);
            Assert.Equal(newKey.Fingerprint, helperCfg.TeacherFingerprint);
            Assert.Equal(oldKey.Fingerprint, helperCfg.PreviousTeacherFingerprint);

            // Ai còn giữ khóa cũ cũng không ra lệnh được nữa
            var client = new HelperPipeClient(pipe);
            var stale = await client.ExecAsync(oldKey.Signer.Sign(oldKey.Signer.CreateBody(CommandTypes.HelperStatus, room, "PC01")), TimeSpan.FromSeconds(3), default);
            Assert.Equal("untrusted-signer", stale.Error);
        }
        finally
        {
            cts.Cancel();
            await server.DisposeAsync();
        }
    }
}
