using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using QLPM.Core.Agent;
using QLPM.Core.Audit;
using QLPM.Core.Classroom;
using QLPM.Core.Config;
using QLPM.Core.Net;
using QLPM.Core.Protocol;
using QLPM.Core.Security;
using QLPM.Core.Teacher;

namespace QLPM.Tests;

/// <summary>Máy học sinh vào trễ, rớt mạng hoặc khởi động lại giữa giờ thi: Console và Agent thật trên loopback.</summary>
public class QuizReconnectTests : IAsyncLifetime
{
    private const string Room = "PHONG-TEST";
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(15);
    private readonly TempDir _dir = new();
    private readonly TeacherIdentity _identity = TeacherIdentity.CreateEphemeral();
    private readonly CancellationTokenSource _cts = new();
    private TeacherServer _server = null!;
    private AuditLog _audit = null!;
    private QuizBook _book = null!;
    private QuizResync _resync = null!;

    public Task InitializeAsync()
    {
        _audit = new AuditLog(_dir.File("audit.jsonl"));
        _book = new QuizBook(_dir.File("quiz"));
        _resync = new QuizResync(_book, () => _server, _audit, Log.Null);
        _server = StartServer(0, 0);
        return Task.CompletedTask;
    }

    private TeacherServer StartServer(int tls, int discovery)
    {
        var server = new TeacherServer(_identity, new TeacherSettings
        {
            RoomId = Room, TeacherName = "GV-TEST", ListenAddress = "127.0.0.1", TlsPort = tls, DiscoveryPort = discovery, HeartbeatSeconds = 1,
        }, _audit, Log.Null) { QuizHandler = _book.Accept, QuizJoinHandler = _book.Join };
        server.StudentChanged += info => _ = _resync.OnMachineAsync(info); // như MainWindow
        server.Start();
        return server;
    }

    public async Task DisposeAsync()
    {
        _cts.Cancel();
        await _server.DisposeAsync();
        _identity.Dispose();
        _dir.Dispose();
    }

    private AgentClient StartAgent(string machine, CancellationToken? ct = null, ConcurrentQueue<QuizSession>? started = null, Action<AgentClient>? before = null)
    {
        var agent = new AgentClient(new AgentOptions
        {
            Config = new StudentConfig
            {
                RoomId = Room, TeacherFingerprint = _identity.Fingerprint, TeacherHost = "127.0.0.1", TeacherPort = _server.TlsPort, DiscoveryPort = _server.DiscoveryPort,
            },
            MachineName = machine, UserName = "HS\\hocsinh", HelperPipeName = "QLPM.Test.none", MaxBackoff = TimeSpan.FromSeconds(1),
            AssignmentRoot = _dir.File("bai-tap-" + machine), ResultRoot = _dir.File("ket-qua-" + machine), QuizAckTimeout = TimeSpan.FromSeconds(2),
        }, Log.Null);
        if (started is not null) agent.QuizStarted += started.Enqueue;
        before?.Invoke(agent);
        _ = Task.Run(() => agent.RunAsync(ct ?? _cts.Token));
        return agent;
    }

    private Task Online(string machine) => Wait.UntilAsync(() => _server.Students.Any(s => s.Online && s.MachineName == machine), Soon, machine + " kết nối");
    private Task Offline(string machine) => Wait.UntilAsync(() => _server.Students.All(s => s.MachineName != machine), Soon, machine + " ngắt");

    private QuizRecord Session(params (string Machine, string Name)[] seats)
    {
        var parsed = QuizText.Parse("Câu 1: 1 + 1 = ?\nA. 1\n*B. 2\n\nCâu 2: 2 + 2 = ?\n*A. 4\nB. 5\n", requireAnswers: true);
        var args = new QuizStartArgs(StreamIds.New(), "Thi ca", parsed.Questions.Select(q => q.Question).ToList(), DurationMinutes: 10);
        var r = _book.OpenSession(args, parsed.Questions, null, "c1", "7A", "p1", ["Nguyễn Văn An", "Trần Thị Bình"], false, seats.Select(s => s.Machine));
        foreach (var (machine, name) in seats) Assert.Null(_book.Join(machine, new QuizJoinMessage(args.Id, name)).Error);
        return r;
    }

    [Fact]
    public async Task Late_Machine_After_Extension_Keeps_Working_Instead_Of_Submitting_Blank()
    {
        var r = Session(("PC01", "Nguyễn Văn An"));
        _book.Begin(r.Args.Id);
        // Ca 10 phút đã chạy 12 phút, GV cộng 5 phút: máy vào lúc này còn 3 phút
        r.StartedAt = DateTimeOffset.UtcNow.AddMinutes(-12);
        Assert.Equal(5, _book.Extend(r.Args.Id, 5));
        var started = new ConcurrentQueue<QuizSession>();
        StartAgent("PC01", started: started);
        await Wait.UntilAsync(() => started.Count == 1, Soon, "máy vào trễ nhận đề");
        await Task.Delay(2500);
        var session = started.Single();
        Assert.False(session.Submitted);
        Assert.Equal("Nguyễn Văn An", session.FixedName);
        Assert.InRange((session.EndsAt!.Value - DateTimeOffset.UtcNow).TotalMinutes, 2.8, 3.1);
        Assert.False(_book.Get(r.Args.Id)!.Results.ContainsKey("PC01"));
    }

    [Fact]
    public async Task Exam_With_Images_Reaches_The_Machine()
    {
        // Đề ở đúng giới hạn ảnh của thư viện đề: trước đây lệnh ký quá 256 KB bị máy HS từ chối ("malformed")
        var png = new byte[QuizKinds.MaxImageChars / 4 * 3];
        new Random(1).NextBytes(png);
        byte[] magic = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        magic.CopyTo(png, 0);
        string image = Convert.ToBase64String(png);
        int count = QuizKinds.MaxTotalImageChars / image.Length;
        var questions = Enumerable.Range(1, 60).Select(i => new QuizQuestion("q" + i, new string('ế', 300), ["Đúng", "Sai"], Image: i <= count ? image : null)).ToList();
        var args = new QuizStartArgs(StreamIds.New(), "Đề có ảnh", questions);
        Assert.Null(args.Validate());
        var started = new ConcurrentQueue<QuizSession>();
        StartAgent("PC01", started: started);
        await Online("PC01");
        var result = await _server.SendCommandAsync("PC01", CommandTypes.QuizStart, CommandArgs.ToElement(args));
        Assert.True(result.Ok, result.Error);
        Assert.Equal(image, started.Single().Args.Questions[0].Image);
        // nhật ký chỉ ghi dấu vân tay của đề, không chép cả ảnh
        Assert.True(new FileInfo(_audit.FilePath).Length < 100_000);
        Assert.Null(AuditLog.Verify(_audit.FilePath));
    }

    [Fact]
    public async Task Late_Machine_Joins_Paused_Exam_Paused()
    {
        var r = Session(("PC01", "Nguyễn Văn An"));
        _book.Begin(r.Args.Id);
        r.StartedAt = DateTimeOffset.UtcNow.AddMinutes(-15);
        r.PausedAt = DateTimeOffset.UtcNow.AddMinutes(-9); // làm 6 phút rồi dừng 9 phút: còn 4 phút
        var started = new ConcurrentQueue<QuizSession>();
        StartAgent("PC01", started: started);
        await Wait.UntilAsync(() => started.Count == 1, Soon, "nhận đề");
        await Task.Delay(1500);
        var session = started.Single();
        Assert.True(session.IsPaused);
        Assert.False(session.Submitted);
        Assert.InRange((session.EndsAt!.Value - DateTimeOffset.UtcNow).TotalMinutes, 3.9, 4.1);
        // làm tiếp: máy HS và Console tính cùng một giờ kết thúc
        Assert.True(_book.SetPaused(r.Args.Id, false));
        Assert.True((await _server.SendCommandAsync("PC01", CommandTypes.QuizPause, CommandArgs.ToElement(new QuizPauseArgs(r.Args.Id, false, r.PausedSeconds)))).Ok);
        Assert.False(session.IsPaused);
        Assert.True((session.EndsAt!.Value - r.Deadline).Duration() < TimeSpan.FromSeconds(3), $"{session.EndsAt} / {r.Deadline}");
    }

    [Fact]
    public async Task Restarted_Agent_Resumes_With_Saved_Answers()
    {
        var r = Session(("PC01", "Nguyễn Văn An"));
        _book.Begin(r.Args.Id);
        using var first = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        var started = new ConcurrentQueue<QuizSession>();
        var agent = StartAgent("PC01", first.Token, started);
        await Wait.UntilAsync(() => started.Count == 1, Soon, "nhận đề");
        agent.SaveQuizAnswers(r.Args.Id, "x", new() { ["q1"] = [1] });
        await Wait.UntilAsync(() => r.Results.ContainsKey("PC01"), Soon, "lưu tạm");
        first.Cancel();
        await Offline("PC01");

        var again = new ConcurrentQueue<QuizSession>();
        var agent2 = StartAgent("PC01", started: again);
        await Wait.UntilAsync(() => again.Count == 1, Soon, "nhận lại đề");
        var session = again.Single();
        Assert.Equal([1], session.Answers["q1"]);
        Assert.Equal("Nguyễn Văn An", session.FixedName);
        // hết giờ / thu bài mà HS chưa bấm gì thêm: phần đã làm vẫn được tính
        // máy chạy test đang bận thì phản hồi có thể tới sau hạn 2 giây: bài thành "đang chờ gửi" rồi mới có điểm, nên chờ kết quả cuối
        var finished = new ConcurrentQueue<QuizOutcome>();
        agent2.QuizFinished += finished.Enqueue;
        await agent2.SubmitQuizAsync(r.Args.Id, "", null, CancellationToken.None);
        await Wait.UntilAsync(() => finished.Any(o => o.Error != "queued"), Soon, "máy GV trả lời bài nộp");
        var outcome = finished.Last();
        Assert.True(outcome.Ok, outcome.Error);
        Assert.Equal(1, outcome.Score);
    }

    [Fact]
    public async Task Machine_Offline_During_Pause_And_Stop_Catches_Up()
    {
        var r = Session(("PC01", "Nguyễn Văn An"));
        _book.Begin(r.Args.Id);
        var started = new ConcurrentQueue<QuizSession>();
        var agent = StartAgent("PC01", started: started);
        await Wait.UntilAsync(() => started.Count == 1, Soon, "nhận đề");
        var session = started.Single();
        agent.SaveQuizAnswers(r.Args.Id, "x", new() { ["q1"] = [1] });

        // rớt mạng, GV cộng giờ và tạm dừng trong lúc đó
        var (tls, udp) = (_server.TlsPort, _server.DiscoveryPort);
        await _server.DisposeAsync();
        _book.Extend(r.Args.Id, 5);
        _book.SetPaused(r.Args.Id, true);
        _server = StartServer(tls, udp);
        await Wait.UntilAsync(() => session.IsPaused, Soon, "máy nối lại thấy tạm dừng");
        Assert.Equal(5, session.ExtraMinutes);
        Assert.Single(started); // không mở thêm cửa sổ thi

        // rớt mạng lần nữa, GV thu bài
        await _server.DisposeAsync();
        _book.SetPaused(r.Args.Id, false);
        _book.Stop(r.Args.Id);
        _server = StartServer(tls, udp);
        await Wait.UntilAsync(() => r.Submitted("PC01"), Soon, "bài được thu khi nối lại");
        Assert.Equal(1, r.Results["PC01"].Score);
    }

    [Fact]
    public async Task Offline_Lobby_Machine_Gets_Lobby_Then_Closes_When_Canceled()
    {
        var parsed = QuizText.Parse("Câu 1: 1 + 1 = ?\nA. 1\n*B. 2\n", requireAnswers: true);
        var args = new QuizStartArgs(StreamIds.New(), "Thi ca", parsed.Questions.Select(q => q.Question).ToList());
        _book.OpenSession(args, parsed.Questions, null, "c1", "7A", "p1", ["Nguyễn Văn An"], false, ["PC01"]);
        var lobbies = new ConcurrentQueue<QuizLobby>();
        var closed = new ConcurrentQueue<string>();
        StartAgent("PC01", before: a => { a.QuizLobbyOpened += lobbies.Enqueue; a.QuizLobbyClosed += closed.Enqueue; });
        await Wait.UntilAsync(() => lobbies.Count == 1, Soon, "phòng chờ mở khi máy kết nối");

        var (tls, udp) = (_server.TlsPort, _server.DiscoveryPort);
        await _server.DisposeAsync();
        Assert.True(_book.Cancel(args.Id));
        _server = StartServer(tls, udp);
        await Wait.UntilAsync(() => closed.Contains(args.Id), Soon, "phòng chờ của ca đã hủy đóng lại");
    }

    [Fact]
    public async Task Final_Is_Resent_On_Same_Connection_When_Ack_Is_Lost()
    {
        var r = Session(("PC01", "Nguyễn Văn An"));
        _book.Begin(r.Args.Id);
        var started = new ConcurrentQueue<QuizSession>();
        var outcomes = new ConcurrentQueue<QuizOutcome>();
        var agent = StartAgent("PC01", started: started, before: a => a.QuizFinished += outcomes.Enqueue);
        await Wait.UntilAsync(() => started.Count == 1, Soon, "nhận đề");
        // Console bỏ bản nộp vì máy đang chờ duyệt lại
        bool approved = false;
        _server.Authorize = _ => Volatile.Read(ref approved);
        var first = await agent.SubmitQuizAsync(r.Args.Id, "", new() { ["q1"] = [1], ["q2"] = [0] }, CancellationToken.None);
        Assert.Equal("queued", first.Error);
        Volatile.Write(ref approved, true);
        await Wait.UntilAsync(() => r.Submitted("PC01"), Soon, "bài tới máy GV không cần kết nối lại");
        await Wait.UntilAsync(() => outcomes.Count == 2, Soon, "báo kết quả thật");
        Assert.Equal([null, 2.0], outcomes.Select(o => o.Score));
        await Task.Delay(1000);
        Assert.Equal(2, outcomes.Count); // mỗi trạng thái báo một lần
    }

    [Fact]
    public async Task Ack_Slower_Than_The_Timeout_Is_Still_Used()
    {
        var r = Session(("PC01", "Nguyễn Văn An"));
        _book.Begin(r.Args.Id);
        // Console bận: lần nào cũng trả lời chậm hơn hạn chờ 2 giây của máy HS
        _server.QuizHandler = (machine, answer) =>
        {
            if (answer.Final) Thread.Sleep(2500);
            return _book.Accept(machine, answer);
        };
        var started = new ConcurrentQueue<QuizSession>();
        var outcomes = new ConcurrentQueue<QuizOutcome>();
        var agent = StartAgent("PC01", started: started, before: a => a.QuizFinished += outcomes.Enqueue);
        await Wait.UntilAsync(() => started.Count == 1, Soon, "nhận đề");
        var first = await agent.SubmitQuizAsync(r.Args.Id, "", new() { ["q1"] = [1], ["q2"] = [0] }, CancellationToken.None);
        Assert.Equal("queued", first.Error);
        await Wait.UntilAsync(() => outcomes.Count == 2, Soon, "nhận phản hồi tới trễ");
        Assert.Equal([null, 2.0], outcomes.Select(o => o.Score));
    }

    [Fact]
    public async Task Student_Moves_Machine_And_Back()
    {
        var r = Session(("PC01", "Nguyễn Văn An"));
        _book.Begin(r.Args.Id);
        var (s1, s2) = (new ConcurrentQueue<QuizSession>(), new ConcurrentQueue<QuizSession>());
        var a1 = StartAgent("PC01", started: s1);
        StartAgent("PC02", started: s2);
        await Wait.UntilAsync(() => s1.Count == 1, Soon, "PC01 nhận đề");
        await Online("PC02");
        a1.SaveQuizAnswers(r.Args.Id, "x", new() { ["q1"] = [1] });
        await Wait.UntilAsync(() => r.Results.ContainsKey("PC01"), Soon, "lưu tạm");

        async Task Move(string to)
        {
            Assert.Null(_book.Assign(r.Args.Id, to, "Nguyễn Văn An", out var from));
            await _server.SendCommandAsync(from!, CommandTypes.QuizStop, CommandArgs.ToElement(new QuizStopArgs(r.Args.Id)));
            _book.Begin(r.Args.Id);
            Assert.True((await QuizResync.StartLateAsync(_server, _book, r, to)).Ok);
        }
        await Move("PC02");
        await Wait.UntilAsync(() => s2.Count == 1, Soon, "PC02 nhận đề");
        Assert.Equal([1], s2.Single().Answers["q1"]); // làm tiếp phần đã có
        await Wait.UntilAsync(() => s1.Single().Accepted == false, Soon, "PC01 biết bài cũ không tính");
        await Move("PC01");
        await Wait.UntilAsync(() => s1.Count == 2, Soon, "PC01 mở lại được bài");
        Assert.False(s1.Last().Submitted);
    }

    [Fact]
    public async Task Unverified_Impostor_Cannot_Kick_The_Real_Machine_Out()
    {
        _server.Authorize = s => s.RemoteAddress == "127.0.0.1"; // máy thật đã duyệt; máy lạ ở địa chỉ khác thì chưa
        StartAgent("PC01");
        await Online("PC01");
        string session = _server.Students.Single().SessionId;

        using var tcp = new TcpClient(new IPEndPoint(IPAddress.Parse("127.0.0.2"), 0));
        await tcp.ConnectAsync(IPAddress.Loopback, _server.TlsPort);
        await using var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
        await ssl.AuthenticateAsClientAsync("x");
        var link = new FramedConnection(ssl);
        await link.SendAsync(new HelloMessage(ProtocolConstants.Version, Room, "PC01", "gia", "0.3.0", "x"), CancellationToken.None);
        Assert.IsType<WelcomeMessage>(await link.ReceiveAsync(CancellationToken.None));
        await link.SendAsync(new HeartbeatMessage(1, DateTimeOffset.UtcNow), CancellationToken.None);
        var bye = Assert.IsType<ByeMessage>(await link.ReceiveAsync(CancellationToken.None));
        Assert.Equal("name-in-use", bye.Reason);
        Assert.Equal(session, _server.Students.Single().SessionId);
    }
}
