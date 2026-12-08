using System.Collections.Concurrent;
using QLPM.Core.Agent;
using QLPM.Core.Audit;
using QLPM.Core.Config;
using QLPM.Core.Protocol;
using QLPM.Core.Security;
using QLPM.Core.Teacher;

namespace QLPM.Tests;

/// <summary>Chọn màn hình, 3 mức chất lượng, ngân sách băng thông chiếu cả lớp, gửi khung kiểu "máy chậm không kéo cả lớp".</summary>
public class StreamQualityTests
{
    // Máy 2 màn hình: màn hình phụ bên TRÁI màn hình chính (tọa độ âm), như máy GV thật.
    private static readonly DisplayInfo Left = new(@"\\.\DISPLAY1", -1920, 0, 1920, 1080, false);
    private static readonly DisplayInfo Main = new(@"\\.\DISPLAY2", 0, 0, 2560, 1440, true);

    [Fact]
    public void Displays_Sort_Primary_First_And_Resolve_Falls_Back_To_Primary()
    {
        var list = Displays.Sort([Left, Main]);
        Assert.Equal([Main, Left], list);
        Assert.Equal(Main, Displays.Resolve(list, null));
        Assert.Equal(Main, Displays.Resolve(list, ""));
        Assert.Equal(Main, Displays.Resolve(list, "primary"));
        Assert.Equal(Left, Displays.Resolve(list, @"\\.\display1")); // không phân biệt hoa thường
        Assert.Equal(Main, Displays.Resolve(list, @"\\.\DISPLAY9")); // màn hình đã rút → màn hình chính
        Assert.Null(Displays.Resolve(list, "all"));
        Assert.Null(Displays.Resolve([], "primary"));
        Assert.Equal("Màn hình 1 · 2560×1440 · chính", Displays.Label(list[0], 0));
        Assert.Equal("Màn hình 2 · 1920×1080", Displays.Label(list[1], 1));
    }

    [Fact]
    public void Mouse_On_One_Display_Maps_Into_The_Whole_Virtual_Desktop()
    {
        var list = Displays.Sort([Left, Main]);
        var desk = Displays.VirtualBounds(list);
        Assert.Equal(new ScreenRect(-1920, 0, 4480, 1440), desk);

        // Góc trên trái màn hình trái = góc trên trái màn hình ảo.
        Assert.Equal((0, 0), Displays.MapToVirtualDesk(0, 0, Left.Bounds, desk));
        // Góc trên trái màn hình chính nằm ở pixel 1920 trên 4480.
        var (x, y) = Displays.MapToVirtualDesk(0, 0, Main.Bounds, desk);
        Assert.Equal(1920, PixelX(x, desk));
        Assert.Equal(0, y);
        // Giữa màn hình chính → pixel (1920 + 1280, 720).
        (x, y) = Displays.MapToVirtualDesk(32768, 32768, Main.Bounds, desk);
        Assert.InRange(PixelX(x, desk), 3199, 3201);
        Assert.InRange(y * desk.Height / 65536, 719, 721);
        // Mép phải không vượt 65535.
        (x, _) = Displays.MapToVirtualDesk(65535, 65535, Main.Bounds, desk);
        Assert.InRange(x, 0, 65535);
        Assert.InRange(PixelX(x, desk), 4478, 4480);
    }

    // Windows: pixel = giá trị × độ rộng / 65536 (cộng gốc màn hình ảo).
    private static int PixelX(int normalized, ScreenRect desk) => normalized * desk.Width / 65536;

    [Fact]
    public void Presets_Normalize_And_Grow_With_Level()
    {
        Assert.Equal("medium", StreamPresets.Normalize(null));
        Assert.Equal("medium", StreamPresets.Normalize("ultra"));
        Assert.Equal("high", StreamPresets.Normalize(" HIGH "));
        foreach (var of in new Func<string, StreamPreset>[] { StreamPresets.Present, StreamPresets.Control })
        {
            var (low, mid, high) = (of("low"), of("medium"), of("high"));
            Assert.True(low.MaxWidth < mid.MaxWidth && mid.MaxWidth < high.MaxWidth);
            Assert.True(low.Fps < mid.Fps && mid.Fps < high.Fps);
            Assert.True(low.MaxJpeg <= mid.MaxJpeg && mid.MaxJpeg <= high.MaxJpeg);
            Assert.All([low, mid, high], p => Assert.True(p.MinJpeg < p.MaxJpeg));
        }
        // Mức "Cân bằng" mượt hơn bản cũ (1280 px, 5 khung/s).
        Assert.True(StreamPresets.PresentMedium.Fps > 5 && StreamPresets.PresentMedium.MaxWidth > 1280);
    }

    [Fact]
    public void Control_Args_From_Preset_Carry_Display_And_Jpeg_Range_And_Old_Args_Keep_Defaults()
    {
        var args = ControlArgs.From("s1", StreamPresets.ControlHigh, @"\\.\DISPLAY2", viewOnly: true).Clamp();
        Assert.Equal((1920, 50, 40, 85, @"\\.\DISPLAY2", true), (args.MaxWidth, args.IntervalMs, args.MinQuality, args.MaxQuality, args.Display, args.ViewOnly));

        var old = new ControlArgs("s1").Clamp(); // Console cũ: không có màn hình/chất lượng
        Assert.Null(old.Display);
        Assert.Equal((AdaptiveQuality.Min, AdaptiveQuality.Max), (old.MinQuality, old.MaxQuality));
        var weird = new ControlArgs("s1", MinQuality: 90, MaxQuality: 20, Display: new string('x', 100)).Clamp();
        Assert.True(weird.MinQuality <= weird.MaxQuality);
        Assert.Null(weird.Display);
    }

    [Fact]
    public void Adaptive_Quality_Stays_Inside_The_Preset_Range()
    {
        var interval = TimeSpan.FromMilliseconds(100);
        Assert.Equal(30, AdaptiveQuality.Next(35, TimeSpan.FromSeconds(1), interval, 30, 65));
        Assert.Equal(65, AdaptiveQuality.Next(64, TimeSpan.Zero, interval, 30, 65));
        Assert.Equal(65, AdaptiveQuality.Next(80, TimeSpan.FromMilliseconds(40), interval, 30, 65)); // đang ngoài khoảng → kéo về trần
    }

    [Fact]
    public void Bandwidth_Budget_Is_Half_The_Link_And_Spaces_Frames_For_The_Whole_Class()
    {
        Assert.Equal(500_000_000, Bandwidth.DefaultBudgetBps(1_000_000_000));
        Assert.Equal(50_000_000, Bandwidth.DefaultBudgetBps(100_000_000));
        Assert.Equal(50_000_000, Bandwidth.DefaultBudgetBps(null)); // không đọc được card → coi như 100 Mbps
        Assert.Equal(1_000_000_000, Bandwidth.DefaultBudgetBps(10_000_000_000));

        Assert.Equal(400 + 200, Bandwidth.WireBytes(300)); // base64 + phần JSON
        // 40 máy × 125 KB × 8 bit / 500 Mbps = 80 ms giữa hai khung.
        Assert.Equal(80, Bandwidth.MinInterval(125_000, 40, 500_000_000).TotalMilliseconds, 3);
        Assert.Equal(TimeSpan.Zero, Bandwidth.MinInterval(125_000, 0, 500_000_000));

        // 40 máy, mạng 1 Gbps: mức Tiết kiệm chạy đủ khung; mức Mượt bị giới hạn; mạng 100 Mbps thì chỉ vài khung/s.
        long gigabit = Bandwidth.DefaultBudgetBps(1_000_000_000), fast = Bandwidth.DefaultBudgetBps(100_000_000);
        Assert.Equal(StreamPresets.PresentLow.Fps, Bandwidth.EffectiveFps(StreamPresets.PresentLow, 40, gigabit), 3);
        Assert.True(Bandwidth.EffectiveFps(StreamPresets.PresentHigh, 40, gigabit) < StreamPresets.PresentHigh.Fps);
        Assert.True(Bandwidth.EffectiveFps(StreamPresets.PresentMedium, 40, fast) < 2);
        Assert.True(Bandwidth.WorstCaseMbps(StreamPresets.PresentMedium, 40) > Bandwidth.WorstCaseMbps(StreamPresets.PresentLow, 40));
    }

    [Fact]
    public void Teacher_Settings_Remember_Quality_And_Display()
    {
        using var dir = new TempDir();
        var fresh = new TeacherSettings();
        Assert.Equal(("medium", "medium", ""), (fresh.PresentQuality, fresh.ControlQuality, fresh.PresentDisplay));
        fresh.PresentQuality = "high";
        fresh.ControlQuality = "low";
        fresh.PresentDisplay = @"\\.\DISPLAY2";
        fresh.Save(dir.File("teacher.json"));
        var loaded = TeacherSettings.LoadOrDefault(dir.File("teacher.json"));
        Assert.Equal(("high", "low", @"\\.\DISPLAY2"), (loaded.PresentQuality, loaded.ControlQuality, loaded.PresentDisplay));
    }

    // ───────────── Streamer ─────────────

    [Fact]
    public async Task Streamer_Captures_The_Chosen_Region_And_Honours_Pacing()
    {
        var capturer = new FakeCapturer();
        int sends = 0;
        var region = new ScreenRect(-1920, 0, 1920, 1080);
        var streamer = new ThumbnailStreamer(capturer, (_, _) => { Interlocked.Increment(ref sends); capturer.Content++; return Task.CompletedTask; }, Log.Null)
        {
            Region = () => region,
            QualityRange = (30, 65),
            PaceAfterSend = _ => TimeSpan.FromMilliseconds(300), // ngân sách chỉ cho ~3 khung/s
        };
        Assert.InRange(streamer.Quality, 30, 65);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1000));
        try { await streamer.RunAsync(640, TimeSpan.FromMilliseconds(20), "p1", cts.Token); } catch (OperationCanceledException) { }
        Assert.Equal(region, capturer.LastRegion);
        Assert.InRange(sends, 2, 5); // không phải ~50 khung như nhịp 20 ms
        Assert.InRange(streamer.Quality, 30, 65);
    }

    // ───────────── Fanout ─────────────

    private sealed class FakeLinks
    {
        public readonly ConcurrentDictionary<string, ConcurrentQueue<byte>> Got = new();
        public readonly ConcurrentDictionary<string, TaskCompletionSource> Gates = new();
        public readonly ConcurrentDictionary<string, bool> Fail = new();

        public async Task<bool> SendAsync(string machine, byte[] payload, CancellationToken ct)
        {
            if (Gates.TryGetValue(machine, out var gate)) await gate.Task.WaitAsync(ct);
            if (Fail.ContainsKey(machine)) return false;
            Got.GetOrAdd(machine, _ => new()).Enqueue(payload[0]);
            return true;
        }

        public byte[] Frames(string machine) => Got.TryGetValue(machine, out var q) ? q.ToArray() : [];
    }

    [Fact]
    public async Task Fanout_Does_Not_Wait_For_A_Slow_Machine_And_Sends_It_Only_The_Newest_Frame()
    {
        var links = new FakeLinks();
        using var fanout = new FrameFanout(links.SendAsync, quorum: 0.8);
        for (int i = 1; i <= 10; i++) fanout.Add($"PC{i:00}");
        var slow = new TaskCompletionSource();
        links.Gates["PC10"] = slow; // máy chậm: kẹt ở khung đầu

        for (byte f = 1; f <= 5; f++)
            await fanout.PublishAsync([f]).WaitAsync(TimeSpan.FromSeconds(5)); // 9/10 máy đủ quorum 80%: không chờ PC10

        // Mỗi máy chỉ giữ khung mới nhất: lúc máy test bận, máy nhanh cũng có thể bỏ khung giữa chừng. Điều phải đúng:
        // khung tới theo thứ tự tăng dần và kết thúc ở khung mới nhất.
        await Wait.UntilAsync(() => links.Frames("PC01").LastOrDefault() == 5, TimeSpan.FromSeconds(5), "máy nhanh nhận khung mới nhất");
        var fast = links.Frames("PC01");
        Assert.Equal(fast.Order().Distinct(), fast);
        Assert.Empty(links.Frames("PC10"));

        slow.SetResult(); // máy chậm thông: nhận khung đang gửi dở rồi nhảy thẳng tới khung mới nhất
        await Wait.UntilAsync(() => links.Frames("PC10").LastOrDefault() == 5, TimeSpan.FromSeconds(5), "máy chậm nhận khung mới nhất");
        var behind = links.Frames("PC10");
        Assert.InRange(behind.Length, 1, 2); // khung đang kẹt (nếu đã bắt đầu gửi) + khung mới nhất, không dồn cả hàng đợi
        Assert.Equal(behind.Order().Distinct(), behind);
        Assert.True(fanout.FramesSkipped >= 3);
        Assert.Equal(10, fanout.Count);
    }

    [Fact]
    public async Task Fanout_Waits_When_Most_Machines_Are_Slow_So_The_Capturer_Backs_Off()
    {
        var links = new FakeLinks();
        using var fanout = new FrameFanout(links.SendAsync, quorum: 0.8);
        var gate = new TaskCompletionSource();
        for (int i = 1; i <= 5; i++)
        {
            fanout.Add($"PC{i}");
            if (i >= 2) links.Gates[$"PC{i}"] = gate; // 4/5 máy nghẽn: mạng nghẽn thật
        }
        var publish = fanout.PublishAsync([1]);
        await Task.Delay(200);
        Assert.False(publish.IsCompleted);
        gate.SetResult();
        await publish.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Fanout_Late_Joiner_Gets_Last_Frame_And_Failed_Machine_Is_Dropped()
    {
        var links = new FakeLinks();
        using var fanout = new FrameFanout(links.SendAsync);
        var dropped = new ConcurrentQueue<string>();
        fanout.ViewerDropped += dropped.Enqueue;
        fanout.Add("PC01");
        fanout.Add("PC02");
        links.Fail["PC02"] = true;
        await fanout.PublishAsync([7]).WaitAsync(TimeSpan.FromSeconds(5)); // máy lỗi không làm treo
        await Wait.UntilAsync(() => !dropped.IsEmpty, TimeSpan.FromSeconds(5), "bỏ máy lỗi");
        Assert.Equal(["PC02"], dropped);
        Assert.Equal(["PC01"], fanout.Viewers);

        fanout.Add("PC03"); // vào giữa chừng
        await Wait.UntilAsync(() => links.Frames("PC03").Length == 1, TimeSpan.FromSeconds(5), "máy mới nhận khung gần nhất");
        Assert.Equal([7], links.Frames("PC03"));
        Assert.Equal(2, fanout.Count);
        Assert.True(fanout.BytesSent >= 2);
    }

    [Fact]
    public async Task Fanout_Removing_Stuck_Machines_Releases_The_Waiting_Frame()
    {
        var links = new FakeLinks();
        using var fanout = new FrameFanout(links.SendAsync, quorum: 1.0);
        fanout.Add("PC01");
        fanout.Add("PC02");
        links.Gates["PC02"] = new TaskCompletionSource();
        var publish = fanout.PublishAsync([1]);
        await Task.Delay(100);
        Assert.False(publish.IsCompleted);
        fanout.Remove("PC02"); // máy tắt giữa buổi chiếu
        await publish.WaitAsync(TimeSpan.FromSeconds(5));
        fanout.Dispose();
        await fanout.PublishAsync([2]).WaitAsync(TimeSpan.FromSeconds(1)); // đã dừng: không treo
    }
}

/// <summary>Máy HS nhiều màn hình: control.start báo danh sách màn hình, chụp đúng màn hình, đổi tọa độ chuột.</summary>
public class MultiDisplayControlTests : IAsyncLifetime
{
    private const string Room = "PHONG-MD";
    private readonly TempDir _dir = new();
    private readonly TeacherIdentity _identity = TeacherIdentity.CreateEphemeral();
    private readonly CancellationTokenSource _cts = new();
    private TeacherServer _server = null!;

    private static readonly IReadOnlyList<DisplayInfo> TwoScreens = Displays.Sort(
    [
        new(@"\\.\DISPLAY1", 0, 0, 1920, 1080, true),
        new(@"\\.\DISPLAY2", 1920, 0, 1280, 1024, false),
    ]);

    public Task InitializeAsync()
    {
        _server = new TeacherServer(_identity, new TeacherSettings
        {
            RoomId = Room, ListenAddress = "127.0.0.1", TlsPort = 0, DiscoveryPort = 0, HeartbeatSeconds = 1,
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

    private AgentClient StartAgent(FakeCapturer capturer, FakeInjector injector, IReadOnlyList<DisplayInfo> displays)
    {
        var agent = new AgentClient(new AgentOptions
        {
            Config = new StudentConfig { RoomId = Room, TeacherFingerprint = _identity.Fingerprint, TeacherHost = "127.0.0.1", TeacherPort = _server.TlsPort },
            MachineName = "PC01",
            UserName = "HS\\hocsinh",
            HelperPipeName = "QLPM.Test.none." + Guid.NewGuid().ToString("N"),
            ScreenCapturer = capturer,
            InputInjector = injector,
            MacAddresses = ["00:11:22:33:44:55"],
            Displays = () => displays,
        }, Log.Null);
        _ = Task.Run(() => agent.RunAsync(_cts.Token));
        return agent;
    }

    [Fact]
    public async Task Control_Start_Lists_Displays_Captures_The_Chosen_One_And_Maps_Mouse()
    {
        var capturer = new FakeCapturer();
        var injector = new FakeInjector();
        StartAgent(capturer, injector, TwoScreens);
        await Wait.UntilAsync(() => _server.Students.Any(s => s.MachineName == "PC01"), TimeSpan.FromSeconds(10), "PC01 kết nối");

        var start = await _server.SendCommandAsync("PC01", CommandTypes.ControlStart,
            CommandArgs.ToElement(ControlArgs.From("s1", StreamPresets.ControlMedium, @"\\.\DISPLAY2")));
        Assert.True(start.Ok, start.Error);
        var info = CommandArgs.Read<ControlStartResult>(start.Data);
        Assert.NotNull(info?.Displays);
        Assert.Equal(2, info!.Displays!.Count);
        Assert.Equal(@"\\.\DISPLAY2", info.Display);
        Assert.Equal("Màn hình 2 · 1280×1024", info.Displays[1].Label);
        await Wait.UntilAsync(() => capturer.LastRegion == new ScreenRect(1920, 0, 1280, 1024), TimeSpan.FromSeconds(5), "chụp màn hình 2");

        // Giữa ảnh màn hình 2 → pixel (1920 + 640, 512) trên màn hình ảo 3200×1080.
        await _server.SendInputAsync("PC01", new InputMessage("s1", [new InputEvent(InputKinds.Move, 32768, 32768)]));
        await Wait.UntilAsync(() => !injector.Events.IsEmpty, TimeSpan.FromSeconds(5), "chuột tới máy HS");
        Assert.True(injector.Events.TryPeek(out var move));
        Assert.InRange(move!.X * 3200 / 65536, 2559, 2561);
        Assert.InRange(move.Y * 1080 / 65536, 511, 513);

        // "Tất cả màn hình": chụp màn hình ảo, tọa độ giữ nguyên.
        Assert.True((await _server.SendCommandAsync("PC01", CommandTypes.ControlStart,
            CommandArgs.ToElement(ControlArgs.From("s1", StreamPresets.ControlMedium, Displays.All)))).Ok);
        await Wait.UntilAsync(() => capturer.LastRegion is null, TimeSpan.FromSeconds(5), "chụp toàn màn hình ảo");
        injector.Events.Clear();
        await _server.SendInputAsync("PC01", new InputMessage("s1", [new InputEvent(InputKinds.Move, 1000, 2000)]));
        await Wait.UntilAsync(() => !injector.Events.IsEmpty, TimeSpan.FromSeconds(5), "chuột tới máy HS");
        Assert.True(injector.Events.TryPeek(out move));
        Assert.Equal((1000, 2000), (move!.X, move.Y));
    }

    [Fact]
    public async Task Single_Display_Machine_Reports_No_Choice_And_Old_Console_Args_Capture_Everything()
    {
        var capturer = new FakeCapturer();
        var injector = new FakeInjector();
        StartAgent(capturer, injector, [new DisplayInfo(@"\\.\DISPLAY1", 0, 0, 1920, 1080, true)]);
        await Wait.UntilAsync(() => _server.Students.Any(s => s.MachineName == "PC01"), TimeSpan.FromSeconds(10), "PC01 kết nối");

        var start = await _server.SendCommandAsync("PC01", CommandTypes.ControlStart, CommandArgs.ToElement(new ControlArgs("s2")));
        Assert.True(start.Ok, start.Error);
        Assert.Single(CommandArgs.Read<ControlStartResult>(start.Data)!.Displays!);
        await Wait.UntilAsync(() => Volatile.Read(ref capturer.Captures) > 0, TimeSpan.FromSeconds(5), "đã chụp");
        Assert.Null(capturer.LastRegion);
    }
}
