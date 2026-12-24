using System.Text.Json;
using QLPM.Core.Admin;
using QLPM.Core.Agent;
using QLPM.Core.Classroom;
using QLPM.Core.Protocol;

namespace QLPM.Tests;

internal sealed class FakePolicyRegistry : IPolicyRegistry
{
    public string? Sid = "S-1-5-21-1-2-3-1001";
    public Dictionary<string, int> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
    public static string Key(string? sid, PolicyValue v) => $"{(sid ?? "HKLM")}\\{v.Key}\\{v.Name}";
    public string? ActiveUserSid() => Sid;
    public int? Get(string? sid, PolicyValue value) => Values.TryGetValue(Key(sid, value), out int v) ? v : null;
    public void Set(string? sid, PolicyValue value, int? data)
    {
        if (data is null) Values.Remove(Key(sid, value)); else Values[Key(sid, value)] = data.Value;
    }
}

public sealed class SecureDesktopTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeTime _time = new(DateTimeOffset.Parse("2026-12-08T08:00:00Z"));
    private readonly FakePolicyRegistry _registry = new();

    public void Dispose() => _dir.Dispose();

    private ExamSessionPolicy Policy() => new(_registry, _dir.File("state\\exam-policy.json"), Log.Null, _time);
    private static PolicyValue V(string name) => ExamSessionPolicy.Values.Single(v => v.Name == name);
    private int? Value(string name) => _registry.Get(V(name).UserHive ? _registry.Sid : null, V(name));

    [Fact]
    public void Exam_Policy_Removes_Ctrl_Alt_Del_Options_And_Restores_Exactly()
    {
        _registry.Set(_registry.Sid, V("DisableTaskMgr"), 0);          // trường đã đặt sẵn = 0
        _registry.Set(null, V("HideFastUserSwitching"), 1);            // đã ẩn sẵn
        var policy = Policy();
        Assert.Null(policy.Apply("quiz1", TimeSpan.FromMinutes(30)));
        Assert.All(ExamSessionPolicy.Values, v => Assert.Equal(1, Value(v.Name)));
        Assert.Null(policy.Apply("quiz2", TimeSpan.FromMinutes(60))); // bài thứ hai: chỉ gia hạn

        policy.Release("quiz1");
        Assert.True(policy.Active); // còn quiz2
        policy.Release("quiz2");
        Assert.False(policy.Active);
        Assert.Equal(0, Value("DisableTaskMgr"));
        Assert.Equal(1, Value("HideFastUserSwitching"));
        Assert.Null(Value("DisableLockWorkstation"));
        Assert.Null(Value("NoLogoff"));
        Assert.False(File.Exists(_dir.File("state\\exam-policy.json")));
    }

    [Fact]
    public void Exam_Policy_Follows_Extra_Time_And_Pauses()
    {
        var policy = Policy();
        Assert.Null(policy.Apply("quiz1", TimeSpan.FromMinutes(40)));
        Assert.True(policy.Extend("quiz1", 15));
        Assert.True(policy.Extend("quiz1", 15)); // gửi lại: không cộng dồn
        Assert.False(policy.Extend("bai-khac", 15));
        _time.Now += TimeSpan.FromMinutes(50);
        policy.CheckExpiry();
        Assert.True(policy.Active); // còn 5 phút

        Assert.True(policy.SetPaused("quiz1", true));
        Assert.True(policy.SetPaused("quiz1", true));
        _time.Now += TimeSpan.FromMinutes(30);
        policy.CheckExpiry();
        Assert.True(policy.Active);
        Assert.True(policy.SetPaused("quiz1", false));
        _time.Now += TimeSpan.FromMinutes(4);
        policy.CheckExpiry();
        Assert.True(policy.Active);
        _time.Now += TimeSpan.FromMinutes(2);
        policy.CheckExpiry();
        Assert.False(policy.Active);
        Assert.Null(Value("DisableTaskMgr"));
    }

    [Fact]
    public void Exam_Policy_Expires_And_Survives_Reboot()
    {
        Assert.Null(Policy().Apply("quiz1", TimeSpan.FromMinutes(20)));
        // Máy tắt giữa giờ thi, bật lại khi còn hạn: vẫn khóa
        var afterReboot = Policy();
        afterReboot.Restore();
        Assert.True(afterReboot.Active);
        Assert.Equal(1, Value("DisableLockWorkstation"));
        // Hết hạn (Console không gửi được lệnh thu bài)
        _time.Now += TimeSpan.FromMinutes(21);
        afterReboot.CheckExpiry();
        Assert.Null(Value("DisableLockWorkstation"));

        // Bật lại máy sau khi đã hết hạn: trả lại ngay lúc khởi động
        Assert.Null(Policy().Apply("quiz2", TimeSpan.FromMinutes(5)));
        _time.Now += TimeSpan.FromHours(1);
        Policy().Restore();
        Assert.Null(Value("NoLogoff"));

        _registry.Sid = null;
        Assert.Equal("no-user-session", Policy().Apply("quiz3", TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void Guard_Reports_Secure_Desktop_Once_Per_Visit()
    {
        var platform = new FakeExamPlatform();
        var events = new List<ExamEventMessage>();
        var guard = new ExamGuard("quiz1", new ExamLockdown(), platform, events.Add, Log.Null, _time) { StartGrace = TimeSpan.Zero };
        guard.Start(true, 0);
        platform.Secure = true;
        platform.Foreground = "LogonUI";
        for (int i = 0; i < 5; i++) { guard.Tick(); _time.Now += TimeSpan.FromSeconds(1); }
        Assert.Single(events, e => e.Kind == ExamEventKinds.SecureDesktop);
        Assert.True(ExamEventKinds.IsViolation(ExamEventKinds.SecureDesktop));
        Assert.Equal(0, platform.Refocused); // không kéo cửa sổ thi lên trên desktop bảo mật được
        platform.Secure = false;
        platform.Foreground = null;
        guard.Tick();
        platform.Secure = true;
        _time.Now += TimeSpan.FromSeconds(30);
        guard.Tick();
        Assert.Equal(2, events.Count(e => e.Kind == ExamEventKinds.SecureDesktop));
    }

    [Fact]
    public void Lockdown_Option_Defaults_On_For_Older_Consoles()
    {
        var parsed = JsonSerializer.Deserialize<ExamLockdown>("""{"blockKeys":true}""", QlpmJson.Options)!;
        Assert.True(parsed.LockSecureOptions);
        Assert.False(JsonSerializer.Deserialize<ExamLockdown>("""{"lockSecureOptions":false}""", QlpmJson.Options)!.LockSecureOptions);
    }

    private sealed class FakeCapturer(Func<IScreenFrame?> make) : IScreenCapturer
    {
        public int Calls;
        public IScreenFrame? Capture(int maxWidth) { Calls++; return make(); }
    }

    [Fact]
    public void Capturer_Uses_System_Proxy_Or_Notice_On_Secure_Desktop()
    {
        string? desktop = "Default";
        IScreenFrame? fromSystem = null;
        int systemCalls = 0;
        var inner = new FakeCapturer(() => SecureDesktopCapturer.Placeholder(400, 1920, 1080)); // khung bất kỳ
        var capturer = new SecureDesktopCapturer(inner, (_, _) => { systemCalls++; return fromSystem; }, () => desktop);

        using (var normal = capturer.Capture(640)) Assert.NotNull(normal);
        Assert.Equal(1, inner.Calls);
        Assert.Equal(0, systemCalls);

        desktop = null; // Agent không mở được desktop đang nhận input: UAC/màn hình khóa
        using (var notice = capturer.Capture(640)!)
        {
            Assert.Equal(1, inner.Calls); // không chụp desktop thường (sẽ ra hình cũ hoặc màn đen)
            var screen = GdiScreenCapturer.VirtualScreen(); // cùng tỉ lệ màn hình ảo của máy (có thể nhiều màn hình)
            Assert.Equal(640, notice.Width);
            Assert.Equal(Math.Max(180, 640 * screen.Height / screen.Width), notice.Height);
            using var again = capturer.Capture(640)!;
            Assert.Equal(notice.ContentHash, again.ContentHash); // khung giống nhau: bộ phát bỏ qua, không tốn băng thông
        }

        fromSystem = SecureDesktopCapturer.FromBgra(Enumerable.Repeat((byte)200, 8 * 4 * 4).ToArray(), 8, 4);
        using (var viaSystem = capturer.Capture(640)!) Assert.Equal((8, 4), (viaSystem.Width, viaSystem.Height));

        desktop = "Default";
        var failing = new SecureDesktopCapturer(new FakeCapturer(() => null), (_, _) => null, () => desktop);
        Assert.Null(failing.Capture(640)); // desktop thường chụp lỗi: như cũ, không hiện thông báo sai
    }

    [Fact]
    public void Bgra_Frames_Roundtrip_And_Reject_Wrong_Size()
    {
        var pixels = new byte[3 * 2 * 4];
        for (int i = 0; i < pixels.Length; i += 4) { pixels[i] = 10; pixels[i + 1] = 20; pixels[i + 2] = 30; pixels[i + 3] = 255; }
        using var frame = SecureDesktopCapturer.FromBgra(pixels, 3, 2);
        var back = frame.GetBgra()!;
        Assert.Equal((byte)10, back[0]);
        Assert.Equal((byte)20, back[1]);
        Assert.Equal((byte)30, back[2]);
        Assert.Throws<InvalidDataException>(() => SecureDesktopCapturer.FromBgra(pixels, 4, 2));
    }

    [Theory]
    [InlineData(1920, 1080)] // lỗi cũ: khung > 4 MB bị FrameIO từ chối, GV chỉ thấy thông báo "màn hình bảo mật"
    [InlineData(3840, 2160)]
    public async Task Full_Screen_Bgra_Frames_Pass_Through_The_System_Proxy_Pipe(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        pixels[^1] = 7;
        using var pipe = new MemoryStream();
        await ScreenProxyWire.WriteReplyAsync(pipe, new ScreenProxyReply(true, width, height, "Winlogon"), pixels, CancellationToken.None);
        await ScreenProxyWire.WriteReplyAsync(pipe, new ScreenProxyReply(false, 0, 0, null), null, CancellationToken.None);
        pipe.Position = 0;

        var first = await ScreenProxyWire.ReadReplyAsync(pipe, CancellationToken.None);
        Assert.Equal("Winlogon", first!.Value.Reply.Desktop);
        Assert.Equal(pixels.Length, first.Value.Pixels!.Length);
        Assert.Equal(7, first.Value.Pixels[^1]);
        var second = await ScreenProxyWire.ReadReplyAsync(pipe, CancellationToken.None);
        Assert.False(second!.Value.Reply.Ok);
        Assert.Null(second.Value.Pixels);
        Assert.Null(await ScreenProxyWire.ReadReplyAsync(pipe, CancellationToken.None));

        await Assert.ThrowsAsync<ArgumentException>(() =>
            ScreenProxyWire.WriteReplyAsync(new MemoryStream(), new ScreenProxyReply(true, 2, 2, null), new byte[3], CancellationToken.None));
    }

    [Fact]
    public void Input_Desktop_Of_This_Test_Session_Is_Default()
    {
        // Chạy test trong phiên người dùng bình thường: desktop đang nhận input là "Default".
        Assert.Equal(InputDesktop.Default, InputDesktop.CurrentName());
        Assert.True(InputDesktop.IsSecure(null));
        Assert.True(InputDesktop.IsSecure("Winlogon"));
    }
}
