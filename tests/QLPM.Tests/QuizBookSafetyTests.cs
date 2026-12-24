using System.Text.Json;
using QLPM.Core.Classroom;
using QLPM.Core.Protocol;

namespace QLPM.Tests;

/// <summary>Sổ bài thi: trùng tên, đổi máy, đọc trong lúc ghi, lỗi ổ đĩa, bài bỏ dở, việc cần gửi lại khi máy kết nối.</summary>
public class QuizBookSafetyTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 12, 24, 8, 0, 0, TimeSpan.Zero));

    public void Dispose() => _dir.Dispose();

    private QuizRecord Started(QuizBook book, params (string Machine, string Name)[] seats)
    {
        var r = Lobby(book, seats.Select(s => s.Name), seats.Select(s => s.Machine));
        foreach (var (machine, name) in seats) Assert.Null(book.Join(machine, new QuizJoinMessage(r.Args.Id, name)).Error);
        book.Begin(r.Args.Id);
        return r;
    }

    private static QuizRecord Lobby(QuizBook book, IEnumerable<string> roster, IEnumerable<string> machines)
    {
        var parsed = QuizText.Parse("Câu 1: 1 + 1 = ?\nA. 1\n*B. 2\n\nCâu 2: 2 + 2 = ?\n*A. 4\nB. 5\n", requireAnswers: true);
        var args = new QuizStartArgs(StreamIds.New(), "Kiểm tra", parsed.Questions.Select(q => q.Question).ToList(), DurationMinutes: 15);
        return book.OpenSession(args, parsed.Questions, null, "c", "7A", "p", roster, false, machines, new QuizSessionOptions(VariantModes.Codes, CodeCount: 2));
    }

    private static QuizAnswerMessage Answer(string id, bool final, params int[] picks) =>
        new(id, "", picks.Select((p, i) => (p, i)).ToDictionary(x => "q" + (x.i + 1), x => new List<int> { x.p }), final);

    [Fact]
    public void Same_Name_Students_Both_Take_The_Exam()
    {
        var roster = QuizNames.Roster(["Nguyễn Văn An", "Lê Minh Châu", "nguyễn văn  an", "  ", new string('x', 95)]);
        Assert.Equal(["Nguyễn Văn An (STT 1)", "Lê Minh Châu", "nguyễn văn an (STT 3)", new string('x', 80)], roster);
        Assert.All(roster, n => Assert.True(n.Length <= QuizLobbyArgs.MaxName));

        var book = new QuizBook(_dir.File("q"), _time);
        var r = Started(book, ("PC01", roster[0]), ("PC02", roster[2]));
        Assert.True(book.Accept("PC01", Answer(r.Args.Id, true, 1, 0))!.Ok);
        Assert.True(book.Accept("PC02", Answer(r.Args.Id, true, 1, 1))!.Ok);
        var rows = book.RunResults(r.RunId!, roster);
        Assert.Equal([2.0, null, 1.0, null], rows.Select(e => e.Result?.Score));
        Assert.Null(book.LobbyArgs(r).Validate());
    }

    [Fact]
    public void Moving_Machine_Carries_Answers_And_Code_But_Next_Student_Starts_Clean()
    {
        var book = new QuizBook(_dir.File("q"), _time);
        var r = Started(book, ("PC01", "Nguyễn Văn An"), ("PC02", "Trần Thị Bình"));
        book.Accept("PC02", Answer(r.Args.Id, false, 1));
        string code = r.Codes["PC02"];
        Assert.Null(book.Assign(r.Args.Id, "PC05", "Trần Thị Bình", out var from));
        Assert.Equal("PC02", from);
        book.Begin(r.Args.Id);
        var args = book.ArgsFor(r, "PC05", late: true);
        Assert.Equal([1], args.Answers!["q1"]);
        Assert.Equal("Trần Thị Bình", args.StudentName);
        Assert.Equal(code, args.Code);
        Assert.Null(args.Validate());
        Assert.False(r.Results.ContainsKey("PC02"));

        // em khác ngồi vào máy cũ: không thấy bài của Bình
        Assert.Null(book.Assign(r.Args.Id, "PC02", "Nguyễn Văn An", out _));
        Assert.Null(book.ArgsFor(r, "PC02", late: true).Answers);
        // phát đề lần đầu thì không kèm gì
        var first = book.ArgsFor(r, "PC02", late: false);
        Assert.Equal((0, 0, false, null), (first.ExtraMinutes, first.PausedSeconds, first.Paused, first.StudentName));
    }

    [Fact]
    public void Machine_Not_In_Exam_Cannot_Add_Results()
    {
        var book = new QuizBook(_dir.File("q"), _time);
        var r = Started(book, ("PC01", "Nguyễn Văn An"));
        Assert.Equal("not-invited", book.Accept("PC99", Answer(r.Args.Id, true, 1, 0))!.Error);
        Assert.Null(book.Accept("PC99", Answer(r.Args.Id, false, 1)));
        Assert.Equal("unknown-quiz", book.Accept("PC01", new QuizAnswerMessage(null!, "", [], true))!.Error);
        Assert.Empty(r.Results);
    }

    [Fact]
    public async Task Reading_While_Machines_Submit_Never_Breaks()
    {
        var book = new QuizBook(_dir.File("q"), _time);
        var seats = Enumerable.Range(1, 40).Select(i => ($"PC{i:00}", $"Học Sinh {i:00}")).ToArray();
        var r = Started(book, seats);
        using var stop = new CancellationTokenSource();
        var reader = Task.Run(() =>
        {
            int n = 0;
            while (!stop.IsCancellationRequested)
            {
                n += r.Results.Values.Count(x => x.Final) + r.Events.Count(e => e.Count > 0) + r.Machines.Count(r.IsWorking) + r.Joined.Values.Count(v => v.Length > 0);
                QuizBook.ToCsv(r);
            }
            return n;
        });
        await Parallel.ForEachAsync(seats, (s, _) =>
        {
            for (int i = 0; i < 20; i++)
            {
                book.Accept(s.Item1, Answer(r.Args.Id, false, i % 2));
                if (i % 5 == 0) book.AddEvent(s.Item1, new ExamEventMessage(r.Args.Id, ExamEventKinds.Disconnected, null, 1, _time.Now));
            }
            book.Accept(s.Item1, Answer(r.Args.Id, true, 1, 0));
            return ValueTask.CompletedTask;
        });
        stop.Cancel();
        await reader; // ném "Collection was modified" nếu sửa tại chỗ
        Assert.Equal(40, r.Results.Values.Count(x => x.Final));
        Assert.Equal(160, r.Events.Count);
    }

    [Fact]
    public void Disk_Error_Keeps_Answers_And_Retries()
    {
        string folder = _dir.File("q");
        var book = new QuizBook(folder, _time);
        var r = Started(book, ("PC01", "Nguyễn Văn An"));
        var errors = new List<string>();
        book.SaveFailed += (_, e) => errors.Add(e);
        string tmp = Path.Combine(folder, r.Args.Id + ".json.tmp");
        Directory.CreateDirectory(tmp); // file tạm không ghi được
        Assert.True(book.Accept("PC01", Answer(r.Args.Id, true, 1, 0))!.Ok); // không ném lỗi ra luồng mạng
        book.Flush();
        Assert.Single(errors); // báo một lần, không lặp
        Directory.Delete(tmp);
        book.Flush();
        Assert.True(new QuizBook(folder, _time).Get(r.Args.Id)!.Submitted("PC01"));
    }

    [Fact]
    public void Drafts_Survive_Console_Restart_And_Machine_Names_Ignore_Case()
    {
        string folder = _dir.File("q");
        var book = new QuizBook(folder, _time);
        var r = Started(book, ("PC01", "Nguyễn Văn An"));
        book.Accept("PC01", Answer(r.Args.Id, false, 1));
        book.Flush();
        var again = new QuizBook(folder, _time).Get(r.Args.Id)!;
        Assert.Equal([1], again.Results["pc01"].Answers["q1"]);
        Assert.Equal("Nguyễn Văn An", again.Joined["pc01"]);
    }

    [Fact]
    public void Sync_Actions_Follow_Exam_State()
    {
        var book = new QuizBook(_dir.File("q"), _time);
        QuizSyncKind? For(string machine) => book.SyncActions(machine) is [var one] ? one.Kind : null;
        var r = Started(book, ("PC01", "Nguyễn Văn An"), ("PC02", "Trần Thị Bình"));
        book.AddLobbyMachine(r.Args.Id, "PC03");
        Assert.Equal(QuizSyncKind.Start, For("pc01"));
        Assert.Equal(QuizSyncKind.Lobby, For("PC03"));
        Assert.Null(For("PC09"));
        book.Accept("PC01", Answer(r.Args.Id, true, 1, 0));
        Assert.Null(For("PC01")); // đã nộp
        book.Assign(r.Args.Id, "PC04", "Trần Thị Bình", out _);
        Assert.Equal(QuizSyncKind.Stop, For("PC02")); // đã đổi máy
        _time.Now = _time.Now.AddMinutes(16);
        book.Begin(r.Args.Id);
        Assert.Null(For("PC04")); // quá giờ, chờ Console thu
        book.Stop(r.Args.Id);
        Assert.Equal(QuizSyncKind.Stop, For("PC04"));
        _time.Now = _time.Now.AddHours(7);
        Assert.Null(For("PC04"));

        var lobby = Lobby(book, ["Lê Minh Châu"], ["PC07"]);
        Assert.True(book.Cancel(lobby.Args.Id));
        Assert.Equal(QuizSyncKind.Stop, For("PC07"));
    }

    [Fact]
    public void Exam_Left_Open_By_A_Crashed_Console_Is_Closed_At_Its_Deadline()
    {
        var book = new QuizBook(_dir.File("q"), _time);
        var r = Started(book, ("PC01", "Nguyễn Văn An"));
        var deadline = r.Deadline;
        _time.Now = deadline.AddMinutes(1);
        Assert.False(r.IsAbandoned(_time.Now));
        _time.Now = deadline.AddDays(2);
        Assert.True(r.IsAbandoned(_time.Now));
        book.Stop(r.Args.Id);
        Assert.Equal(deadline, r.StoppedAt);
        Assert.False(r.IsAbandoned(_time.Now));
    }

    [Fact]
    public void Old_Start_Args_Without_New_Fields_Still_Work()
    {
        var args = JsonSerializer.Deserialize<QuizStartArgs>("""{"id":"0123456789abcdef0123456789abcdef","title":"x","questions":[{"id":"q1","text":"?","choices":["a","b"]}]}""", QlpmJson.Options)!;
        Assert.Null(args.Validate());
        Assert.Equal((0, 0, false), (args.ExtraMinutes, args.PausedSeconds, args.Paused));
        Assert.Equal("bad-minutes", (args with { ExtraMinutes = 121 }).Validate());
        Assert.Equal("bad-seconds", (args with { PausedSeconds = -1 }).Validate());
        Assert.Equal("bad-name", (args with { StudentName = new string('x', 81) }).Validate());
    }
}
