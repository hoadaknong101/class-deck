using QLPM.Core.Classroom;
using QLPM.Core.Protocol;

namespace QLPM.Tests;

/// <summary>Thi theo ca: phòng chờ chọn tên, bắt đầu tính giờ, vào muộn, cộng giờ, nhiều ca một kỳ thi, kết quả gộp.</summary>
public class QuizSessionTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 12, 21, 8, 0, 0, TimeSpan.Zero));

    public void Dispose() => _dir.Dispose();

    private static readonly List<string> Class = ["Nguyễn Văn An", "Trần Thị Bình", "Lê Minh Châu", "Phạm Thu Dung"];

    private static (QuizStartArgs Args, List<QuizKeyQuestion> Key) Exam(int minutes = 15)
    {
        var parsed = QuizText.Parse("Câu 1: 1 + 1 = ?\nA. 1\n*B. 2\n\nCâu 2: 2 + 2 = ?\n*A. 4\nB. 5\n", requireAnswers: true);
        Assert.Empty(parsed.Errors);
        return (new QuizStartArgs(StreamIds.New(), "Kiểm tra Tin 7", parsed.Questions.Select(q => q.Question).ToList(), DurationMinutes: minutes), parsed.Questions);
    }

    private QuizRecord Open(QuizBook book, string? runId, IEnumerable<string> roster, string[] machines, bool allowOther = false)
    {
        var (args, key) = Exam();
        return book.OpenSession(args, key, runId, "lop7", "7A", "de1", roster, allowOther, machines);
    }

    private static QuizAnswerMessage Final(string quizId, string name, params int[] picks) =>
        new(quizId, name, new() { ["q1"] = [picks[0]], ["q2"] = [picks[1]] }, Final: true);

    [Fact]
    public void Lobby_Join_Rules()
    {
        var book = new QuizBook(_dir.File("q"), _time);
        var r = Open(book, null, Class, ["PC01", "PC02", "PC03"]);
        Assert.True(r.InLobby);
        Assert.Equal(1, r.Session);

        var ok = book.Join("PC01", new QuizJoinMessage(r.Args.Id, "  nguyễn  văn an "));
        Assert.Null(ok.Error);
        Assert.Equal("Nguyễn Văn An", ok.Joined); // đúng chữ trong danh sách lớp
        Assert.Contains("Nguyễn Văn An", ok.Taken);

        // máy khác chọn trùng tên: từ chối
        var dup = book.Join("PC02", new QuizJoinMessage(r.Args.Id, "Nguyễn Văn An"));
        Assert.Equal(QuizJoinErrors.Taken, dup.Error);
        Assert.Null(dup.Joined);
        // tên ngoài danh sách khi GV không cho tự gõ
        Assert.Equal(QuizJoinErrors.NotInRoster, book.Join("PC02", new QuizJoinMessage(r.Args.Id, "Người Lạ")).Error);
        // máy không có trong ca
        Assert.Equal(QuizJoinErrors.NotInvited, book.Join("PC09", new QuizJoinMessage(r.Args.Id, "Lê Minh Châu")).Error);
        // đổi tên: bỏ tên cũ, tên cũ trống lại cho máy khác
        Assert.Null(book.Join("PC01", new QuizJoinMessage(r.Args.Id, "Lê Minh Châu")).Error);
        Assert.Null(book.Join("PC02", new QuizJoinMessage(r.Args.Id, "Nguyễn Văn An")).Error);
        // bỏ chọn
        Assert.Null(book.Join("PC02", new QuizJoinMessage(r.Args.Id, null)).Error);
        Assert.False(r.Joined.ContainsKey("PC02"));
        // GV gỡ tên
        Assert.True(book.Unjoin(r.Args.Id, "PC01"));
        Assert.Empty(r.Joined);
    }

    [Fact]
    public void Allow_Other_Name_And_No_Class()
    {
        var book = new QuizBook(_dir.File("q"), _time);
        var r = Open(book, null, [], ["PC01", "PC02"], allowOther: true);
        Assert.Null(book.Join("PC01", new QuizJoinMessage(r.Args.Id, "Hoàng   Gia Bảo")).Error);
        Assert.Equal("Hoàng Gia Bảo", r.Joined["PC01"]);
        Assert.Equal(QuizJoinErrors.BadName, book.Join("PC02", new QuizJoinMessage(r.Args.Id, "x")).Error);
        // Unicode dựng sẵn / tổ hợp coi là một tên
        Assert.Equal(QuizJoinErrors.Taken, book.Join("PC02", new QuizJoinMessage(r.Args.Id, "Hoàng Gia Bảo".Normalize(System.Text.NormalizationForm.FormD))).Error);
    }

    [Fact]
    public void Begin_Starts_Clock_And_Uses_Chosen_Name()
    {
        var book = new QuizBook(_dir.File("q"), _time);
        var r = Open(book, null, Class, ["PC01", "PC02", "PC03"]);
        book.Join("PC01", new QuizJoinMessage(r.Args.Id, "Nguyễn Văn An"));
        book.Join("PC02", new QuizJoinMessage(r.Args.Id, "Trần Thị Bình"));

        // chưa bắt đầu: không nhận bài
        var early = book.Accept("PC01", Final(r.Args.Id, "Nguyễn Văn An", 1, 0));
        Assert.False(early!.Ok);
        Assert.Equal("not-started", early.Error);

        _time.Now = _time.Now.AddMinutes(3); // HS chọn tên mất 3 phút: chưa tính vào giờ thi
        Assert.Equal(["PC01", "PC02"], book.Begin(r.Args.Id));
        Assert.False(r.InLobby);
        Assert.Equal(_time.Now, r.StartedAt);
        Assert.Equal(_time.Now.AddMinutes(15), r.Deadline);

        // đã vào thi: không đổi tên được nữa
        Assert.Equal(QuizJoinErrors.Started, book.Join("PC01", new QuizJoinMessage(r.Args.Id, "Lê Minh Châu")).Error);
        Assert.False(book.Unjoin(r.Args.Id, "PC01"));

        // tên trong bài nộp là tên đã chọn, không phải tên máy HS gửi
        var ack = book.Accept("PC01", Final(r.Args.Id, "ai đó", 1, 0));
        Assert.True(ack!.Ok);
        Assert.Equal(2, ack.Score);
        Assert.Equal("Nguyễn Văn An", r.Results["PC01"].StudentName);

        // vào muộn: PC03 chọn tên sau khi bắt đầu
        _time.Now = _time.Now.AddMinutes(4);
        book.Join("PC03", new QuizJoinMessage(r.Args.Id, "Lê Minh Châu"));
        Assert.Equal(["PC03"], book.Begin(r.Args.Id));
        Assert.Equal(_time.Now.AddMinutes(11), r.Deadline); // giờ ca không đổi
        Assert.Equal(4 * 60, book.ElapsedSeconds(r));
        Assert.True(book.CanAutoStart(r)); // trong giới hạn vào trễ 10 phút
        Assert.Equal(4 * 60, book.ArgsFor(r, "PC03", late: true).ElapsedSeconds);
        Assert.Empty(book.Begin(r.Args.Id));
    }

    [Fact]
    public void Extend_Moves_Deadline()
    {
        var book = new QuizBook(_dir.File("q"), _time);
        var r = Open(book, null, Class, ["PC01"]);
        Assert.Null(book.Extend(r.Args.Id, 5)); // phòng chờ: chưa cộng được
        book.Join("PC01", new QuizJoinMessage(r.Args.Id, "Nguyễn Văn An"));
        book.Begin(r.Args.Id);
        Assert.Equal(5, book.Extend(r.Args.Id, 5));
        Assert.Equal(10, book.Extend(r.Args.Id, 5));
        Assert.Equal(r.StartedAt.AddMinutes(25), r.Deadline);
        Assert.Null(new QuizExtendArgs(r.Args.Id, 10).Validate());
        Assert.Equal("bad-minutes", new QuizExtendArgs(r.Args.Id, 500).Validate());
    }

    [Fact]
    public void Several_Sessions_Merge_Into_One_Run()
    {
        var book = new QuizBook(_dir.File("q"), _time);
        // Ca 1: An, Bình làm bài; Bình không nộp kịp (mất điện)
        var s1 = Open(book, null, Class, ["PC01", "PC02"]);
        book.Join("PC01", new QuizJoinMessage(s1.Args.Id, "Nguyễn Văn An"));
        book.Join("PC02", new QuizJoinMessage(s1.Args.Id, "Trần Thị Bình"));
        book.Begin(s1.Args.Id);
        book.Accept("PC01", Final(s1.Args.Id, "", 1, 0));
        book.Accept("PC02", new QuizAnswerMessage(s1.Args.Id, "", new() { ["q1"] = [0] }, Final: false));
        book.Stop(s1.Args.Id);

        var done = book.DoneNames(s1.RunId!);
        Assert.Contains(QuizNames.Key("Nguyễn Văn An"), done);
        Assert.DoesNotContain(QuizNames.Key("Trần Thị Bình"), done); // chưa nộp: được thi lại ở ca sau

        // Ca 2 cùng kỳ thi: danh sách chỉ còn HS chưa thi
        var roster = Class.Where(n => !done.Contains(QuizNames.Key(n))).ToList();
        var s2 = Open(book, s1.RunId, roster, ["PC01", "PC02"]);
        Assert.Equal(2, s2.Session);
        Assert.Equal(s1.RunId, s2.RunId);
        Assert.Equal(QuizJoinErrors.NotInRoster, book.Join("PC01", new QuizJoinMessage(s2.Args.Id, "Nguyễn Văn An")).Error);
        book.Join("PC01", new QuizJoinMessage(s2.Args.Id, "Trần Thị Bình"));
        book.Join("PC02", new QuizJoinMessage(s2.Args.Id, "Lê Minh Châu"));
        book.Begin(s2.Args.Id);
        book.Accept("PC01", Final(s2.Args.Id, "", 1, 1));
        book.Accept("PC02", Final(s2.Args.Id, "", 0, 0));
        book.Stop(s2.Args.Id);

        var results = book.RunResults(s1.RunId!, Class);
        Assert.Equal(4, results.Count);
        Assert.Equal(1, results[0].Record!.Session);
        Assert.Equal(2, results[0].Result!.Score);
        Assert.Equal(2, results[1].Record!.Session); // Bình: lấy bài đã nộp ở ca 2, không phải bài dở ở ca 1
        Assert.Equal(1, results[1].Result!.Score);
        Assert.Equal(1, results[2].Result!.Score);
        Assert.Null(results[3].Record); // Dung chưa thi
        Assert.Single(book.Runs);
        Assert.Equal(2, book.SessionsOf(s1.RunId!).Count);

        // lưu và đọc lại đủ thông tin ca thi
        var again = new QuizBook(_dir.File("q"), _time);
        var r2 = again.Get(s2.Args.Id)!;
        Assert.Equal(2, r2.Session);
        Assert.Equal("Trần Thị Bình", r2.Joined["PC01"]);
        Assert.Equal(roster, r2.Roster);
        Assert.Equal(4, again.RunResults(s1.RunId!, Class).Count(e => e.InRoster));
    }

    [Fact]
    public void Cancel_Only_In_Lobby()
    {
        var book = new QuizBook(_dir.File("q"), _time);
        var r = Open(book, null, Class, ["PC01"]);
        Assert.True(book.Cancel(r.Args.Id));
        Assert.Null(book.Get(r.Args.Id));
        Assert.Null(new QuizBook(_dir.File("q"), _time).Get(r.Args.Id));

        var r2 = Open(book, null, Class, ["PC01"]);
        book.Join("PC01", new QuizJoinMessage(r2.Args.Id, "Nguyễn Văn An"));
        book.Begin(r2.Args.Id);
        Assert.False(book.Cancel(r2.Args.Id));
    }

    [Fact]
    public void Lobby_Args_Validate()
    {
        Assert.Null(new QuizLobbyArgs("abc123", "Đề", "7A", Class, false, 45, 20).Validate());
        Assert.Equal("bad-roster", new QuizLobbyArgs("abc123", "Đề", "7A", [], false, 45, 20).Validate());
        Assert.Null(new QuizLobbyArgs("abc123", "Đề", null, [], true, 45, 20).Validate());
        Assert.Equal("bad-roster", new QuizLobbyArgs("abc123", "Đề", "7A", [new string('a', 81)], false, 45, 20).Validate());
        Assert.Equal("bad-duration", new QuizLobbyArgs("abc123", "Đề", "7A", Class, false, 0, 20).Validate());
    }

    [Fact]
    public void Breakdown_By_Kind()
    {
        var paper = new ExamPaper
        {
            Title = "Đề",
            Questions =
            [
                new() { Kind = ExamQuestionKinds.Choice, Text = "a", Choices = ["x", "y"], Correct = [1], Points = 0.5 },
                new() { Kind = ExamQuestionKinds.TrueFalse, Text = "b", Choices = ["1", "2", "3", "4"], Correct = [0, 1], Points = 1 },
                new() { Kind = ExamQuestionKinds.ShortAnswer, Text = "c", Answer = "8", Points = 0.5 },
            ],
        };
        var (key, _) = ExamLibrary.ToQuiz(paper);
        var answers = new Dictionary<string, List<int>>
        {
            [key[0].Question.Id] = [1],
            [key[1].Question.Id] = [QuizKinds.TrueFalseAnswer(0, true), QuizKinds.TrueFalseAnswer(1, true), QuizKinds.TrueFalseAnswer(2, false), QuizKinds.TrueFalseAnswer(3, false)],
        };
        var texts = new Dictionary<string, string> { [key[2].Question.Id] = "8" };
        var r = new QuizResult("PC01", "An", answers, true, DateTimeOffset.UtcNow, 2, 2, 3, texts);
        var b = QuizBreakdown.Of(key, r);
        Assert.Equal((0.5, 1.0, 0.5), (b.Choice, b.TrueFalse, b.Short));
        Assert.True(b.HasChoice && b.HasTrueFalse && b.HasShort);
    }
}
