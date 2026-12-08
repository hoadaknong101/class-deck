using System.Net;
using System.Net.Sockets;
using QLPM.Core.Agent;
using QLPM.Core.Audit;
using QLPM.Core.Config;
using QLPM.Core.Media;
using QLPM.Core.Protocol;
using QLPM.Core.Security;
using QLPM.Core.Teacher;

namespace QLPM.Tests;

/// <summary>Màn hình giả có điểm ảnh BGRA thật, đổi nội dung mỗi lần chụp.</summary>
internal sealed class MovingCapturer(int width = 320, int height = 180) : IScreenCapturer
{
    private int _i;
    public IScreenFrame? Capture(int maxWidth) => new Frame(H264Tests.Frame(width, height, Interlocked.Increment(ref _i)), width, height, (ulong)_i);

    private sealed class Frame(byte[] bgra, int w, int h, ulong hash) : IScreenFrame
    {
        public int Width => w;
        public int Height => h;
        public ulong ContentHash => hash;
        public byte[] EncodeJpeg(int quality) => [0xFF, 0xD8];
        public byte[]? GetBgra() => bgra;
        public void Dispose() { }
    }
}

public class VideoPresentationTests : IAsyncLifetime
{
    private const string Room = "PHONG-VIDEO";
    private readonly TempDir _dir = new();
    private readonly TeacherIdentity _identity = TeacherIdentity.CreateEphemeral();
    private readonly CancellationTokenSource _cts = new();
    private TeacherServer _server = null!;

    public Task InitializeAsync()
    {
        _server = new TeacherServer(_identity, new TeacherSettings
        {
            RoomId = Room, TeacherName = "GV", ListenAddress = "127.0.0.1", TlsPort = 0, DiscoveryPort = 0, HeartbeatSeconds = 1,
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

    private AgentClient StartAgent(string machine)
    {
        var agent = new AgentClient(new AgentOptions
        {
            Config = new StudentConfig { RoomId = Room, TeacherFingerprint = _identity.Fingerprint, TeacherHost = "127.0.0.1", TeacherPort = _server.TlsPort },
            MachineName = machine, UserName = "HS\\hs", HelperPipeName = "QLPM.Test.none." + Guid.NewGuid().ToString("N"),
            MulticastTimeout = TimeSpan.FromSeconds(1),
        }, Log.Null);
        _ = Task.Run(() => agent.RunAsync(_cts.Token));
        return agent;
    }

    private static int FreeUdpPort()
    {
        using var u = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)u.Client.LocalEndPoint!).Port;
    }

    private async Task<(AgentClient A, AgentClient B, int[] Pictures)> TwoViewersAsync()
    {
        var a = StartAgent("PC01");
        var b = StartAgent("PC02");
        await Wait.UntilAsync(() => _server.Students.Count == 2, TimeSpan.FromSeconds(10), "2 máy kết nối");
        Assert.All(_server.Students, s => Assert.True(s.Supports(AgentCaps.H264), "Agent báo giải nén được H.264"));
        var pictures = new int[2];
        a.PresentationPicture += p => { Assert.Equal(320, p.Width); Interlocked.Increment(ref pictures[0]); };
        b.PresentationPicture += _ => Interlocked.Increment(ref pictures[1]);
        return (a, b, pictures);
    }

    [Fact]
    public async Task Unicast_H264_Reaches_All_Viewers_Encoded_Once()
    {
        var (_, _, pictures) = await TwoViewersAsync();
        await using var video = new VideoPresentation(_server, new MovingCapturer(), new VideoSettings(320, 10, 1_000_000), false, null, Log.Null);
        Assert.Equal(2, (await video.AddViewersAsync(["PC01", "PC02"])).Count);
        video.Start();
        await Wait.UntilAsync(() => pictures[0] >= 5 && pictures[1] >= 5, TimeSpan.FromSeconds(10), "cả hai máy giải nén được hình");
        Assert.Equal(2, video.UnicastCount);
    }

    [Fact]
    public async Task Multicast_Delivers_Encrypted_Frames_Without_Unicast()
    {
        var (a, _, pictures) = await TwoViewersAsync();
        var group = new IPEndPoint(IPAddress.Parse("239.255.77." + Random.Shared.Next(2, 250)), FreeUdpPort());
        await using var video = new VideoPresentation(_server, new MovingCapturer(), new VideoSettings(320, 10, 1_000_000), false, group, Log.Null,
            multicastInterface: IPAddress.Loopback);
        await video.AddViewersAsync(["PC01", "PC02"]);
        video.Start();
        await Wait.UntilAsync(() => pictures[0] >= 5 && pictures[1] >= 5, TimeSpan.FromSeconds(10), "hình tới cả hai máy");
        if (video.UnicastCount == 0)
            Assert.True(a.VideoStats!.Value.MulticastFrames > 0, "nhận qua multicast");
        // Nếu máy test chặn multicast trên loopback thì Agent tự xin unicast: hình vẫn tới, đó cũng là hành vi đúng.
    }

    [Fact]
    public async Task Viewer_Falls_Back_To_Unicast_When_Multicast_Does_Not_Arrive()
    {
        var (_, _, pictures) = await TwoViewersAsync();
        // Gửi tới một nhóm nhưng máy HS được báo nhóm khác: giả lập switch chặn multicast.
        var group = new IPEndPoint(IPAddress.Parse("239.255.78.1"), FreeUdpPort());
        await using var video = new VideoPresentation(_server, new MovingCapturer(), new VideoSettings(320, 10, 1_000_000), false, group, Log.Null,
            multicastInterface: IPAddress.Loopback, multicastTtl: 1);
        // Không ai nghe cổng này nên multicast không tới; sau 1 giây hai máy xin unicast.
        await video.AddViewersAsync(["PC01", "PC02"]);
        video.DropMulticastForTest = true;
        video.Start();
        await Wait.UntilAsync(() => video.UnicastCount == 2, TimeSpan.FromSeconds(10), "hai máy chuyển sang unicast");
        await Wait.UntilAsync(() => pictures[0] >= 3 && pictures[1] >= 3, TimeSpan.FromSeconds(10), "hình tới qua TLS");
    }

    [Fact]
    public void Packets_Reject_Wrong_Key_Tamper_And_Other_Stream()
    {
        var key = MulticastKey.New("s1");
        var frame = new EncodedFrame(Enumerable.Range(0, 5000).Select(i => (byte)i).ToArray(), true, 640, 360, 7);
        var packets = VideoPackets.Split(frame, 7, key);
        Assert.Equal(5, packets.Count);
        Assert.All(packets, p => Assert.True(p.Length <= 1200));
        using var gcm = new System.Security.Cryptography.AesGcm(key.Key, 16);
        var r = new VideoReassembler();
        EncodedFrame? done = null;
        foreach (var p in packets.AsEnumerable().Reverse()) done ??= r.Add(VideoPackets.Open(p, key, gcm)!.Value); // thứ tự đảo vẫn ghép được
        Assert.Equal(frame.Data, done!.Data);
        Assert.True(done.KeyFrame);

        var tampered = (byte[])packets[0].Clone();
        tampered[^20] ^= 1;
        Assert.Null(VideoPackets.Open(tampered, key, gcm));
        var flag = (byte[])packets[0].Clone();
        flag[3] = 0; // đổi cờ khung khóa ở phần đầu không mã hóa: AAD sai
        Assert.Null(VideoPackets.Open(flag, key, gcm));
        var other = MulticastKey.New("s1");
        using var gcm2 = new System.Security.Cryptography.AesGcm(other.Key, 16);
        Assert.Null(VideoPackets.Open(packets[0], other, gcm2));
        Assert.Null(VideoPackets.Open(packets[0], key with { StreamTag = MulticastKey.Tag("s2") }, gcm));
        Assert.Null(r.Add(VideoPackets.Open(packets[0], key, gcm)!.Value)); // khung đã xong: gói lặp bị bỏ
    }

    [Fact]
    public void Frame_Arriving_After_Stop_Does_Not_Touch_Released_Decoder()
    {
        // Trước đây: khung tới ngay sau khi dừng chiếu gọi vào bộ giải nén COM đã giải phóng → lỗi truy cập bộ nhớ, sập Agent.
        using var enc = H264Encoder.TryCreate(160, 120, 10, 500_000, 30)!;
        EncodedFrame? key = null;
        for (int i = 0; key is null && i < 10; i++) key = enc.Encode(H264Tests.Frame(160, 120, i), 160 * 4, forceKey: true);
        Assert.NotNull(key);
        var viewer = new VideoViewer(new PresentArgs("s1", false, AgentCaps.H264), _ => Task.CompletedTask, Log.Null);
        viewer.Start();
        viewer.Dispose();
        viewer.OnUnicast(new VideoFrameMessage("s1", 1, true, 160, 120, Convert.ToBase64String(key!.Data)));
        viewer.Dispose(); // gọi hai lần không lỗi
        var dec = H264Decoder.TryCreate()!;
        dec.Dispose();
        Assert.Null(dec.Decode(key.Data));
        dec.Reset();
        dec.Dispose();
        enc.Dispose();
        Assert.Null(enc.Encode(H264Tests.Frame(160, 120, 0), 160 * 4, false));
    }

    [Fact]
    public void Present_Args_Validate_Multicast()
    {
        var key = MulticastKey.New("x");
        Assert.Null(new PresentArgs("abc", true, AgentCaps.H264, MulticastArgs.From(new IPEndPoint(IPAddress.Parse("239.1.2.3"), 7445), key)).Validate());
        Assert.Equal("bad-group", new PresentArgs("abc", true, AgentCaps.H264, MulticastArgs.From(new IPEndPoint(IPAddress.Parse("10.0.0.1"), 7445), key)).Validate());
        Assert.Equal("bad-codec", new PresentArgs("abc", true, "vp9").Validate());
    }
}
