using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using QLPM.Core.Agent;
using QLPM.Core.Audit;
using QLPM.Core.Config;
using QLPM.Core.Net;
using QLPM.Core.Protocol;
using QLPM.Core.Security;
using QLPM.Core.Teacher;

namespace QLPM.Tests;

/// <summary>Bá»™ chá»¥p giáº£: tráº£ khung cĂ³ hash do test Ä‘iá»u khiá»ƒn; null = mĂ n hĂ¬nh khĂ³a.</summary>
internal sealed class FakeCapturer : IScreenCapturer
{
    public volatile int Content = 1;
    public volatile bool Locked;
    public int Captures;

    public ScreenRect? LastRegion;

    public IScreenFrame? Capture(int maxWidth, ScreenRect? region)
    {
        LastRegion = region;
        return Capture(maxWidth);
    }

    public IScreenFrame? Capture(int maxWidth)
    {
        Interlocked.Increment(ref Captures);
        return Locked ? null : new Frame((ulong)Content, Math.Min(maxWidth, 320));
    }

    private sealed class Frame(ulong hash, int width) : IScreenFrame
    {
        public int Width => width;
        public int Height => width * 9 / 16;
        public ulong ContentHash => hash;
        public byte[] EncodeJpeg(int quality) => [0xFF, 0xD8, (byte)quality, (byte)hash, 0xFF, 0xD9];
        public void Dispose() { }
    }
}

internal sealed class FakeInjector : IInputInjector
{
    public ConcurrentQueue<InputEvent> Events { get; } = new();
    public int Releases;
    public bool Inject(InputEvent e) { Events.Enqueue(e); return true; }
    public void ReleaseAll() => Interlocked.Increment(ref Releases);
}

public class M1Tests : IAsyncLifetime
{
    private const string Room = "PHONG-M1";
    private readonly TempDir _dir = new();
    private readonly TeacherIdentity _identity = TeacherIdentity.CreateEphemeral();
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentQueue<(string Machine, ThumbnailMessage Thumb)> _thumbs = new();
    private TeacherServer _server = null!;

    public Task InitializeAsync()
    {
        _server = new TeacherServer(_identity, new TeacherSettings
        {
            RoomId = Room, ListenAddress = "127.0.0.1", TlsPort = 0, DiscoveryPort = 0, HeartbeatSeconds = 1,
        }, new AuditLog(_dir.File("audit.jsonl")), Log.Null);
        _server.ThumbnailReceived += (m, t) => _thumbs.Enqueue((m, t));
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

    private AgentClient StartAgent(string machine = "PC01", IScreenCapturer? capturer = null, IReadOnlyList<string>? macs = null, IInputInjector? injector = null)
    {
        var agent = new AgentClient(new AgentOptions
        {
            Config = new StudentConfig { RoomId = Room, TeacherFingerprint = _identity.Fingerprint, TeacherHost = "127.0.0.1", TeacherPort = _server.TlsPort },
            MachineName = machine,
            UserName = "HS\\hocsinh",
            HelperPipeName = "QLPM.Test.none." + Guid.NewGuid().ToString("N"),
            ScreenCapturer = capturer ?? new FakeCapturer(),
            MacAddresses = macs ?? ["00:11:22:33:44:55"],
            InputInjector = injector ?? new FakeInjector(),
        }, Log.Null);
        _ = Task.Run(() => agent.RunAsync(_cts.Token));
        return agent;
    }

    private Task Connected(string machine = "PC01") =>
        Wait.UntilAsync(() => _server.Students.Any(s => s.MachineName == machine), TimeSpan.FromSeconds(10), machine + " káº¿t ná»‘i");

    [Fact]
    public async Task Auto_Thumbnails_Stream_And_Show_Monitoring_Indicator()
    {
        _server.AutoThumbnails = new ThumbnailSettings(320, 200);
        var capturer = new FakeCapturer();
        var agent = StartAgent(capturer: capturer);
        var monitoring = new TaskCompletionSource<bool>();
        agent.MonitoringChanged += on => { if (on) monitoring.TrySetResult(true); };

        await Wait.UntilAsync(() => _thumbs.Any(t => t.Thumb.Jpeg is not null), TimeSpan.FromSeconds(10), "nháº­n áº£nh");
        Assert.True(await monitoring.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        var first = _thumbs.First(t => t.Thumb.Jpeg is not null);
        Assert.Equal("PC01", first.Machine);
        Assert.Equal(320, first.Thumb.Width);
        Assert.Equal([0xFF, 0xD8], Convert.FromBase64String(first.Thumb.Jpeg!)[..2]);
    }

    [Fact]
    public async Task Unchanged_Screen_Is_Not_Resent_Changed_Screen_Is()
    {
        _server.AutoThumbnails = new ThumbnailSettings(320, 200);
        var capturer = new FakeCapturer();
        StartAgent(capturer: capturer);
        await Wait.UntilAsync(() => _thumbs.Count >= 1, TimeSpan.FromSeconds(10), "áº£nh Ä‘áº§u");

        await Wait.UntilAsync(() => capturer.Captures >= 8, TimeSpan.FromSeconds(10), "chá»¥p nhiá»u láº§n");
        Assert.Single(_thumbs); // mĂ n hĂ¬nh khĂ´ng Ä‘á»•i â†’ chá»‰ gá»­i 1 áº£nh

        capturer.Content = 2;
        await Wait.UntilAsync(() => _thumbs.Count >= 2, TimeSpan.FromSeconds(5), "áº£nh má»›i sau khi Ä‘á»•i");
    }

    [Fact]
    public async Task Locked_Screen_Reports_Unavailable()
    {
        _server.AutoThumbnails = new ThumbnailSettings(320, 200);
        StartAgent(capturer: new FakeCapturer { Locked = true });
        await Wait.UntilAsync(() => _thumbs.Any(t => t.Thumb.Unavailable == "locked"), TimeSpan.FromSeconds(10), "bĂ¡o khĂ³a");
        Assert.All(_thumbs, t => Assert.Null(t.Thumb.Jpeg));
    }

    [Fact]
    public async Task Stop_Command_Stops_Stream_And_Hides_Indicator()
    {
        var agent = StartAgent();
        await Connected();
        Assert.True((await _server.SendCommandAsync("PC01", CommandTypes.ScreenThumbsStart, CommandArgs.ToElement(new ThumbnailSettings(320, 200)))).Ok);
        await Wait.UntilAsync(() => agent.Monitoring, TimeSpan.FromSeconds(5), "Ä‘ang xem");
        Assert.True((await _server.SendCommandAsync("PC01", CommandTypes.ScreenThumbsStop)).Ok);
        await Wait.UntilAsync(() => !agent.Monitoring, TimeSpan.FromSeconds(5), "dá»«ng xem");
    }

    [Fact]
    public async Task Blank_And_Unblank_Screen()
    {
        var agent = StartAgent();
        var events = new ConcurrentQueue<BlankArgs?>();
        agent.BlankChanged += events.Enqueue;
        await Connected();

        var tooLong = await _server.SendCommandAsync("PC01", CommandTypes.ScreenBlank, CommandArgs.ToElement(new BlankArgs(new string('x', 500))));
        Assert.False(tooLong.Ok);
        Assert.False(agent.Blanked);

        var blank = await _server.SendCommandAsync("PC01", CommandTypes.ScreenBlank, CommandArgs.ToElement(new BlankArgs("Nhìn lên bảng")));
        Assert.True(blank.Ok, blank.Error);
        Assert.True(agent.Blanked);
        Assert.True(events.TryDequeue(out var shown));
        Assert.Equal("Nhìn lên bảng", shown!.DisplayText);

        Assert.True((await _server.SendCommandAsync("PC01", CommandTypes.ScreenUnblank)).Ok);
        Assert.False(agent.Blanked);
        Assert.True(events.TryDequeue(out var hidden));
        Assert.Null(hidden);
    }

    [Fact]
    public async Task Blank_Is_Released_When_Teacher_Goes_Away()
    {
        var agent = StartAgent();
        await Connected();
        Assert.True((await _server.SendCommandAsync("PC01", CommandTypes.ScreenBlank)).Ok);
        Assert.True(agent.Blanked);

        await _server.DisposeAsync(); // GV tắt Console / mất mạng
        await Wait.UntilAsync(() => !agent.Blanked, TimeSpan.FromSeconds(10), "tự mở khóa khi mất GV");
    }

    [Fact]
    public async Task Control_Session_Streams_Frames_And_Injects_Only_Valid_Input_For_Its_Stream()
    {
        var injector = new FakeInjector();
        var agent = StartAgent(injector: injector);
        var frames = new ConcurrentQueue<ThumbnailMessage>();
        _server.ScreenFrameReceived += (_, f) => frames.Enqueue(f);
        await Connected();

        Assert.False((await _server.SendCommandAsync("PC01", CommandTypes.ControlStart, CommandArgs.ToElement(new ControlArgs("bad id!")))).Ok);
        var start = await _server.SendCommandAsync("PC01", CommandTypes.ControlStart, CommandArgs.ToElement(new ControlArgs("s1", 1920, 50)));
        Assert.True(start.Ok, start.Error);
        Assert.Equal("s1", agent.Control?.Stream);
        await Wait.UntilAsync(() => frames.Any(f => f.Stream == "s1" && f.Jpeg is not null), TimeSpan.FromSeconds(5), "khung hình điều khiển");
        Assert.Empty(_thumbs); // không lẫn vào ảnh lưới

        await _server.SendInputAsync("PC01", new InputMessage("other", [new InputEvent(InputKinds.Key, Vk: 0x41, Down: true)]));
        await _server.SendInputAsync("PC01", new InputMessage("s1",
        [
            new InputEvent(InputKinds.Move, 1000, 2000),
            new InputEvent(InputKinds.Key, Vk: 0, Down: true),        // không hợp lệ
            new InputEvent(InputKinds.Move, 70000, 0),                // ngoài phạm vi
            new InputEvent("format-c", 0, 0),                         // loại lạ
            new InputEvent(InputKinds.Button, Button: 0, Down: true),
        ]));
        await Wait.UntilAsync(() => injector.Events.Count >= 2, TimeSpan.FromSeconds(5), "input tới máy HS");
        await Task.Delay(200);
        Assert.Equal([InputKinds.Move, InputKinds.Button], injector.Events.Select(e => e.Kind));

        Assert.True((await _server.SendCommandAsync("PC01", CommandTypes.ControlStop)).Ok);
        Assert.Null(agent.Control);
        Assert.True(injector.Releases >= 1);
        await _server.SendInputAsync("PC01", new InputMessage("s1", [new InputEvent(InputKinds.Move, 1, 1)]));
        await Task.Delay(200);
        Assert.Equal(2, injector.Events.Count); // phiên đã đóng: bỏ qua
    }

    [Fact]
    public async Task View_Only_Session_Ignores_Input_And_Disconnect_Ends_Session()
    {
        var injector = new FakeInjector();
        var agent = StartAgent(injector: injector);
        await Connected();
        Assert.True((await _server.SendCommandAsync("PC01", CommandTypes.ControlStart, CommandArgs.ToElement(new ControlArgs("v1", ViewOnly: true)))).Ok);
        await _server.SendInputAsync("PC01", new InputMessage("v1", [new InputEvent(InputKinds.Move, 1, 1)]));
        await Task.Delay(300);
        Assert.Empty(injector.Events);

        await _server.DisposeAsync();
        await Wait.UntilAsync(() => agent.Control is null, TimeSpan.FromSeconds(10), "kết thúc phiên khi mất GV");
        Assert.True(injector.Releases >= 1);
    }

    [Fact]
    public async Task Presentation_Frames_Reach_Viewers_Of_The_Stream_Only()
    {
        var a = StartAgent("PC01");
        var b = StartAgent("PC02");
        var gotA = new ConcurrentQueue<ThumbnailMessage>();
        var gotB = new ConcurrentQueue<ThumbnailMessage>();
        a.PresentationFrame += gotA.Enqueue;
        b.PresentationFrame += gotB.Enqueue;
        await Connected("PC01");
        await Connected("PC02");

        var started = await _server.SendCommandToManyAsync(["PC01", "PC02"], CommandTypes.PresentStart, CommandArgs.ToElement(new PresentArgs("p1", LockInput: false)));
        Assert.All(started.Values, r => Assert.True(r.Ok, r.Error));
        Assert.False(a.Presentation!.LockInput);

        var streamer = new ThumbnailStreamer(new FakeCapturer(), (f, ct) => _server.SendToManyAsync(["PC01", "PC02"], f, ct), Log.Null);
        using var cts = new CancellationTokenSource();
        var loop = streamer.RunAsync(640, TimeSpan.FromMilliseconds(50), "p1", cts.Token);
        await Wait.UntilAsync(() => !gotA.IsEmpty && !gotB.IsEmpty, TimeSpan.FromSeconds(5), "cả hai máy nhận khung chiếu");
        cts.Cancel();
        try { await loop; } catch (OperationCanceledException) { }
        Assert.All(gotA, f => Assert.Equal("p1", f.Stream));

        int before = gotA.Count;
        await _server.SendToManyAsync(["PC01"], new ThumbnailMessage(99, 1, 1, 50, "AA==", null, "other"));
        Assert.True((await _server.SendCommandAsync("PC01", CommandTypes.PresentStop)).Ok);
        Assert.Null(a.Presentation);
        await _server.SendToManyAsync(["PC01"], new ThumbnailMessage(100, 1, 1, 50, "AA==", null, "p1"));
        await Task.Delay(200);
        Assert.Equal(before, gotA.Count); // khác stream / đã dừng: bỏ qua

        await _server.DisposeAsync();
        await Wait.UntilAsync(() => b.Presentation is null, TimeSpan.FromSeconds(10), "dừng chiếu khi mất GV");
    }

    [Fact]
    public async Task Hand_Raise_Reaches_Teacher_And_Teacher_Can_Lower_It()
    {
        var agent = StartAgent();
        await Connected();
        await agent.SetHandRaisedAsync(true);
        await Wait.UntilAsync(() => _server.Students.Single().HandRaised, TimeSpan.FromSeconds(5), "GV tháº¥y giÆ¡ tay");

        var result = await _server.SendCommandAsync("PC01", CommandTypes.HandLower);
        Assert.True(result.Ok, result.Error);
        Assert.False(agent.HandRaised);
        await Wait.UntilAsync(() => !_server.Students.Single().HandRaised, TimeSpan.FromSeconds(5), "GV tháº¥y háº¡ tay");
    }

    [Fact]
    public async Task Hand_Raised_While_Offline_Is_Sent_On_Connect()
    {
        var agent = StartAgent("PC-OFF");
        await agent.SetHandRaisedAsync(true); // cĂ³ thá»ƒ trÆ°á»›c khi káº¿t ná»‘i xong
        await Wait.UntilAsync(() => _server.Students.Any(s => s.MachineName == "PC-OFF" && s.HandRaised), TimeSpan.FromSeconds(10), "giÆ¡ tay sau khi káº¿t ná»‘i");
    }

    [Fact]
    public async Task Message_With_Link_Is_Delivered_Unsafe_Link_Rejected()
    {
        var agent = StartAgent();
        var received = new ConcurrentQueue<MessageArgs>();
        agent.MessageReceived += received.Enqueue;
        await Connected();

        var ok = await _server.SendCommandAsync("PC01", CommandTypes.MessageShow,
            CommandArgs.ToElement(new MessageArgs("Má»Ÿ bĂ i táº­p", "https://example.edu.vn/bai1")));
        Assert.True(ok.Ok, ok.Error);
        Assert.Equal("https://example.edu.vn/bai1", Assert.Single(received).Url);

        foreach (var bad in new[] { "javascript:alert(1)", "file:///C:/Windows/System32/cmd.exe", "ms-settings:", "\\\\server\\share" })
        {
            var r = await _server.SendCommandAsync("PC01", CommandTypes.MessageShow, CommandArgs.ToElement(new MessageArgs("x", bad)));
            Assert.Equal("bad-url", r.Error);
        }
        Assert.Single(received);
    }

    [Fact]
    public async Task Broadcast_Message_Reaches_All_Machines()
    {
        int count = 0;
        foreach (var m in new[] { "PC01", "PC02", "PC03" }) StartAgent(m).MessageReceived += _ => Interlocked.Increment(ref count);
        await Wait.UntilAsync(() => _server.Students.Count == 3, TimeSpan.FromSeconds(10), "3 mĂ¡y");
        var results = await _server.SendCommandToManyAsync(null, CommandTypes.MessageShow, CommandArgs.ToElement(new MessageArgs("ChĂ o cáº£ lá»›p")));
        Assert.Equal(3, results.Count(r => r.Value.Ok));
        Assert.Equal(3, count);
    }

    [Fact]
    public async Task Mac_Addresses_Are_Reported_And_Roster_Persists()
    {
        StartAgent("PC-MAC", macs: ["AA-BB-CC-DD-EE-01"]);
        await Connected("PC-MAC");
        var info = _server.Students.Single();
        Assert.Equal(["AA-BB-CC-DD-EE-01"], info.MacAddresses);

        var path = _dir.File("rooms/PHONG-M1.json");
        new MachineRoster(path).Observe(info);
        var reloaded = new MachineRoster(path).Find("pc-mac");
        Assert.NotNull(reloaded);
        Assert.Equal("127.0.0.1", reloaded!.LastAddress);
        Assert.Single(reloaded.MacAddresses);
    }

    [Fact]
    public async Task New_Machine_Waits_For_Approval_Old_Roster_Is_Approved()
    {
        StartAgent("PC-NEW");
        await Connected("PC-NEW");
        var info = _server.Students.Single();
        var path = _dir.File("rooms/PHONG-DUYET.json");
        // File cũ không có trường "approved": coi là đã duyệt
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """[{"machineName":"PC-OLD","macAddresses":[],"lastAddress":"10.0.0.2","lastSeen":"2026-01-01T00:00:00Z"}]""");
        var roster = new MachineRoster(path);
        Assert.True(roster.Find("PC-OLD")!.Approved);

        Assert.False(roster.Observe(info).Approved);                 // máy lạ: chờ duyệt
        Assert.False(new MachineRoster(path).Find("PC-NEW")!.Approved);
        Assert.True(roster.Approve("PC-NEW")!.Approved);
        Assert.True(new MachineRoster(path).Find("PC-NEW")!.Approved); // duyệt được lưu
        Assert.True(roster.Observe(info).Approved);                  // kết nối lại vẫn đã duyệt
        Assert.Null(roster.Approve("PC-KHONG-CO"));

        var fresh = new MachineRoster(_dir.File("rooms/PHONG-MOI.json"));
        Assert.True(fresh.Observe(info, autoApprove: true).Approved);  // dựng phòng lần đầu
    }

    [Fact]
    public void Adaptive_Quality_Moves_Within_Bounds()
    {
        var interval = TimeSpan.FromSeconds(1);
        Assert.Equal(50, AdaptiveQuality.Next(60, TimeSpan.FromMilliseconds(700), interval));
        Assert.Equal(55, AdaptiveQuality.Next(60, TimeSpan.FromMilliseconds(300), interval));
        Assert.Equal(65, AdaptiveQuality.Next(60, TimeSpan.FromMilliseconds(20), interval));
        Assert.Equal(AdaptiveQuality.Min, AdaptiveQuality.Next(AdaptiveQuality.Min, TimeSpan.FromSeconds(5), interval));
        Assert.Equal(AdaptiveQuality.Max, AdaptiveQuality.Next(AdaptiveQuality.Max, TimeSpan.Zero, interval));
    }

    [Fact]
    public void Real_Gdi_Capture_Produces_Jpeg_When_Desktop_Available()
    {
        using var frame = new GdiScreenCapturer().Capture(320);
        if (frame is null) return; // khĂ´ng cĂ³ desktop tÆ°Æ¡ng tĂ¡c (CI, mĂ n hĂ¬nh khĂ³a)
        Assert.True(frame.Width <= 320);
        byte[] jpeg = frame.EncodeJpeg(60);
        Assert.Equal(0xFF, jpeg[0]);
        Assert.Equal(0xD8, jpeg[1]);
    }
}

public class WakeOnLanTests
{
    [Theory]
    [InlineData("00:11:22:33:44:55")]
    [InlineData("00-11-22-33-44-55")]
    [InlineData("001122334455")]
    [InlineData("0011.2233.4455")]
    public void Parses_Common_Mac_Formats(string text)
    {
        Assert.True(WakeOnLan.TryParseMac(text, out var mac));
        Assert.Equal("00:11:22:33:44:55", WakeOnLan.FormatMac(mac));
    }

    [Theory]
    [InlineData("")]
    [InlineData("00:11:22:33:44")]
    [InlineData("00:00:00:00:00:00")]
    [InlineData("FF:FF:FF:FF:FF:FF")]
    [InlineData("zz:11:22:33:44:55")]
    public void Rejects_Bad_Mac(string text) => Assert.False(WakeOnLan.TryParseMac(text, out _));

    [Fact]
    public void Magic_Packet_Layout()
    {
        WakeOnLan.TryParseMac("01:02:03:04:05:06", out var mac);
        var p = WakeOnLan.BuildMagicPacket(mac);
        Assert.Equal(102, p.Length);
        Assert.All(p[..6], b => Assert.Equal(0xFF, b));
        for (int i = 0; i < 16; i++) Assert.Equal(mac, p.AsSpan(6 + i * 6, 6).ToArray());
    }

    [Fact]
    public async Task Sends_To_Given_Targets()
    {
        using var listener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var target = (IPEndPoint)listener.Client.LocalEndPoint!;
        int sent = await WakeOnLan.SendAsync(["01:02:03:04:05:06", "bad"], [target]);
        Assert.Equal(1, sent);
        var received = await listener.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(102, received.Buffer.Length);
    }
}
