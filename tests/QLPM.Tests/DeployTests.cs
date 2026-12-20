using QLPM.Core.Admin;
using QLPM.Core.Protocol;
using QLPM.Core.Security;
using Xunit;

namespace QLPM.Tests;

internal sealed class FakePackageBackend : IPackageBackend
{
    public string? TrustError;
    public int ExitCode;
    public bool Timeout;
    public bool Hang;
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public List<string> Runs { get; } = [];
    public string? SeenContent;
    public PackageInfo Info = new(null, "QLPM", new string('A', 64), "QLPM Học sinh", new Version(0, 2, 0, 0));
    public List<string> Detached { get; } = [];
    public PackageInfo Inspect(string path) => Info;
    public void StartDetached(string fileName, string arguments) => Detached.Add($"{Path.GetFileName(fileName)} {arguments}");
    public void CreateSecureDirectory(string path) => Directory.CreateDirectory(path);
    public string? VerifySignature(string path, out string? signer) { signer = TrustError is null ? "Contoso" : null; return TrustError; }
    public bool UserSession = true;
    public List<string> Interactive { get; } = [];
    public IDisposable? BeginInteractive(string holder, bool lockLocalInput)
    {
        if (!UserSession) return null;
        Interactive.Add($"begin lock={lockLocalInput}");
        return new Releaser(() => Interactive.Add("end"));
    }
    private sealed class Releaser(Action a) : IDisposable { public void Dispose() => a(); }
    public Task<int> RunAsync(string fileName, string arguments, TimeSpan timeout, bool interactive, CancellationToken ct)
    {
        Runs.Add($"{Path.GetFileName(fileName)} {arguments}{(interactive ? " [ui]" : "")}");
        string package = fileName.EndsWith("msiexec.exe", StringComparison.OrdinalIgnoreCase) ? arguments.Split('"')[1] : fileName;
        SeenContent = File.ReadAllText(package);
        Started.TrySetResult();
        if (Hang) return Task.Delay(System.Threading.Timeout.Infinite, ct).ContinueWith<int>(_ => throw new OperationCanceledException(ct), TaskScheduler.Default);
        return Timeout ? throw new TimeoutException() : Task.FromResult(ExitCode);
    }
}

public sealed class DeployTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "qlpm-deploy-" + Guid.NewGuid().ToString("N"));

    public DeployTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private (string Path, DeployArgs Args) Package(string content = "hello", string name = "app.msi")
    {
        string path = Path.Combine(_dir, "src-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(path, content);
        var args = new DeployArgs(StreamIds.New(), name, new FileInfo(path).Length, DeployArgs.HashFile(path), Path.GetExtension(name).TrimStart('.'));
        return (path, args);
    }

    private PackageInstaller Installer(FakePackageBackend backend) => new(Path.Combine(_dir, "work"), backend, Log.Null);

    [Fact]
    public void Args_Validation()
    {
        var (_, ok) = Package();
        Assert.Null(ok.Validate());
        Assert.Equal("bad-kind", (ok with { Kind = "bat", FileName = "x.bat" }).Validate());
        Assert.Equal("bad-file-name", (ok with { FileName = "app.exe" }).Validate());
        Assert.Equal("bad-file-name", (ok with { FileName = "..\\app.msi" }).Validate());
        Assert.Equal("bad-sha256", (ok with { Sha256 = "abc" }).Validate());
        Assert.Equal("bad-size", (ok with { Size = DeployArgs.MaxSize + 1 }).Validate());
        Assert.Equal("bad-arguments", (ok with { Arguments = "a\r\nb" }).Validate());
        Assert.Equal("bad-timeout", (ok with { TimeoutMinutes = 0 }).Validate());
        Assert.Equal("bad-transfer-id", (ok with { TransferId = "../x" }).Validate());
    }

    [Fact]
    public async Task Msi_Installs_With_Quiet_CommandLine_And_Cleans_Up()
    {
        var backend = new FakePackageBackend { ExitCode = 3010 };
        var (path, args) = Package("msi-bytes");
        var r = await Installer(backend).InstallAsync(args with { Arguments = "ADDLOCAL=ALL" }, path, default);
        Assert.True(r.Ok, r.Error);
        Assert.True(r.Data!.Value.GetProperty("rebootRequired").GetBoolean());
        Assert.Equal("Contoso", r.Data!.Value.GetProperty("signer").GetString());
        string run = Assert.Single(backend.Runs);
        Assert.StartsWith("msiexec.exe /i \"", run);
        Assert.Contains("/qn /norestart /l*v", run);
        Assert.EndsWith(" ADDLOCAL=ALL", run);
        Assert.Equal("msi-bytes", backend.SeenContent); // chạy trên bản sao, không phải file của Agent
        Assert.False(Directory.Exists(Path.Combine(_dir, "work", args.TransferId)));
    }

    [Fact]
    public async Task Interactive_Install_Shows_UI_And_Locks_Student_Input_Until_Done()
    {
        var backend = new FakePackageBackend();
        var (path, args) = Package("msi");
        var r = await Installer(backend).InstallAsync(args with { Interactive = true }, path, default);
        Assert.True(r.Ok, r.Error);
        string run = Assert.Single(backend.Runs);
        Assert.DoesNotContain("/qn", run);
        Assert.EndsWith("[ui]", run);
        Assert.Equal(["begin lock=True", "end"], backend.Interactive);

        var none = new FakePackageBackend { UserSession = false };
        Assert.Equal("no-user-session", (await Installer(none).InstallAsync(args with { Interactive = true }, path, default)).Error);
        Assert.Empty(none.Runs);
    }

    [Fact]
    public async Task Exe_Runs_Package_With_Arguments()
    {
        var backend = new FakePackageBackend();
        var (path, args) = Package("exe", "setup.exe");
        var r = await Installer(backend).InstallAsync(args with { Arguments = "/S" }, path, default);
        Assert.True(r.Ok, r.Error);
        Assert.Equal("setup.exe /S", Assert.Single(backend.Runs));
    }

    [Fact]
    public async Task Rejects_Tampered_File()
    {
        var backend = new FakePackageBackend();
        var (path, args) = Package("original");
        File.WriteAllText(path, "tampere"); // cùng độ dài, khác nội dung
        File.AppendAllText(path, "d");
        var r = await Installer(backend).InstallAsync(args, path, default);
        Assert.False(r.Ok);
        Assert.Equal("hash-mismatch", r.Error);
        Assert.Empty(backend.Runs);

        var r2 = await Installer(backend).InstallAsync(args with { Size = args.Size + 1 }, path, default);
        Assert.Equal("size-mismatch", r2.Error);
    }

    [Fact]
    public async Task Unsigned_Rejected_Unless_Allowed()
    {
        var backend = new FakePackageBackend { TrustError = "no-signature" };
        var (path, args) = Package();
        var r = await Installer(backend).InstallAsync(args, path, default);
        Assert.Equal("untrusted-no-signature", r.Error);
        Assert.Empty(backend.Runs);

        var r2 = await Installer(backend).InstallAsync(args with { AllowUnsigned = true }, path, default);
        Assert.True(r2.Ok, r2.Error);
        Assert.False(r2.Data!.Value.GetProperty("signed").GetBoolean());
    }

    [Fact]
    public async Task Failure_And_Timeout_Reported()
    {
        var (path, args) = Package();
        Assert.Equal("exit-code-1603", (await Installer(new FakePackageBackend { ExitCode = 1603 }).InstallAsync(args, path, default)).Error);
        Assert.Equal("timeout", (await Installer(new FakePackageBackend { Timeout = true }).InstallAsync(args, path, default)).Error);
        Assert.Equal("no-file", (await Installer(new FakePackageBackend()).InstallAsync(args, Path.Combine(_dir, "missing"), default)).Error);
    }

    [Fact]
    public async Task Teacher_Can_Cancel_Running_Installer()
    {
        var backend = new FakePackageBackend { Hang = true };
        var installer = Installer(backend);
        var (path, args) = Package("wizard", "setup.exe");
        var running = installer.InstallAsync(args, path, default);
        await backend.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(installer.Cancel(StreamIds.New()));   // sai lần chuyển: không đụng tới
        Assert.True(installer.Cancel(args.TransferId));
        var r = await running.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("cancelled", r.Error);
        Assert.False(installer.Cancel(args.TransferId));   // đã xong
    }

    [Theory]
    [InlineData("xx Nullsoft Install System v3.10 xx", "NSIS", "/S")]
    [InlineData("Inno Setup Setup Data (6.2.0)", "Inno Setup", "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-")]
    [InlineData("... .wixburn ...", "WiX Burn", "/quiet /norestart")]
    [InlineData("InstallShield Wizard", "InstallShield", null)]
    public void Detects_Common_Installers(string content, string name, string? silent)
    {
        var guess = InstallerDetect.Find(System.Text.Encoding.ASCII.GetBytes(content));
        Assert.NotNull(guess);
        Assert.Equal(name, guess!.Name);
        Assert.Equal(silent, guess.SilentArguments);
        Assert.Null(InstallerDetect.Find("MZ custom .NET SetupForm"u8));
    }

    [Fact]
    public void TransferStore_Accepts_Only_Sequential_Chunks()
    {
        using var store = new TransferStore(Path.Combine(_dir, "transfers"));
        string id = StreamIds.New();
        Assert.Equal("bad-offset", store.Write(id, 5, 10, new byte[5]));      // phải bắt đầu từ 0
        Assert.Null(store.Write(id, 0, 10, new byte[5]));
        Assert.Equal("bad-offset", store.Write(id, 0, 10, new byte[5]));      // lặp lại
        Assert.Equal("bad-offset", store.Write(id, 5, 10, new byte[6]));      // vượt tổng
        Assert.Null(store.Complete(id, 10));                                    // chưa đủ → hủy
        Assert.False(File.Exists(store.PathOf(id)));

        string id2 = StreamIds.New();
        Assert.Null(store.Write(id2, 0, 4, [1, 2]));
        Assert.Null(store.Write(id2, 2, 4, [3, 4]));
        string? done = store.Complete(id2, 4);
        Assert.NotNull(done);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(done!));
        Assert.Equal("bad-transfer-id", store.Write("..\\evil", 0, 4, [1]));
        Assert.Equal("bad-size", store.Write(StreamIds.New(), 0, DeployArgs.MaxSize + 1, [1]));
    }

    [Fact]
    public void TransferStore_Limits_Open_Transfers_And_Aborts()
    {
        using var store = new TransferStore(Path.Combine(_dir, "transfers2"), maxOpen: 2); // giới hạn mặc định đã nâng (PR #5); thử với 2
        string a = StreamIds.New(), b = StreamIds.New();
        Assert.Null(store.Write(a, 0, 10, [1]));
        Assert.Null(store.Write(b, 0, 10, [1]));
        Assert.Equal("too-many-transfers", store.Write(StreamIds.New(), 0, 10, [1]));
        store.AbortAll();
        Assert.False(File.Exists(store.PathOf(a)));
        Assert.False(File.Exists(store.PathOf(b)));
    }
}

public class TransferStoreTests
{
    [Fact]
    public void Holds_A_Whole_Assignment_Frees_On_Abort_And_Drops_Idle()
    {
        using var dir = new TempDir();
        var time = new FakeTime(DateTimeOffset.Parse("2026-12-13T08:00:00Z"));
        using var store = new TransferStore(dir.File("t"), maxOpen: 3, time: time);
        string[] ids = [StreamIds.New(), StreamIds.New(), StreamIds.New(), StreamIds.New()];
        for (int i = 0; i < 3; i++) Assert.Null(store.Write(ids[i], 0, 4, [1, 2]));
        Assert.Equal("too-many-transfers", store.Write(ids[3], 0, 4, [1, 2]));

        store.Abort(ids[0]);
        Assert.Equal(2, store.OpenCount);
        Assert.False(File.Exists(store.PathOf(ids[0])));
        Assert.Null(store.Write(ids[3], 0, 4, [1, 2]));

        // Bên gửi bỏ dở: sau IdleTimeout chỗ được trả cho file mới
        string next = StreamIds.New();
        Assert.Equal("too-many-transfers", store.Write(next, 0, 4, [1]));
        time.Now += TransferStore.IdleTimeout + TimeSpan.FromSeconds(1);
        Assert.Null(store.Write(next, 0, 4, [1]));
        Assert.Equal(1, store.OpenCount);
    }

    [Fact]
    public void Default_Holds_Twenty_Files()
    {
        using var dir = new TempDir();
        using var store = new TransferStore(dir.File("t"));
        for (int i = 0; i < QLPM.Core.Classroom.AssignmentLimits.MaxFiles; i++) Assert.Null(store.Write(StreamIds.New(), 0, 1, [1]));
    }
}
