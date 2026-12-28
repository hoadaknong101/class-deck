using System.Collections.Concurrent;
using System.Net;
using QLPM.Core.Agent;
using QLPM.Core.Audit;
using QLPM.Core.Config;
using QLPM.Core.Discovery;
using QLPM.Core.Helper;
using QLPM.Core.Protocol;
using QLPM.Core.Security;
using QLPM.Core.Teacher;

namespace QLPM.Tests;

/// <summary>
/// Console ↔ Agent ↔ Helper thật trên loopback (không mở cổng ra mạng, không cần quyền admin).
/// </summary>
public class EndToEndTests : IAsyncLifetime
{
    private const string Room = "PHONG-TEST";
    private readonly TempDir _dir = new();
    private readonly TeacherIdentity _identity = TeacherIdentity.CreateEphemeral();
    private readonly string _pipe = "QLPM.Test." + Guid.NewGuid().ToString("N");
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentQueue<StudentInfo> _changes = new();
    private TeacherServer _server = null!;
    private AuditLog _audit = null!;

    public Task InitializeAsync()
    {
        _audit = new AuditLog(_dir.File("audit.jsonl"));
        _server = new TeacherServer(_identity, new TeacherSettings
        {
            RoomId = Room,
            TeacherName = "GV-TEST",
            ListenAddress = "127.0.0.1",
            TlsPort = 0,
            DiscoveryPort = 0,
            HeartbeatSeconds = 1,
        }, _audit, Log.Null);
        _server.StudentChanged += _changes.Enqueue;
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

    private StudentConfig Config(string? fp = null, bool useDiscovery = false) => new()
    {
        RoomId = Room,
        TeacherFingerprint = fp ?? _identity.Fingerprint,
        TeacherHost = useDiscovery ? "" : "127.0.0.1",
        TeacherPort = _server.TlsPort,
        DiscoveryPort = _server.DiscoveryPort,
    };

    private AgentClient StartAgent(StudentConfig config, string machine = "PC01", CancellationToken? ct = null, IReadOnlyList<string>? caps = null)
    {
        var agent = new AgentClient(new AgentOptions
        {
            Config = config,
            MachineName = machine,
            UserName = "HS\\hocsinh",
            HelperPipeName = _pipe,
            DiscoveryTimeout = TimeSpan.FromSeconds(1),
            DiscoveryTargets = [new IPEndPoint(IPAddress.Loopback, _server.DiscoveryPort)],
            DiscoveryBindAddress = IPAddress.Loopback,
            AssignmentRoot = _dir.File("bai-tap-" + machine),
            ResultRoot = _dir.File("ket-qua-" + machine),
            Caps = caps,
            LessonRoot = _dir.File("lessons-" + machine),
            TeacherFilesRoot = _dir.File("tep-gv-" + machine),
        }, Log.Null);
        _ = Task.Run(() => agent.RunAsync(ct ?? _cts.Token));
        return agent;
    }

    private void StartHelper(string? fp = null, ConcurrentQueue<string>? seen = null)
    {
        var cfg = Config(fp);
        var helper = new HelperPipeServer(_pipe, () => cfg,
            (body, file, _) => { seen?.Enqueue(body.Type); return Task.FromResult(PipeResponse.Success(new { handled = body.Type, account = Environment.UserName, fileHash = file is null ? null : QLPM.Core.Admin.DeployArgs.HashFile(file) })); },
            Log.Null, machineName: "PC01");
        _ = Task.Run(() => helper.RunAsync(_cts.Token));
        // Đợi pipe mở: Agent kết nối trước khi Helper sẵn sàng sẽ (đúng) báo helper-unreachable.
        var probe = new HelperPipeClient(_pipe);
        SpinWait.SpinUntil(probe.Exists, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Agent_Connects_Shows_Name_And_Heartbeats()
    {
        StartAgent(Config());
        await Wait.UntilAsync(() => _server.Students.Any(s => s.MachineName == "PC01"), TimeSpan.FromSeconds(10), "Agent kết nối");
        await Wait.UntilAsync(() => _server.Students.Single().HeartbeatSeq >= 2, TimeSpan.FromSeconds(10), "nhận ≥2 heartbeat");

        var info = _server.Students.Single();
        Assert.Equal("HS\\hocsinh", info.UserName);
        Assert.Equal("127.0.0.1", info.RemoteAddress);
        Assert.True(info.Online);
        Assert.Equal(HelperStatuses.Unreachable, info.HelperStatus); // chưa chạy Helper
    }

    [Fact]
    public async Task Discovery_Finds_Teacher_By_Room_Then_Connects()
    {
        var found = await TeacherDiscovery.FindAsync(Room, _identity.Fingerprint, _server.DiscoveryPort, TimeSpan.FromSeconds(2),
            Log.Null, default, [new IPEndPoint(IPAddress.Loopback, _server.DiscoveryPort)], IPAddress.Loopback);
        Assert.NotNull(found);
        Assert.Equal(_server.TlsPort, found!.Port);

        StartAgent(Config(useDiscovery: true), "PC-DISC");
        await Wait.UntilAsync(() => _server.Students.Any(s => s.MachineName == "PC-DISC"), TimeSpan.FromSeconds(10), "Agent kết nối qua discovery");
    }

    [Fact]
    public async Task Discovery_Ignores_Wrong_Room_And_Wrong_Fingerprint()
    {
        var targets = new[] { new IPEndPoint(IPAddress.Loopback, _server.DiscoveryPort) };
        Assert.Null(await TeacherDiscovery.FindAsync("PHONG-KHAC", _identity.Fingerprint, 0, TimeSpan.FromMilliseconds(700), Log.Null, default, targets, IPAddress.Loopback));
        Assert.Null(await TeacherDiscovery.FindAsync(Room, new string('A', 64), 0, TimeSpan.FromMilliseconds(700), Log.Null, default, targets, IPAddress.Loopback));
    }

    [Fact]
    public async Task Agent_With_Wrong_Pinned_Fingerprint_Never_Connects()
    {
        using var other = TeacherIdentity.CreateEphemeral("khac");
        StartAgent(Config(fp: other.Fingerprint), "PC-BAD");
        await Task.Delay(2500);
        Assert.Empty(_server.Students);
    }

    [Fact]
    public async Task Signed_Command_Roundtrip_Agent_Ping()
    {
        StartAgent(Config());
        await Wait.UntilAsync(() => _server.Students.Any(), TimeSpan.FromSeconds(10), "Agent kết nối");
        var result = await _server.SendCommandAsync("PC01", CommandTypes.AgentPing);
        Assert.True(result.Ok, result.Error);
        Assert.Equal("PC01", result.Data!.Value.GetProperty("machine").GetString());
        Assert.Null(AuditLog.Verify(_audit.FilePath));
        Assert.Contains("command.issued", SharedFile.ReadAllText(_audit.FilePath));
    }

    [Fact]
    public async Task Deploy_Sends_File_Then_Helper_Gets_Local_Copy()
    {
        StartHelper();
        StartAgent(Config());
        await Wait.UntilAsync(() => _server.Students.FirstOrDefault()?.HelperStatus == HelperStatuses.Ok, TimeSpan.FromSeconds(10), "Agent thấy Helper");

        string file = Path.Combine(Path.GetTempPath(), "qlpm-e2e-" + Guid.NewGuid().ToString("N") + ".msi");
        var bytes = new byte[600_000]; // > 2 gói blob
        Random.Shared.NextBytes(bytes);
        File.WriteAllBytes(file, bytes);
        try
        {
            string hash = QLPM.Core.Admin.DeployArgs.HashFile(file);
            string id = StreamIds.New();
            Assert.True(await _server.SendFileAsync("PC01", id, file));
            var args = new QLPM.Core.Admin.DeployArgs(id, "app.msi", bytes.Length, hash, "msi");
            var result = await _server.SendCommandAsync("PC01", CommandTypes.HelperDeploy, CommandArgs.ToElement(args));
            Assert.True(result.Ok, result.Error);
            Assert.Equal(hash, result.Data!.Value.GetProperty("fileHash").GetString());

            // Không có file đã gửi → Agent từ chối, không làm phiền Helper.
            var missing = await _server.SendCommandAsync("PC01", CommandTypes.HelperDeploy, CommandArgs.ToElement(args with { TransferId = StreamIds.New() }));
            Assert.Equal("file-incomplete", missing.Error);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task Files_Push_Spotlight_Inventory_And_Room_Move()
    {
        StartHelper();
        var agent = StartAgent(Config());
        await Wait.UntilAsync(() => _server.Students.Any(s => s.Online), TimeSpan.FromSeconds(10), "Agent kết nối");

        // Gửi tệp, trong thư mục con; gửi lần hai cùng tên thì không ghi đè
        string src = _dir.File("tai-lieu.txt");
        File.WriteAllText(src, "Tài liệu buổi học");
        PushedFiles? pushed = null;
        agent.FilesReceived += f => pushed = f;
        for (int i = 0; i < 2; i++)
        {
            var file = new QLPM.Core.Classroom.AssignmentFile(StreamIds.New(), "tai-lieu.txt", new FileInfo(src).Length, QLPM.Core.Admin.DeployArgs.HashFile(src));
            Assert.True(await _server.SendFileAsync("PC01", file.TransferId, src));
            var push = await _server.SendCommandAsync("PC01", CommandTypes.FilesPush,
                CommandArgs.ToElement(new QLPM.Core.Classroom.FilePushArgs([file], "Tệp từ GV", "Mở tệp này")));
            Assert.True(push.Ok, push.Error);
        }
        string folder = Path.Combine(_dir.File("tep-gv-PC01"), "Tệp từ GV");
        Assert.Equal(2, Directory.GetFiles(folder).Length);
        Assert.Equal("Tài liệu buổi học", File.ReadAllText(Path.Combine(folder, "tai-lieu.txt")));
        Assert.Equal(folder, pushed!.Folder);

        // Thư mục lạ (thoát ra ngoài thư mục tệp GV) bị từ chối
        var bad = new QLPM.Core.Classroom.AssignmentFile(StreamIds.New(), "x.txt", 1, new string('0', 64));
        Assert.Equal("bad-folder", (await _server.SendCommandAsync("PC01", CommandTypes.FilesPush,
            CommandArgs.ToElement(new QLPM.Core.Classroom.FilePushArgs([bad], "..\\..\\Windows")))).Error);

        // Gọi ngẫu nhiên
        QLPM.Core.Classroom.SpotlightArgs? called = null;
        agent.SpotlightReceived += a => called = a;
        var spot = await _server.SendCommandAsync("PC01", CommandTypes.Spotlight, CommandArgs.ToElement(new QLPM.Core.Classroom.SpotlightArgs("Em trả lời câu 2")));
        Assert.True(spot.Ok, spot.Error);
        Assert.Equal("Em trả lời câu 2", called?.Text);

        // Kiểm tra phần cứng/mạng
        var inv = await _server.SendCommandAsync("PC01", CommandTypes.AgentInventory, null, TimeSpan.FromSeconds(30));
        Assert.True(inv.Ok, inv.Error);
        var report = CommandArgs.Read<QLPM.Core.Admin.InventoryReport>(inv.Data);
        Assert.NotNull(report);
        Assert.Equal("PC01", report!.Machine);
        Assert.True(report.RamBytes > 0);
        Assert.True(report.Cores > 0);
        Assert.NotEmpty(report.Disks);

        // Wake-proxy: máy HS phát gói đánh thức trong mạng của nó (MAC quản trị cục bộ, không trùng máy thật nào)
        var wake = await _server.SendCommandAsync("PC01", CommandTypes.AgentWake,
            CommandArgs.ToElement(new QLPM.Core.Net.AgentWakeArgs(["02-51-50-4D-00-01"])), TimeSpan.FromSeconds(15));
        Assert.True(wake.Ok, wake.Error);
        Assert.Equal("bad-mac", (await _server.SendCommandAsync("PC01", CommandTypes.AgentWake,
            CommandArgs.ToElement(new QLPM.Core.Net.AgentWakeArgs(["không phải MAC"])))).Error);

        // Chuyển phòng: Agent chuyển cho Helper; Helper đồng ý thì Agent báo khởi động lại
        var moved = new TaskCompletionSource<string>();
        agent.RoomMoved += r => moved.TrySetResult(r);
        Assert.Equal("bad-room", (await _server.SendCommandAsync("PC01", CommandTypes.HelperRoomMove,
            CommandArgs.ToElement(new QLPM.Core.Admin.RoomMoveArgs("phòng 2")))).Error);
        var move = await _server.SendCommandAsync("PC01", CommandTypes.HelperRoomMove, CommandArgs.ToElement(new QLPM.Core.Admin.RoomMoveArgs("PHONG-2")));
        Assert.True(move.Ok, move.Error);
        Assert.Equal("PHONG-2", await moved.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Assignment_Many_Files_Open_In_Word_Collect_And_Agent_Restart()
    {
        var book = new QLPM.Core.Classroom.AssignmentBook(_dir.File("gv-state"), _dir.File("gv-bai-nop"));
        _server.SubmissionHandler = (machine, msg, paths) =>
        {
            var (error, record) = book.Accept(machine, msg, paths);
            return (error, record?.Receipt);
        };
        using var agentCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        var agent = StartAgent(Config(), ct: agentCts.Token);
        await Wait.UntilAsync(() => _server.Students.Any(s => s.Online), TimeSpan.FromSeconds(10), "Agent kết nối");

        // GV giao bài kèm 5 file (trước đây Agent chỉ nhận dở được 2 file cùng lúc → "file-incomplete")
        var given = new List<QLPM.Core.Classroom.AssignmentFile>();
        var givenPaths = new List<string>();
        for (int i = 1; i <= 5; i++)
        {
            string path = _dir.File($"de-{i}.txt");
            File.WriteAllText(path, $"Đề {i}");
            given.Add(new QLPM.Core.Classroom.AssignmentFile(StreamIds.New(), $"de-{i}.txt", new FileInfo(path).Length, QLPM.Core.Admin.DeployArgs.HashFile(path)));
            givenPaths.Add(path);
        }
        var args = new QLPM.Core.Classroom.AssignmentArgs(StreamIds.New(), "Bài nhiều file", null, given, MaxSubmitMB: 1);
        book.Add(args, ["PC01"]);
        for (int i = 0; i < given.Count; i++) Assert.True(await _server.SendFileAsync("PC01", given[i].TransferId, givenPaths[i]));
        var give = await _server.SendCommandAsync("PC01", CommandTypes.AssignmentGive, CommandArgs.ToElement(args));
        Assert.True(give.Ok, give.Error);
        var received = Assert.Single(agent.Assignments);
        Assert.Equal(5, Directory.GetFiles(received.Folder).Length);

        // HS nộp 4 file, một file Word vẫn đang mở (ghi + chỉ cho đọc chung) và file khóa ~$ của Word
        var work = new List<string>();
        for (int i = 1; i <= 4; i++)
        {
            string path = Path.Combine(received.Folder, $"bai-{i}.docx");
            File.WriteAllText(path, $"Bài làm {i}");
            work.Add(path);
        }
        using (var word = new FileStream(work[0], FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        using (var owner = new FileStream(Path.Combine(received.Folder, "~$bai-1.docx"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            var outcome = await agent.SubmitAsync(args.Id, "Nguyễn Văn A", work, CancellationToken.None);
            Assert.True(outcome.Ok, outcome.Error);
            var submission = Assert.Single(book.Get(args.Id)!.Submissions);
            Assert.Equal(4, submission.Files.Count);
            Assert.Equal("Bài làm 1", File.ReadAllText(Path.Combine(submission.Folder, "bai-1.docx")));

            // Nộp lại lần nữa: Console không còn giữ chỗ của lần trước
            Assert.True((await agent.SubmitAsync(args.Id, "Nguyễn Văn A", work, CancellationToken.None)).Ok);

            // GV thu bài khi Word còn mở: bỏ file ~$, vẫn thu được
            var collected = new TaskCompletionSource<SubmitOutcome>();
            agent.SubmitCompleted += o => { if (o.Collected) collected.TrySetResult(o); };
            var collect = await _server.SendCommandAsync("PC01", CommandTypes.AssignmentCollect, CommandArgs.ToElement(new QLPM.Core.Classroom.CollectArgs(args.Id)));
            Assert.True(collect.Ok, collect.Error);
            var c = await collected.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(c.Ok, c.Error);
            var last = book.Get(args.Id)!.Submissions.Last();
            using var zip = System.IO.Compression.ZipFile.OpenRead(Path.Combine(last.Folder, Assert.Single(last.Files)));
            Assert.Contains(zip.Entries, e => e.FullName == "bai-1.docx");
            Assert.DoesNotContain(zip.Entries, e => e.Name.StartsWith("~$"));
        }

        // File đã bị xóa → báo lỗi, không ném ngoại lệ
        Assert.Equal("no-file", (await agent.SubmitAsync(args.Id, "Nguyễn Văn A", [_dir.File("khong-co.docx")], CancellationToken.None)).Error);

        // Agent khởi động lại (HS đăng xuất/đăng nhập): vẫn còn bài và nộp được
        agentCts.Cancel();
        await Wait.UntilAsync(() => !_server.Students.Any(s => s.Online), TimeSpan.FromSeconds(10), "Agent cũ ngắt");
        var again = StartAgent(Config());
        Assert.Equal(args.Id, Assert.Single(again.Assignments).Args.Id);
        await Wait.UntilAsync(() => _server.Students.Any(s => s.Online), TimeSpan.FromSeconds(10), "Agent mới kết nối");
        Assert.True((await again.SubmitAsync(args.Id, "Nguyễn Văn A", [work[1]], CancellationToken.None)).Ok);
    }

    [Fact]
    public async Task Assignment_Give_Submit_And_Collect()
    {
        var book = new QLPM.Core.Classroom.AssignmentBook(_dir.File("gv-state"), _dir.File("gv-bai-nop"));
        _server.SubmissionHandler = (machine, msg, paths) =>
        {
            var (error, record) = book.Accept(machine, msg, paths);
            return (error, record?.Receipt);
        };
        var agent = StartAgent(Config());
        await Wait.UntilAsync(() => _server.Students.Any(s => s.Online), TimeSpan.FromSeconds(10), "Agent kết nối");

        // GV giao bài kèm một file đề và một file rỗng
        string de = _dir.File("de-bai.docx");
        File.WriteAllText(de, "Đề bài: viết đoạn văn");
        string empty = _dir.File("rong.txt");
        File.WriteAllText(empty, "");
        var fileDe = new QLPM.Core.Classroom.AssignmentFile(StreamIds.New(), "de-bai.docx", new FileInfo(de).Length, QLPM.Core.Admin.DeployArgs.HashFile(de));
        var fileRong = new QLPM.Core.Classroom.AssignmentFile(StreamIds.New(), "rong.txt", 0, QLPM.Core.Admin.DeployArgs.HashFile(empty));
        var args = new QLPM.Core.Classroom.AssignmentArgs(StreamIds.New(), "Bài 1: Văn bản", "Làm trong 15 phút", [fileDe, fileRong], MaxSubmitMB: 1);
        book.Add(args, ["PC01"]);
        Assert.True(await _server.SendFileAsync("PC01", fileDe.TransferId, de));
        var given = await _server.SendCommandAsync("PC01", CommandTypes.AssignmentGive, CommandArgs.ToElement(args));
        Assert.True(given.Ok, given.Error);
        var received = Assert.Single(agent.Assignments);
        Assert.Equal("Đề bài: viết đoạn văn", File.ReadAllText(Path.Combine(received.Folder, "de-bai.docx")));
        Assert.True(File.Exists(Path.Combine(received.Folder, "rong.txt")));

        // HS làm bài và tự nộp
        string work = Path.Combine(received.Folder, "bai-lam.txt");
        File.WriteAllText(work, "Bài làm của em");
        var outcome = await agent.SubmitAsync(args.Id, "Nguyễn Văn A", [work], CancellationToken.None);
        Assert.True(outcome.Ok, outcome.Error);
        Assert.Matches("^[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}$", outcome.Receipt!);
        var submission = Assert.Single(book.Get(args.Id)!.Submissions);
        Assert.Equal(outcome.Receipt, submission.Receipt);
        Assert.Equal("Bài làm của em", File.ReadAllText(Path.Combine(submission.Folder, "bai-lam.txt")));
        Assert.Contains("PC01 - Nguyễn Văn A", submission.Folder);

        // Quá giới hạn dung lượng của bài → bị từ chối ngay trên máy HS
        string big = _dir.File("big.bin");
        File.WriteAllBytes(big, new byte[(1 << 20) + 1]);
        Assert.Equal("too-large", (await agent.SubmitAsync(args.Id, "Nguyễn Văn A", [big], CancellationToken.None)).Error);

        // GV thu bài: máy HS nén cả thư mục bài và nộp
        var collected = new TaskCompletionSource<SubmitOutcome>();
        agent.SubmitCompleted += o => { if (o.Collected) collected.TrySetResult(o); };
        var collect = await _server.SendCommandAsync("PC01", CommandTypes.AssignmentCollect, CommandArgs.ToElement(new QLPM.Core.Classroom.CollectArgs(args.Id)));
        Assert.True(collect.Ok, collect.Error);
        var c = await collected.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(c.Ok, c.Error);
        var last = book.Get(args.Id)!.Submissions.Last();
        Assert.True(last.Collected);
        using var zip = System.IO.Compression.ZipFile.OpenRead(Path.Combine(last.Folder, Assert.Single(last.Files)));
        Assert.Contains(zip.Entries, e => e.FullName == "bai-lam.txt");

        // Bài lạ: Console từ chối
        Assert.Equal("unknown-assignment", (await _server.SendCommandAsync("PC01", CommandTypes.AssignmentCollect,
            CommandArgs.ToElement(new QLPM.Core.Classroom.CollectArgs(StreamIds.New())))).Error);
    }

    /// <summary>Giao từ bản chép, máy vắng mặt thành lỗi riêng, giao tiếp chỉ gửi cho máy còn thiếu (001 FR-019 đến FR-023).</summary>
    // ───────────── Giao bài đợt B: phía máy học sinh ─────────────

    private (QLPM.Core.Classroom.AssignmentBook Book, AssignmentDispatcher Dispatcher) OpenBook()
    {
        var book = new QLPM.Core.Classroom.AssignmentBook(_dir.File("gv-state"), _dir.File("gv-bai-nop"));
        var dispatcher = new AssignmentDispatcher(book, () => _server, _audit, Log.Null);
        _server.SubmissionHandler = (machine, msg, paths) => { var (error, record) = book.Accept(machine, msg, paths); return (error, record?.Receipt); };
        _server.CollectReportHandler = dispatcher.OnCollectFailed;
        return (book, dispatcher);
    }

    /// <summary>Tạo bài có file kèm (tên, nội dung) trong sổ, chưa giao.</summary>
    private string AddAssignment(QLPM.Core.Classroom.AssignmentBook book, string title, string[] machines, params (string Name, string Text)[] files)
    {
        string id = StreamIds.New();
        var sources = files.Select(f => { string p = _dir.File(StreamIds.New()); File.WriteAllText(p, f.Text); return (p, f.Name); }).ToList();
        var copies = book.SaveFiles(id, sources);
        book.Add(new QLPM.Core.Classroom.AssignmentArgs(id, title, null, copies.Select((p, i) => new QLPM.Core.Classroom.AssignmentFile(StreamIds.New(), files[i].Name,
            new FileInfo(p).Length, QLPM.Core.Admin.DeployArgs.HashFile(p))).ToList(), DateTimeOffset.UtcNow.AddHours(1), 1), machines, roomId: Room);
        return id;
    }

    private Task Connected(int count = 1) => Wait.UntilAsync(() => _server.Students.Count(s => s.Online) == count, TimeSpan.FromSeconds(10), $"{count} máy kết nối");

    /// <summary>Gửi thẳng lệnh giao, bỏ qua luật "máy đã nhận thì không gửi lại" của dispatcher.</summary>
    private async Task<CommandResultMessage> GiveRaw(QLPM.Core.Classroom.AssignmentBook book, string id, bool breakLast = false)
    {
        var record = book.Get(id)!;
        var paths = book.FilePaths(record)!;
        var files = record.Args.Files.Select(f => f with { TransferId = StreamIds.New() }).ToList();
        for (int i = 0; i < files.Count; i++) Assert.True(await _server.SendFileAsync("PC01", files[i].TransferId, paths[i]));
        if (breakLast) files[^1] = files[^1] with { Sha256 = new string('0', 64) };
        return await _server.SendCommandAsync("PC01", CommandTypes.AssignmentGive, CommandArgs.ToElement(record.Args with { Files = files }));
    }

    [Fact]
    public async Task Same_Title_Gets_Separate_Folders_And_Collect_Does_Not_Mix()
    {
        var (book, dispatcher) = OpenBook();
        var agent = StartAgent(Config());
        await Connected();
        string first = AddAssignment(book, "Bài 1", ["PC01"], ("de.txt", "đề 1")), second = AddAssignment(book, "Bài 1", ["PC01"], ("de.txt", "đề 2"));
        await dispatcher.GiveAsync(first, ["PC01"], resend: false);
        await dispatcher.GiveAsync(second, ["PC01"], resend: false);
        string a = agent.Assignments.Single(x => x.Args.Id == first).Folder, b = agent.Assignments.Single(x => x.Args.Id == second).Folder;
        Assert.NotEqual(a, b);
        Assert.EndsWith($"({second[..6]})", b);
        File.WriteAllText(Path.Combine(a, "bai-lam-1.txt"), "bài làm 1");
        File.WriteAllText(Path.Combine(b, "bai-lam-2.txt"), "bài làm 2");

        await dispatcher.CollectAsync(second, ["PC01"]);
        await Wait.UntilAsync(() => book.Get(second)!.Submissions.Count == 1, TimeSpan.FromSeconds(10), "bài thu về");
        var s = Assert.Single(book.Get(second)!.Submissions);
        using var zip = System.IO.Compression.ZipFile.OpenRead(Path.Combine(s.Folder, s.Files[0]));
        Assert.Equal(["bai-lam-2.txt", "de.txt"], zip.Entries.Select(e => e.FullName).Order());
        Assert.Equal((0, (int?)1), (s.Skipped, s.WorkFiles)); // đề còn nguyên thì không tính là bài làm
        await Wait.UntilAsync(() => agent.Assignments.Single(x => x.Args.Id == second).LastReceipt == s.Receipt, TimeSpan.FromSeconds(10), "máy HS có mã kiểm tra");
    }

    [Fact]
    public async Task Receiving_Again_Keeps_Student_Work_And_Bad_File_Changes_Nothing()
    {
        var (book, _) = OpenBook();
        var agent = StartAgent(Config());
        await Connected();
        string id = AddAssignment(book, "Bài nhận lại", ["PC01"], ("sua.txt", "gốc"), ("nguyen.txt", "không đổi"));

        var bad = await GiveRaw(book, id, breakLast: true);
        Assert.Equal("hash-mismatch", bad.Error);
        Assert.Empty(agent.Assignments);
        Assert.False(Directory.Exists(_dir.File("bai-tap-PC01")) && Directory.EnumerateDirectories(_dir.File("bai-tap-PC01")).Any());

        Assert.True((await GiveRaw(book, id)).Ok);
        string folder = Assert.Single(agent.Assignments).Folder;
        File.WriteAllText(Path.Combine(folder, "sua.txt"), "em đã làm");
        for (int i = 0; i < 2; i++) Assert.True((await GiveRaw(book, id)).Ok); // nhận lại lần thứ ba cũng không thêm bản nào
        Assert.Equal(["nguyen.txt", "sua (2).txt", "sua.txt"], Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal("em đã làm", File.ReadAllText(Path.Combine(folder, "sua.txt")));
        Assert.Equal("gốc", File.ReadAllText(Path.Combine(folder, "sua (2).txt")));
        Assert.Single(agent.Assignments);
    }

    /// <summary>specs/005-thu-muc-bai-nop, SC-001: thư mục bài nộp không ghi được thì học sinh vẫn có mã kiểm tra. File chiếm chỗ thư mục nên ghi luôn lỗi.</summary>
    [Fact]
    public async Task Submission_Is_Kept_When_The_Teacher_Folder_Is_Broken()
    {
        var (book, dispatcher) = OpenBook();
        var agent = StartAgent(Config());
        await Connected();
        File.WriteAllText(_dir.File("gv-bai-nop"), "");
        string id = AddAssignment(book, "Bài ổ hỏng", ["PC01"]);
        await dispatcher.GiveAsync(id, ["PC01"], resend: false);
        string work = Path.Combine(Assert.Single(agent.Assignments).Folder, "bai.txt");
        File.WriteAllText(work, "bài làm");
        string empty = Path.Combine(Path.GetDirectoryName(work)!, "rong.txt");
        File.WriteAllText(empty, "");

        var outcome = await agent.SubmitAsync(id, "Nguyễn Văn A", [work, empty], CancellationToken.None);
        Assert.True(outcome.Ok, outcome.Error);
        var saved = Assert.Single(book.Get(id)!.Submissions);
        Assert.Equal(saved.Receipt, outcome.Receipt);
        Assert.StartsWith(book.Folders.Fallback, saved.Folder);
        Assert.Equal("bài làm", File.ReadAllText(Path.Combine(saved.Folder, "bai.txt")));
        Assert.NotNull(book.Folders.Problem);

        // Nơi lưu tạm cũng hỏng: học sinh thấy lỗi, giáo viên thấy tên máy, thu bài ghi đúng là lỗi ở máy giáo viên
        Directory.Delete(book.Folders.Fallback, recursive: true);
        File.WriteAllText(book.Folders.Fallback, "");
        Assert.Equal("io-error", (await agent.SubmitAsync(id, "Nguyễn Văn A", [work], CancellationToken.None)).Error);
        Assert.Equal(["PC01"], book.Folders.Rejected);
        await dispatcher.CollectAsync(id, ["PC01"]);
        await Wait.UntilAsync(() => book.Get(id)!.Recipient("PC01")!.CollectError is not null, TimeSpan.FromSeconds(10), "báo lỗi thu");
        Assert.Equal(QLPM.Core.Classroom.AssignmentStatus.TeacherIo, book.Get(id)!.Recipient("PC01")!.CollectError);
    }

    [Fact]
    public async Task Failed_Collect_Reports_One_Reason()
    {
        var (book, dispatcher) = OpenBook();
        var reports = new ConcurrentQueue<QLPM.Core.Classroom.CollectReportMessage>();
        _server.CollectReportHandler = (machine, report, rejected) => { reports.Enqueue(report); dispatcher.OnCollectFailed(machine, report, rejected); };
        var agent = StartAgent(Config());
        await Connected();
        string id = AddAssignment(book, "Bài thu lỗi", ["PC01"]);
        await dispatcher.GiveAsync(id, ["PC01"], resend: false);
        string folder = Assert.Single(agent.Assignments).Folder;

        async Task<string?> Collect()
        {
            reports.Clear();
            await dispatcher.CollectAsync(id, ["PC01"]);
            await Wait.UntilAsync(() => book.Get(id)!.Recipient("PC01")!.CollectError is not null, TimeSpan.FromSeconds(10), "máy báo lỗi thu");
            await Task.Delay(300);
            Assert.Single(reports);
            return book.Get(id)!.Recipient("PC01")!.CollectError;
        }
        Assert.Equal("empty-folder", await Collect());
        var noise = new byte[2 << 20]; // ngẫu nhiên nên nén không nhỏ đi, quá 1 MB cho phép
        Random.Shared.NextBytes(noise);
        File.WriteAllBytes(Path.Combine(folder, "to.bin"), noise);
        Assert.Equal("too-large", await Collect());
        Directory.Delete(folder, recursive: true);
        Assert.Equal("no-folder", await Collect());
        Assert.Contains("assignment.collect-failed", File.ReadAllText(_dir.File("audit.jsonl")));

        // Console 0.2.0 không đặt cờ: máy HS không được gửi kiểu thông điệp mà bên kia không biết
        reports.Clear();
        Assert.True((await _server.SendCommandAsync("PC01", CommandTypes.AssignmentCollect, CommandArgs.ToElement(new QLPM.Core.Classroom.CollectArgs(id)))).Ok);
        await Task.Delay(800);
        Assert.Empty(reports);
        Assert.Contains(_server.Students, s => s.Online);
    }

    [Fact]
    public async Task Update_Reaches_New_Agents_And_State_Survives_Restart()
    {
        var (book, dispatcher) = OpenBook();
        using var stop = new CancellationTokenSource();
        var agent = StartAgent(Config(), ct: stop.Token);
        var changes = new ConcurrentQueue<ReceivedAssignment>();
        agent.AssignmentUpdated += (_, after) => changes.Enqueue(after);
        await Connected();
        string id = AddAssignment(book, "Bài đổi hạn", ["PC01"], ("de.txt", "đề"));
        await dispatcher.GiveAsync(id, ["PC01"], resend: false);
        string work = Path.Combine(Assert.Single(agent.Assignments).Folder, "bai.txt");
        File.WriteAllText(work, "bài làm");
        var outcome = await agent.SubmitAsync(id, "Nguyễn Văn A", [work], CancellationToken.None);
        Assert.True(outcome.Ok, outcome.Error);

        var due = DateTimeOffset.UtcNow.AddHours(2);
        Assert.Null(dispatcher.SetDue(id, due));
        await Wait.UntilAsync(() => agent.Assignments.Single().Args.Due == due, TimeSpan.FromSeconds(10), "máy HS có hạn mới");
        Assert.Null(dispatcher.Close(id));
        await Wait.UntilAsync(() => agent.Assignments.Single().Closed, TimeSpan.FromSeconds(10), "máy HS biết bài đã đóng");
        int count = changes.Count;
        await dispatcher.PushUpdateAsync(id); // gửi lại cùng nội dung thì không báo HS lần nữa
        Assert.Equal(count, changes.Count);
        Assert.Equal("assignment-closed", (await agent.SubmitAsync(id, "Nguyễn Văn A", [work], CancellationToken.None)).Error);

        // Máy tắt đúng lúc GV mở lại: khi vào lại phòng phải biết, nếu không nút nộp khóa mãi
        stop.Cancel();
        await Connected(0);
        await dispatcher.SyncMachinesAsync(Room, []);
        Assert.Null(dispatcher.Reopen(id));
        var again = StartAgent(Config());
        Assert.Equal(outcome.Receipt, Assert.Single(again.Assignments).LastReceipt);
        Assert.NotNull(again.Assignments[0].LastSubmittedAt);
        Assert.True(again.Assignments[0].Closed);
        await Connected();
        await dispatcher.SyncMachinesAsync(Room, ["PC01"]);
        await Wait.UntilAsync(() => !again.Assignments.Single().Closed, TimeSpan.FromSeconds(10), "máy HS biết bài mở lại");
    }

    [Fact]
    public async Task Students_Pick_Names_And_Teacher_Sees_Who_Is_Missing()
    {
        var (book, dispatcher) = OpenBook();
        var names = new ConcurrentQueue<QLPM.Core.Classroom.AssignmentNamesMessage>();
        _server.AssignmentNamesHandler = (machine, m) => { names.Enqueue(m); dispatcher.OnNames(machine, m); };
        using var stop = new CancellationTokenSource();
        var agent = StartAgent(Config(), ct: stop.Token);
        await Connected();
        string id = StreamIds.New();
        var students = new[] { "Lê An", "Trần Bình", "Phạm Chi" }.Select(n => new QLPM.Core.Classroom.ClassStudent { FullName = n });
        book.Add(new QLPM.Core.Classroom.AssignmentArgs(id, "Bài theo lớp", null, []), ["PC01"], "10A1", Room, roster: QLPM.Core.Classroom.AssignmentRoster.Snapshot(students));
        await dispatcher.GiveAsync(id, ["PC01"], resend: false);
        var roster = Assert.Single(agent.Assignments).Args.Roster!;
        Assert.Equal(["Lê An", "Trần Bình", "Phạm Chi"], roster.Select(r => r.Name));

        QLPM.Core.Classroom.Submitter an = new("Lê An", 1), binh = new("Trần Bình", 2);
        Assert.False(agent.SetAssignmentNames(id, [an, an]));
        Assert.True(agent.SetAssignmentNames(id, [an, binh]));
        await Wait.UntilAsync(() => book.Get(id)!.Recipient("PC01")!.Names.Count == 2, TimeSpan.FromSeconds(10), "GV thấy hai tên");

        // An nộp một mình: Bình vẫn còn thiếu, máy vẫn là đích thu, và lần nộp sau điền sẵn tên Bình
        string work = Path.Combine(agent.Assignments[0].Folder, "bai.txt");
        File.WriteAllText(work, "bài của An");
        Assert.True((await agent.SubmitAsync(id, new[] { an }, [work], CancellationToken.None)).Ok);
        Assert.Equal([binh], agent.Assignments[0].NextSubmitters);
        Assert.Equal(2, book.Get(id)!.Recipient("PC01")!.Names.Count);
        Assert.True(QLPM.Core.Classroom.AssignmentStatus.NeedsSubmission(book.Get(id)!, "PC01"));

        // Vào lại phòng thì gửi lại tên, và bài thu đứng tên Bình
        stop.Cancel();
        await Connected(0);
        names.Clear();
        var again = StartAgent(Config());
        await Connected();
        await Wait.UntilAsync(() => !names.IsEmpty, TimeSpan.FromSeconds(10), "máy HS gửi lại tên");
        await dispatcher.CollectAsync(id, ["PC01"]);
        await Wait.UntilAsync(() => book.Get(id)!.Submissions.Count == 2, TimeSpan.FromSeconds(10), "bài thu về");
        Assert.Equal([2], book.Get(id)!.Submissions[1].Submitters!.Select(p => p.No));
        Assert.False(QLPM.Core.Classroom.AssignmentStatus.NeedsSubmission(book.Get(id)!, "PC01"));

        // Console trước đợt C không đặt ReportNames: máy HS chỉ nhớ tên, không gửi kiểu thông điệp lạ
        var old = new QLPM.Core.Classroom.AssignmentArgs(StreamIds.New(), "Bài từ Console cũ", null, []);
        Assert.True((await _server.SendCommandAsync("PC01", CommandTypes.AssignmentGive, CommandArgs.ToElement(old))).Ok);
        Assert.True(again.SetAssignmentNames(old.Id, [an]));
        await Task.Delay(500);
        Assert.DoesNotContain(names, m => m.AssignmentId == old.Id);
    }

    // ───────────── Giao bài đợt D: trả bài ─────────────

    private static readonly string[] ReturnClass = ["Lê An", "Trần Bình", "Phạm Chi"];

    private ReturnDispatcher OpenReturns(QLPM.Core.Classroom.AssignmentBook book, TimeSpan? timeout = null)
    {
        var returns = new ReturnDispatcher(book, () => _server, _audit, Log.Null) { AckTimeout = timeout ?? TimeSpan.FromSeconds(10) };
        _server.ResultAckHandler = returns.OnAck;
        _server.ReturnPickHandler = returns.OnPickAsync;
        return returns;
    }

    /// <summary>Bài của lớp ba em, đã giao tới các máy.</summary>
    private async Task<string> GiveToClass(QLPM.Core.Classroom.AssignmentBook book, AssignmentDispatcher dispatcher, params string[] machines)
    {
        string id = StreamIds.New();
        book.Add(new QLPM.Core.Classroom.AssignmentArgs(id, "Bài chấm", null, []), machines, "10A1", Room,
            roster: QLPM.Core.Classroom.AssignmentRoster.Snapshot(ReturnClass.Select(n => new QLPM.Core.Classroom.ClassStudent { FullName = n })));
        await dispatcher.GiveAsync(id, machines, resend: false);
        return id;
    }

    private async Task SubmitAs(AgentClient agent, string id, params int[] nos)
    {
        string work = _dir.File(StreamIds.New());
        File.WriteAllText(work, "bài làm " + string.Join(",", nos));
        var outcome = await agent.SubmitAsync(id, nos.Select(n => new QLPM.Core.Classroom.Submitter(ReturnClass[n - 1], n)).ToList(), [work], CancellationToken.None);
        Assert.True(outcome.Ok, outcome.Error);
    }

    private IReadOnlyList<QLPM.Core.Classroom.ReturnPlan> Plan(QLPM.Core.Classroom.AssignmentBook book, string id) => QLPM.Core.Classroom.AssignmentReturns.Plan(book.Get(id)!, book.All,
        _server.Students.Where(s => s.Online).ToDictionary(s => s.MachineName, s => new QLPM.Core.Classroom.ReturnMachine(s.Supports(AgentCaps.Assignments3))), Room, DateTimeOffset.UtcNow);

    [Fact]
    public async Task Results_Go_Only_To_The_Machine_That_Submitted()
    {
        var (book, dispatcher) = OpenBook();
        var returns = OpenReturns(book);
        var first = StartAgent(Config());
        var second = StartAgent(Config(), "PC02");
        var old = StartAgent(Config(), "PC03", caps: [AgentCaps.QuizLobby]);
        ConcurrentQueue<ReceivedResult> atFirst = new(), atSecond = new(), atOld = new();
        first.ResultReceived += atFirst.Enqueue;
        second.ResultReceived += atSecond.Enqueue;
        old.ResultReceived += atOld.Enqueue;
        await Connected(3);
        string id = await GiveToClass(book, dispatcher, "PC01", "PC02", "PC03");
        await SubmitAs(first, id, 1, 2); // An và Bình nộp chung
        await SubmitAs(old, id, 3);

        string marked = _dir.File("chua.txt");
        File.WriteAllText(marked, "NOI-DUNG-FILE-CHUA");
        Assert.Null(dispatcher.SetGrade(id, "hs:1", 8.5m, "NHAN-XET-THU"));
        Assert.Null(dispatcher.AddGradedFiles(id, "hs:1", [(marked, "bài đã chữa.txt")]));
        Assert.Null(dispatcher.SetGrade(id, "hs:3", 7, "NHAN-XET-THU"));
        await Task.Delay(300);
        Assert.True(atFirst.IsEmpty && atSecond.IsEmpty && atOld.IsEmpty); // chấm xong mà chưa trả thì không máy nào nhận gì

        var plans = Plan(book, id);
        Assert.Equal("old-version", plans.Single(p => p.Target.No == 3).Reason);
        Assert.Equal(2, await returns.ReturnAsync(id, plans));
        var result = Assert.Single(atFirst);
        var item = Assert.Single(result.Message.Items); // cùng kết quả thì một mục hai tên
        Assert.Equal(["Lê An", "Trần Bình"], item.Names);
        Assert.Equal((8.5m, "NHAN-XET-THU"), (item.Score!.Value, item.Comment));
        Assert.Equal("NOI-DUNG-FILE-CHUA", File.ReadAllText(result.Paths[0][0]));
        Assert.True(atSecond.IsEmpty && atOld.IsEmpty);
        Assert.Equal(3, _server.Students.Count(s => s.Online)); // máy bản cũ không bị ngắt
        foreach (int no in new[] { 1, 2 })
            Assert.Equal("returned", QLPM.Core.Classroom.AssignmentGrading.StateOf(QLPM.Core.Classroom.AssignmentGrading.Targets(book.Get(id)!, DateTimeOffset.UtcNow).Single(t => t.No == no)));

        // Đóng cửa sổ, hoặc Agent khởi động lại: không còn gì trên đĩa máy HS
        first.ClearResults();
        foreach (string dir in new[] { "bai-tap-PC01", "ket-qua-PC01" }.Select(_dir.File).Where(Directory.Exists))
            foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                string text = File.ReadAllText(file);
                Assert.DoesNotContain("NHAN-XET-THU", text);
                Assert.DoesNotContain("NOI-DUNG-FILE-CHUA", text);
            }
        string audit = SharedFile.ReadAllText(_dir.File("audit.jsonl"));
        Assert.Contains("assignment.grade", audit);
        Assert.Contains("assignment.return", audit);
        Assert.DoesNotContain("NHAN-XET-THU", audit);
        Assert.DoesNotContain("NHAN-XET-THU", System.Text.RegularExpressions.Regex.Unescape(audit.Replace("\\", "")));
    }

    [Fact]
    public async Task Failed_And_Edited_Returns_Are_Marked()
    {
        var (book, dispatcher) = OpenBook();
        var returns = OpenReturns(book, TimeSpan.FromMilliseconds(600));
        var agent = StartAgent(Config());
        await Connected();
        string id = await GiveToClass(book, dispatcher, "PC01");
        await SubmitAs(agent, id, 1);
        dispatcher.SetGrade(id, "hs:1", 6, null);
        string State() => QLPM.Core.Classroom.AssignmentGrading.StateOf(QLPM.Core.Classroom.AssignmentGrading.Targets(book.Get(id)!, DateTimeOffset.UtcNow).Single(t => t.No == 1));

        _server.ResultAckHandler = (_, _) => { }; // máy không trả lời
        Assert.Equal(0, await returns.ReturnAsync(id, Plan(book, id)));
        Assert.Equal("timeout", book.Get(id)!.Grade("hs:1")!.ReturnError);
        _server.ResultAckHandler = (machine, ack) => returns.OnAck(machine, ack with { Ok = false, Error = "hash-mismatch" });
        await returns.ReturnAsync(id, Plan(book, id));
        Assert.Equal("hash-mismatch", book.Get(id)!.Grade("hs:1")!.ReturnError);
        Assert.Equal("return-failed", State());

        // GV sửa điểm đúng lúc đang gửi
        _server.ResultAckHandler = (machine, ack) => { dispatcher.SetGrade(id, "hs:1", 9, null); returns.OnAck("PC99", ack); returns.OnAck(machine, ack); };
        Assert.Equal(1, await returns.ReturnAsync(id, Plan(book, id)));
        Assert.Equal("changed", State());
        _server.ResultAckHandler = returns.OnAck;
        Assert.Equal(1, await returns.ReturnAsync(id, Plan(book, id)));
        Assert.Equal("returned", State());
        Assert.Empty(Plan(book, id));
    }

    [Fact]
    public async Task Pick_By_Name_Gives_Each_Student_One_Machine()
    {
        var (book, dispatcher) = OpenBook();
        var returns = OpenReturns(book);
        var first = StartAgent(Config());
        await Connected();
        string id = await GiveToClass(book, dispatcher, "PC01");
        dispatcher.SetGrade(id, "hs:1", 8, null);
        dispatcher.SetGrade(id, "hs:2", 5, null);
        ConcurrentQueue<ReceivedResult> atFirst = new(), atSecond = new();
        ConcurrentQueue<QLPM.Core.Classroom.ReturnStateMessage> states = new();
        QLPM.Core.Classroom.ReturnOpenArgs? offer = null;
        string? closed = null;
        first.ResultReceived += atFirst.Enqueue;
        Assert.Null(await returns.OpenAsync(id, ["PC01"]));

        // Máy vào phòng khi đang mở thì được mời ngay
        var second = StartAgent(Config(), "PC02");
        second.ResultReceived += atSecond.Enqueue;
        second.ReturnOpened += o => offer = o;
        second.ReturnStateChanged += states.Enqueue;
        second.ReturnClosed += x => closed = x;
        await Connected(2);
        await returns.InviteAsync(["PC01", "PC02"]);
        Assert.Equal([1, 2], offer!.Roster.Select(r => r.No)); // em chưa chấm không có trong danh sách

        Assert.True(first.PickReturn(id, [1]));
        await Wait.UntilAsync(() => !atFirst.IsEmpty, TimeSpan.FromSeconds(10), "PC01 nhận kết quả của An");
        Assert.Equal(["Lê An"], Assert.Single(atFirst).Message.Items.Single().Names);
        Assert.True(atSecond.IsEmpty);
        await Wait.UntilAsync(() => states.Any(s => s.Taken.SequenceEqual([1])), TimeSpan.FromSeconds(10), "PC02 biết An đang xem ở máy khác");
        second.PickReturn(id, [1]);
        await Wait.UntilAsync(() => states.Any(s => s.Error == "taken"), TimeSpan.FromSeconds(10), "PC02 bị từ chối");
        second.PickReturn(id, [3]);
        await Wait.UntilAsync(() => states.Any(s => s.Error == "not-in-roster"), TimeSpan.FromSeconds(10), "tên chưa có kết quả");
        Assert.True(atSecond.IsEmpty);

        await returns.ReleaseAsync("PC01"); // GV gỡ lượt chọn nhầm
        second.PickReturn(id, [1, 2]);
        await Wait.UntilAsync(() => !atSecond.IsEmpty, TimeSpan.FromSeconds(10), "PC02 nhận kết quả hai em");
        Assert.Equal(2, Assert.Single(atSecond).Message.Items.Count); // khác điểm thì hai mục có tên riêng
        Assert.Equal("PC02", returns.Session!.Holders[1]);

        await returns.CloseAsync();
        await Wait.UntilAsync(() => closed == id, TimeSpan.FromSeconds(10), "máy HS đóng danh sách tên");
        second.PickReturn(id, [2]);
        await Wait.UntilAsync(() => states.Any(s => s.Error == "closed"), TimeSpan.FromSeconds(10), "đã dừng nhận theo tên");
        Assert.Single(atSecond);
    }

    [Fact]
    public async Task Unapproved_Machine_Cannot_Report_Collect()
    {
        var (_, _) = OpenBook();
        int reports = 0;
        _server.CollectReportHandler = (_, _, _) => reports++;
        _server.Authorize = _ => true;
        var agent = StartAgent(Config());
        await Connected();
        string folder = _dir.File("bai-tap-PC01");
        var args = new QLPM.Core.Classroom.AssignmentArgs(StreamIds.New(), "Bài", null, []);
        Assert.True((await _server.SendCommandAsync("PC01", CommandTypes.AssignmentGive, CommandArgs.ToElement(args))).Ok);
        Assert.True(Directory.Exists(folder));
        bool approved = true;
        _server.Authorize = _ => approved;
        var collect = _server.SendCommandAsync("PC01", CommandTypes.AssignmentCollect, CommandArgs.ToElement(new QLPM.Core.Classroom.CollectArgs(args.Id, true)));
        approved = false; // GV bỏ duyệt ngay sau khi lệnh đi
        await collect;
        await Task.Delay(800);
        Assert.Equal(0, reports);
        Assert.Single(agent.Assignments);
    }

    [Fact]
    public async Task Dispatcher_Gives_Then_Resends_Only_To_Missing_Machines()
    {
        var book = new QLPM.Core.Classroom.AssignmentBook(_dir.File("gv-state"), _dir.File("gv-bai-nop"));
        var dispatcher = new AssignmentDispatcher(book, () => _server, _audit, Log.Null);
        var agent = StartAgent(Config());
        await Wait.UntilAsync(() => _server.Students.Any(s => s.Online), TimeSpan.FromSeconds(10), "PC01 kết nối");

        string de = _dir.File("de-bai.txt");
        File.WriteAllText(de, "Đề bài");
        string id = StreamIds.New();
        string copy = Assert.Single(book.SaveFiles(id, [(de, "de-bai.txt")]));
        var file = new QLPM.Core.Classroom.AssignmentFile(StreamIds.New(), "de-bai.txt", new FileInfo(copy).Length, QLPM.Core.Admin.DeployArgs.HashFile(copy));
        book.Add(new QLPM.Core.Classroom.AssignmentArgs(id, "Bài giao tiếp", null, [file]), ["PC01", "PC99"], roomId: Room);
        File.Delete(de); // GV xóa file gốc: vẫn gửi được từ bản chép

        Assert.Equal((1, 2), await dispatcher.GiveAsync(id, ["PC01", "PC99"], resend: false));
        Assert.Equal("delivered", book.Get(id)!.Recipient("PC01")!.Delivery);
        Assert.Equal("offline", book.Get(id)!.Recipient("PC99")!.Error);

        var late = StartAgent(Config(), "PC99");
        await Wait.UntilAsync(() => _server.Students.Count(s => s.Online) == 2, TimeSpan.FromSeconds(10), "PC99 kết nối");
        var targets = QLPM.Core.Classroom.AssignmentStatus.ResendTargets(book.Get(id)!, ["PC01", "PC99"]);
        Assert.Equal(["PC99"], targets);
        Assert.Equal((1, 1), await dispatcher.GiveAsync(id, targets, resend: true));
        Assert.Equal("Đề bài", File.ReadAllText(Path.Combine(Assert.Single(late.Assignments).Folder, "de-bai.txt")));
        Assert.Single(Directory.GetFiles(Assert.Single(agent.Assignments).Folder)); // PC01 không nhận thêm bản "(2)"
        Assert.Single(book.All);
    }

    [Fact]
    public async Task Strict_Exam_Lockdown_Reaches_Agent_And_Events_Reach_Teacher()
    {
        var book = new QLPM.Core.Classroom.QuizBook(_dir.File("quiz-strict"));
        _server.QuizHandler = book.Accept;
        _server.ExamEventHandler = book.AddEvent;
        var agent = StartAgent(Config());
        await Wait.UntilAsync(() => _server.Students.Any(s => s.Online), TimeSpan.FromSeconds(10), "Agent kết nối");
        var started = new TaskCompletionSource<QLPM.Core.Agent.QuizSession>();
        agent.QuizStarted += q => started.TrySetResult(q);

        var q1 = new QLPM.Core.Classroom.QuizQuestion("q1", "1 + 1 = ?", ["1", "2"]);
        var args = new QLPM.Core.Classroom.QuizStartArgs(StreamIds.New(), "Thi nghiêm ngặt", [q1], DurationMinutes: 10,
            Lockdown: new QLPM.Core.Classroom.ExamLockdown(ExtraBlockedApps: ["notepad"]));
        book.Start(args, [new QLPM.Core.Classroom.QuizKeyQuestion(q1, [1])], ["PC01"]);
        Assert.True((await _server.SendCommandAsync("PC01", CommandTypes.QuizStart, CommandArgs.ToElement(args))).Ok);
        var session = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["notepad"], session.Args.Lockdown!.ExtraBlockedApps);

        // Agent chạy ExamGuard thật (nền tảng giả) và báo lên qua kết nối TLS
        var platform = new FakeExamPlatform { Foreground = "chrome" };
        platform.Running.Add(new QLPM.Core.Agent.ExamProcess(42, "notepad"));
        var guard = new QLPM.Core.Agent.ExamGuard(args.Id, session.Args.Lockdown, platform, agent.ReportExamEvent, Log.Null)
        {
            StartGrace = TimeSpan.Zero,
        };
        guard.Start(keysBlocked: true, screensCovered: 0);
        await Wait.UntilAsync(() => book.Get(args.Id)!.Violations("PC01") >= 2, TimeSpan.FromSeconds(5), "GV nhận vi phạm");
        var kinds = book.Get(args.Id)!.Events.Select(e => e.Kind).ToList();
        Assert.Contains(QLPM.Core.Classroom.ExamEventKinds.LockdownOn, kinds);
        Assert.Contains(QLPM.Core.Classroom.ExamEventKinds.AppClosed, kinds);
        Assert.Contains(QLPM.Core.Classroom.ExamEventKinds.FocusLost, kinds);
        // Vi phạm vào nhật ký GV (chuỗi băm), sự kiện thông tin thì không
        await Wait.UntilAsync(() => SharedFile.ReadAllText(_dir.File("audit.jsonl")).Contains("exam.violation"), TimeSpan.FromSeconds(5), "audit");
    }

    [Fact]
    public async Task Strict_Exam_Start_And_Stop_Are_Forwarded_Signed_To_Helper()
    {
        var seen = new ConcurrentQueue<string>();
        StartHelper(seen: seen);
        var agent = StartAgent(Config());
        await Wait.UntilAsync(() => _server.Students.FirstOrDefault()?.HelperStatus == HelperStatuses.Ok, TimeSpan.FromSeconds(10), "Agent thấy Helper");
        var q1 = new QLPM.Core.Classroom.QuizQuestion("q1", "?", ["a", "b"]);
        var strict = new QLPM.Core.Classroom.QuizStartArgs(StreamIds.New(), "Thi", [q1], Lockdown: new QLPM.Core.Classroom.ExamLockdown());
        Assert.True((await _server.SendCommandAsync("PC01", CommandTypes.QuizStart, CommandArgs.ToElement(strict))).Ok);
        await Wait.UntilAsync(() => seen.Contains(CommandTypes.QuizStart), TimeSpan.FromSeconds(5), "Helper nhận quiz.start");
        Assert.True((await _server.SendCommandAsync("PC01", CommandTypes.QuizStop, CommandArgs.ToElement(new QLPM.Core.Classroom.QuizStopArgs(strict.Id)))).Ok);
        await Wait.UntilAsync(() => seen.Contains(CommandTypes.QuizStop), TimeSpan.FromSeconds(5), "Helper nhận quiz.stop");

        // Thi thường hoặc GV tắt tùy chọn: Helper không bị làm phiền
        var plain = new QLPM.Core.Classroom.QuizStartArgs(StreamIds.New(), "Thi", [q1], Lockdown: new QLPM.Core.Classroom.ExamLockdown(LockSecureOptions: false));
        Assert.True((await _server.SendCommandAsync("PC01", CommandTypes.QuizStart, CommandArgs.ToElement(plain))).Ok);
        await Task.Delay(300);
        Assert.Single(seen, t => t == CommandTypes.QuizStart);
    }

    [Fact]
    public async Task Quiz_Start_Answer_Stop_And_Score()
    {
        var book = new QLPM.Core.Classroom.QuizBook(_dir.File("quiz-state"));
        _server.QuizHandler = book.Accept;
        var agent = StartAgent(Config());
        var agent2 = StartAgent(Config(), "PC02");
        await Wait.UntilAsync(() => _server.Students.Count(s => s.Online) == 2, TimeSpan.FromSeconds(10), "2 Agent kết nối");

        var parsed = QLPM.Core.Classroom.QuizText.Parse("""
            Câu 1: 1 + 1 = ?
            A. 1
            *B. 2

            Câu 2: Số nguyên tố? (2 điểm)
            *A. 2
            *B. 3
            C. 4
            """, requireAnswers: true);
        Assert.Empty(parsed.Errors);
        var args = new QLPM.Core.Classroom.QuizStartArgs(StreamIds.New(), "Kiểm tra 15 phút", parsed.Questions.Select(q => q.Question).ToList(), DurationMinutes: 15);
        book.Start(args, parsed.Questions, ["PC01", "PC02"]);
        var started = await _server.SendCommandToManyAsync(["PC01", "PC02"], CommandTypes.QuizStart, CommandArgs.ToElement(args));
        Assert.All(started.Values, r => Assert.True(r.Ok, r.Error));
        // Đề trên máy HS không có đáp án
        Assert.DoesNotContain("correct", CommandArgs.ToElement(args).GetRawText(), StringComparison.OrdinalIgnoreCase);

        // PC01 làm đúng hết và nộp
        var full = new Dictionary<string, List<int>> { ["q1"] = [1], ["q2"] = [0, 1] };
        agent.SaveQuizAnswers(args.Id, "Lê C", full);
        var outcome = await agent.SubmitQuizAsync(args.Id, "Lê C", full, CancellationToken.None);
        Assert.True(outcome.Ok, outcome.Error);
        Assert.Equal(3, outcome.Score);
        Assert.Equal(3, outcome.MaxScore);
        Assert.Equal("already-submitted", (await agent.SubmitQuizAsync(args.Id, "Lê C", null, CancellationToken.None)).Error);

        // PC02 mới chọn câu 1 (sai câu 2 do chọn thiếu) thì GV kết thúc: máy tự nộp phần đã lưu
        var finished = new TaskCompletionSource<QLPM.Core.Agent.QuizOutcome>();
        agent2.QuizFinished += o => finished.TrySetResult(o);
        agent2.SaveQuizAnswers(args.Id, "Phạm D", new() { ["q1"] = [1], ["q2"] = [0] });
        await Wait.UntilAsync(() => book.Get(args.Id)!.Results.ContainsKey("PC02"), TimeSpan.FromSeconds(5), "lưu tạm PC02");
        book.Stop(args.Id);
        var stop = await _server.SendCommandAsync("PC02", CommandTypes.QuizStop, CommandArgs.ToElement(new QLPM.Core.Classroom.QuizStopArgs(args.Id)));
        Assert.True(stop.Ok, stop.Error);
        var o2 = await finished.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, o2.Score);

        var record = book.Get(args.Id)!;
        Assert.True(record.Results["PC02"].Final);
        string csv = QLPM.Core.Classroom.QuizBook.ToCsv(record);
        Assert.Contains("PC01,Lê C,3,3,2,có", csv);
        Assert.Contains("PC02,Phạm D,1,3,1,có", csv);
    }

    [Fact]
    public async Task Quiz_Session_Lobby_Pick_Name_Then_Start()
    {
        var book = new QLPM.Core.Classroom.QuizBook(_dir.File("quiz-session"));
        _server.QuizHandler = book.Accept;
        _server.QuizJoinHandler = book.Join;
        // Console: phòng chờ đổi thì báo các máy còn chờ (như MainWindow.BroadcastLobbyAsync)
        book.LobbyChanged += r => _ = Task.WhenAll(r.LobbyMachines.Select(m => _server.SendToManyAsync([m],
            new QLPM.Core.Classroom.QuizLobbyMessage(r.Args.Id, r.Joined.GetValueOrDefault(m), book.TakenNames(r)))));
        var a1 = StartAgent(Config());
        var a2 = StartAgent(Config(), "PC02");
        await Wait.UntilAsync(() => _server.Students.Count(s => s.Online) == 2, TimeSpan.FromSeconds(10), "2 Agent kết nối");
        Assert.All(_server.Students, s => Assert.True(s.Supports(AgentCaps.QuizLobby)));

        var parsed = QLPM.Core.Classroom.QuizText.Parse("Câu 1: 1 + 1 = ?\nA. 1\n*B. 2\n", requireAnswers: true);
        var args = new QLPM.Core.Classroom.QuizStartArgs(StreamIds.New(), "Thi ca", parsed.Questions.Select(q => q.Question).ToList(), DurationMinutes: 10);
        List<string> roster = ["Nguyễn Văn An", "Trần Thị Bình"];
        var record = book.OpenSession(args, parsed.Questions, null, "c1", "7A", "p1", roster, false, ["PC01", "PC02"]);
        var lobbies = new ConcurrentDictionary<string, QLPM.Core.Agent.QuizLobby>();
        a1.QuizLobbyOpened += l => lobbies["PC01"] = l;
        a2.QuizLobbyOpened += l => lobbies["PC02"] = l;
        var lobbyArgs = new QLPM.Core.Classroom.QuizLobbyArgs(args.Id, args.Title, "7A", roster, false, 10, 1);
        var opened = await _server.SendCommandToManyAsync(["PC01", "PC02"], CommandTypes.QuizLobby, CommandArgs.ToElement(lobbyArgs));
        Assert.All(opened.Values, r => Assert.True(r.Ok, r.Error));
        await Wait.UntilAsync(() => lobbies.Count == 2, TimeSpan.FromSeconds(5), "phòng chờ mở trên 2 máy");

        // PC01 chọn An; PC02 thấy tên An đã có người chọn, chọn trùng thì bị từ chối
        Assert.True(a1.JoinQuizLobby(args.Id, "Nguyễn Văn An"));
        await Wait.UntilAsync(() => lobbies["PC01"].Joined == "Nguyễn Văn An", TimeSpan.FromSeconds(5), "PC01 sẵn sàng");
        await Wait.UntilAsync(() => lobbies["PC02"].Taken.Contains("Nguyễn Văn An"), TimeSpan.FromSeconds(5), "PC02 thấy tên đã chọn");
        a2.JoinQuizLobby(args.Id, "Nguyễn Văn An");
        await Wait.UntilAsync(() => lobbies["PC02"].Error == QLPM.Core.Classroom.QuizJoinErrors.Taken, TimeSpan.FromSeconds(5), "PC02 bị từ chối");

        // Bắt đầu: chỉ máy đã chọn tên nhận đề, tên cố định là tên đã chọn
        var started = new TaskCompletionSource<QLPM.Core.Agent.QuizSession>();
        a1.QuizStarted += q => started.TrySetResult(q);
        var machines = book.Begin(args.Id);
        Assert.Equal(["PC01"], machines);
        Assert.True((await _server.SendCommandAsync("PC01", CommandTypes.QuizStart, CommandArgs.ToElement(args))).Ok);
        var session = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Nguyễn Văn An", session.FixedName);

        // +5 phút tới máy HS
        Assert.Equal(5, book.Extend(args.Id, 5));
        Assert.True((await _server.SendCommandAsync("PC01", CommandTypes.QuizExtend, CommandArgs.ToElement(new QLPM.Core.Classroom.QuizExtendArgs(args.Id, 5)))).Ok);
        Assert.Equal(session.StartedAt.AddMinutes(15), session.EndsAt);

        var outcome = await a1.SubmitQuizAsync(args.Id, "tên khác", new() { ["q1"] = [1] }, CancellationToken.None);
        Assert.True(outcome.Ok, outcome.Error);
        Assert.Equal("Nguyễn Văn An", book.Get(args.Id)!.Results["PC01"].StudentName);

        // thu bài: máy còn ở phòng chờ đóng phòng chờ
        var closed = new TaskCompletionSource<string>();
        a2.QuizLobbyClosed += id => closed.TrySetResult(id);
        book.Stop(args.Id);
        Assert.True((await _server.SendCommandAsync("PC02", CommandTypes.QuizStop, CommandArgs.ToElement(new QLPM.Core.Classroom.QuizStopArgs(args.Id)))).Ok);
        Assert.Equal(args.Id, await closed.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Lesson_Open_Report_Close()
    {
        var board = new QLPM.Core.Classroom.LessonBoard();
        _server.LessonReportHandler = (m, r) => board.Accept(m, r);
        var agent = StartAgent(Config());
        await Wait.UntilAsync(() => _server.Students.Any(s => s.Online), TimeSpan.FromSeconds(10), "Agent kết nối");

        // Gói zip có thư mục ngoài: máy HS tự tìm index.html
        string zipPath = _dir.File("bai-giang.zip");
        using (var zip = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(zip.CreateEntry("bai1/index.html").Open())) w.Write("<h1>Bài 1</h1>");
            using (var w = new StreamWriter(zip.CreateEntry("bai1/img/a.txt").Open())) w.Write("x");
        }
        var package = new QLPM.Core.Classroom.AssignmentFile(StreamIds.New(), "bai-giang.zip", new FileInfo(zipPath).Length, QLPM.Core.Admin.DeployArgs.HashFile(zipPath));
        var args = new QLPM.Core.Classroom.LessonArgs(StreamIds.New(), "Bài 1", package);
        board.Open(args, ["PC01"]);
        var opened = new TaskCompletionSource<QLPM.Core.Agent.LessonSession>();
        agent.LessonOpened += s => opened.TrySetResult(s);
        Assert.True(await _server.SendFileAsync("PC01", package.TransferId, zipPath));
        var r = await _server.SendCommandAsync("PC01", CommandTypes.LessonOpen, CommandArgs.ToElement(args));
        Assert.True(r.Ok, r.Error);
        var session = await opened.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("bai1/index.html", session.Entry);
        Assert.Equal("<h1>Bài 1</h1>", File.ReadAllText(Path.Combine(session.Folder, "bai1", "index.html")));

        Assert.True(agent.ReportLesson(args.Id, "{\"diem\":8}"));
        await Wait.UntilAsync(() => board.Rows(args.Id).Any(x => x.Count == 1), TimeSpan.FromSeconds(5), "báo cáo bài giảng");
        Assert.Contains("\"diem\":8", board.Rows(args.Id).Single().Data);
        Assert.False(agent.ReportLesson(args.Id, "[1,2]"));              // chỉ nhận object
        Assert.False(agent.ReportLesson(StreamIds.New(), "{}"));          // bài lạ

        var closed = new TaskCompletionSource<string>();
        agent.LessonClosed += id => closed.TrySetResult(id);
        Assert.True((await _server.SendCommandAsync("PC01", CommandTypes.LessonClose, CommandArgs.ToElement(new QLPM.Core.Classroom.LessonCloseArgs(args.Id)))).Ok);
        Assert.Equal(args.Id, await closed.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Helper_Command_Goes_Console_Agent_Helper_And_Back()
    {
        StartHelper();
        StartAgent(Config());
        await Wait.UntilAsync(() => _server.Students.FirstOrDefault()?.HelperStatus == HelperStatuses.Ok, TimeSpan.FromSeconds(10), "Agent thấy Helper");

        var result = await _server.SendCommandAsync("PC01", CommandTypes.HelperStatus);
        Assert.True(result.Ok, result.Error);
        Assert.Equal(CommandTypes.HelperStatus, result.Data!.Value.GetProperty("handled").GetString());
    }

    [Fact]
    public async Task Helper_Rejects_Command_Not_Signed_By_Its_Pinned_Teacher()
    {
        // Helper pin một GV khác → dù Agent chấp nhận, Helper vẫn phải từ chối (không tin Agent).
        using var other = TeacherIdentity.CreateEphemeral("khac");
        StartHelper(fp: other.Fingerprint);
        StartAgent(Config());
        await Wait.UntilAsync(() => _server.Students.FirstOrDefault()?.HelperStatus == HelperStatuses.Ok, TimeSpan.FromSeconds(10), "Agent thấy Helper");

        var result = await _server.SendCommandAsync("PC01", CommandTypes.HelperStatus);
        Assert.False(result.Ok);
        Assert.Equal("untrusted-signer", result.Error);
    }

    [Fact]
    public async Task Helper_Rejects_Unsigned_Or_Replayed_Exec_Directly()
    {
        StartHelper();
        var client = new HelperPipeClient(_pipe);
        await Wait.UntilAsync(() => client.PingAsync(TimeSpan.FromMilliseconds(300), default).Result == HelperStatuses.Ok, TimeSpan.FromSeconds(5), "Helper sẵn sàng");

        // Tiến trình bất kỳ của học sinh gọi thẳng pipe với lệnh giả
        var bogus = await client.ExecAsync(new SignedCommand("e30=", "AAAA", "AAAA"), TimeSpan.FromSeconds(3), default);
        Assert.False(bogus.Ok);

        var signed = _identity.Signer.Sign(_identity.Signer.CreateBody(CommandTypes.HelperStatus, Room, "PC01"));
        Assert.True((await client.ExecAsync(signed, TimeSpan.FromSeconds(3), default)).Ok);
        var replay = await client.ExecAsync(signed, TimeSpan.FromSeconds(3), default);
        Assert.Equal("replay", replay.Error);
    }

    [Fact]
    public async Task Helper_Survives_Clients_That_Connect_And_Vanish()
    {
        StartHelper();
        // HS mở hết các lượt kết nối rồi bỏ: Helper phải còn trả lời sau đó
        for (int round = 0; round < 3; round++)
        {
            var open = new List<System.IO.Pipes.NamedPipeClientStream>();
            for (int i = 0; i < 12; i++)
            {
                var c = new System.IO.Pipes.NamedPipeClientStream(".", _pipe, System.IO.Pipes.PipeDirection.InOut);
                try { c.Connect(300); open.Add(c); }
                catch (Exception ex) when (ex is TimeoutException or IOException) { c.Dispose(); }
            }
            foreach (var c in open) c.Dispose();
        }
        var client = new HelperPipeClient(_pipe);
        for (int i = 0; i < 20; i++)
        {
            if (await client.PingAsync(TimeSpan.FromSeconds(1), default) == HelperStatuses.Ok) return;
            await Task.Delay(200);
        }
        Assert.Fail("Helper không còn trả lời");
    }

    [Fact]
    public async Task Wrong_Room_Is_Refused_By_Console()
    {
        var cfg = Config();
        cfg.RoomId = "PHONG-KHAC";
        StartAgent(cfg, "PC-ROOM");
        await Task.Delay(2000);
        Assert.Empty(_server.Students);
    }

    [Fact]
    public async Task Agent_Reconnects_After_Drop_And_Console_Marks_Offline()
    {
        using var agentCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        var disconnected = new TaskCompletionSource<StudentInfo>();
        _server.StudentDisconnected += i => disconnected.TrySetResult(i);

        StartAgent(Config(), "PC-DROP", agentCts.Token);
        await Wait.UntilAsync(() => _server.Students.Any(), TimeSpan.FromSeconds(10), "Agent kết nối");

        agentCts.Cancel(); // tắt Agent đột ngột
        var info = await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(info.Online);
        Assert.Empty(_server.Students);

        StartAgent(Config(), "PC-DROP");
        await Wait.UntilAsync(() => _server.Students.Any(s => s.MachineName == "PC-DROP"), TimeSpan.FromSeconds(10), "Agent kết nối lại");
    }

    [Fact]
    public async Task Two_Agents_Show_Up_Separately()
    {
        StartAgent(Config(), "PC01");
        StartAgent(Config(), "PC02");
        await Wait.UntilAsync(() => _server.Students.Count == 2, TimeSpan.FromSeconds(10), "2 máy");
        var r = await _server.SendCommandAsync("PC02", CommandTypes.AgentPing);
        Assert.Equal("PC02", r.Data!.Value.GetProperty("machine").GetString());
    }
}
