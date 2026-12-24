using QLPM.Core.Classroom;
using QLPM.Core.Protocol;

namespace QLPM.Tests;

/// <summary>Phòng thi: tạm dừng, mã đề, vào trễ / đổi máy, công bố bài chữa, cách lấy điểm thi lại, thống kê &amp; xếp hạng, tiến bộ HS.</summary>
public class QuizSessionExtrasTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 12, 21, 8, 0, 0, TimeSpan.Zero));

    public void Dispose() => _dir.Dispose();

    private static readonly List<string> Class = ["Nguyễn Văn An", "Trần Thị Bình", "Lê Minh Châu", "Phạm Thu Dung"];

    private QuizRecord Open(QuizBook book, string[] machines, QuizSessionOptions? options = null, string? runId = null, string classId = "lop7")
    {
        var parsed = QuizText.Parse("Câu 1: 1 + 1 = ?\nA. 1\n*B. 2\n\nCâu 2: 2 + 2 = ?\n*A. 4\nB. 5\n", requireAnswers: true);
        var args = new QuizStartArgs(StreamIds.New(), "Kiểm tra Tin 7", parsed.Questions.Select(q => q.Question).ToList(), DurationMinutes: 15,
            ShuffleQuestions: true, ShuffleChoices: true);
        return book.OpenSession(args, parsed.Questions, runId, classId, "7A", "de1", Class, false, machines, options);
    }

    private static QuizAnswerMessage Final(string quizId, params int[] picks) =>
        new(quizId, "x", new() { ["q1"] = [picks[0]], ["q2"] = [picks[1]] }, Final: true);

    private QuizRecord Started(QuizBook book, QuizSessionOptions? options = null, string? runId = null, params (string Machine, string Name)[] joins)
    {
        var r = Open(book, joins.Select(j => j.Machine).ToArray(), options, runId);
        foreach (var (m, n) in joins) Assert.Null(book.Join(m, new QuizJoinMessage(r.Args.Id, n)).Error);
        book.Begin(r.Args.Id);
        return r;
    }

    [Fact]
    public void Pause_Stops_Clock_And_Moves_Deadline()
    {
        var book = new QuizBook(_dir.File("q"), _time);
        var r = Started(book, null, null, ("PC01", "Nguyễn Văn An"));
        var deadline = r.Deadline;
        _time.Now = _time.Now.AddMinutes(5);
        Assert.True(book.SetPaused(r.Args.Id, true));
        Assert.False(book.SetPaused(r.Args.Id, true));
        _time.Now = _time.Now.AddMinutes(3);
        Assert.Equal(deadline.AddMinutes(3), r.DeadlineAt(_time.Now)); // đang dừng: hết giờ lùi theo
        Assert.Equal(TimeSpan.FromMinutes(5), r.WorkTime(_time.Now));
        Assert.True(book.SetPaused(r.Args.Id, false));
        Assert.Equal(180, r.PausedSeconds);
        Assert.Equal(deadline.AddMinutes(3), r.Deadline);
        Assert.False(r.IsPaused);
    }

    [Fact]
    public void Codes_Rotate_And_Seed_Is_Stable()
    {
        var book = new QuizBook(_dir.File("q"), _time);
        var r = Started(book, new QuizSessionOptions(VariantModes.Codes, CodeCount: 2), null,
            ("PC01", "Nguyễn Văn An"), ("PC02", "Trần Thị Bình"), ("PC03", "Lê Minh Châu"));
        Assert.Equal(["101", "102", "101"], new[] { "PC01", "PC02", "PC03" }.Select(m => r.Codes[m]));
        var a1 = book.ArgsFor(r, "PC01", late: false);
        var a3 = book.ArgsFor(r, "PC03", late: false);
        Assert.Equal("101", a1.Code);
        Assert.Equal(a1.Seed, a3.Seed); // cùng mã đề → cùng cách trộn
        Assert.NotEqual(a1.Seed, book.ArgsFor(r, "PC02", late: false).Seed);
        Assert.Equal(VariantModes.SeedFor(r.RunId!, "101"), a1.Seed);
        Assert.Null(a1.Validate());

        // không trộn: không mã, không đảo
        var plain = Started(book, new QuizSessionOptions(VariantModes.None), null, ("PC09", "Phạm Thu Dung"));
        var p = book.ArgsFor(plain, "PC09", late: false);
        Assert.False(p.ShuffleQuestions);
        Assert.Null(p.Code);
    }

    [Fact]
    public void Late_Limit_Then_Teacher_Admits()
    {
        var book = new QuizBook(_dir.File("q"), _time);
        var r = Started(book, new QuizSessionOptions(LateLimitMinutes: 10), null, ("PC01", "Nguyễn Văn An"));
        r.LobbyMachines.Add("PC02");
        _time.Now = _time.Now.AddMinutes(12);
        Assert.False(book.CanAutoStart(r)); // quá 10 phút: HS chọn tên xong phải chờ GV
        Assert.True(book.AddLobbyMachine(r.Args.Id, "PC05"));
        Assert.Null(book.Assign(r.Args.Id, "PC05", "trần thị bình", out var moved));
        Assert.Null(moved);
        Assert.Equal("Trần Thị Bình", r.Joined["PC05"]);
        Assert.Equal(["PC05"], book.Begin(r.Args.Id));
        Assert.Equal("Vào muộn", r.Notes["PC05"]);
        Assert.Equal(12 * 60, book.ArgsFor(r, "PC05", late: true).ElapsedSeconds);
    }

    [Fact]
    public void Assign_Moves_Student_To_New_Machine()
    {
        var book = new QuizBook(_dir.File("q"), _time);
        var r = Started(book, null, null, ("PC01", "Nguyễn Văn An"), ("PC02", "Trần Thị Bình"));
        // PC01 hỏng: An sang PC07
        Assert.Null(book.Assign(r.Args.Id, "PC07", "Nguyễn Văn An", out var moved));
        Assert.Equal("PC01", moved);
        Assert.Equal("PC07", r.Transferred["PC01"]);
        Assert.Equal("Đổi từ máy PC01", r.Notes["PC07"]);
        Assert.Equal(["PC07"], book.Begin(r.Args.Id));
        // bài từ máy cũ không nhận nữa
        Assert.False(book.Accept("PC01", Final(r.Args.Id, 1, 0))!.Ok);
        Assert.True(book.Accept("PC07", Final(r.Args.Id, 1, 0))!.Ok);
        // HS đã nộp: không chuyển được nữa
        Assert.Equal(QuizJoinErrors.Taken, book.Assign(r.Args.Id, "PC08", "Nguyễn Văn An", out _));
        // máy đang làm bài của HS khác: không gán tên khác
        Assert.Equal(QuizJoinErrors.Started, book.Assign(r.Args.Id, "PC02", "Lê Minh Châu", out _));
        var results = book.RunResults(r.RunId!, Class);
        Assert.Equal("PC07", results.Single(e => e.StudentName == "Nguyễn Văn An").Machine);
        Assert.DoesNotContain(results, e => e.Machine == "PC01");
    }

    [Fact]
    public void Rejoin_Marks_Machine()
    {
        var book = new QuizBook(_dir.File("q"), _time);
        var r = Started(book, null, null, ("PC01", "Nguyễn Văn An"));
        Assert.True(book.MarkRejoin(r.Args.Id, "PC01"));
        Assert.Equal("Vào lại", r.Notes["PC01"]);
        Assert.True(book.Accept("PC01", Final(r.Args.Id, 1, 0))!.Ok);
        Assert.False(book.MarkRejoin(r.Args.Id, "PC01")); // đã nộp
    }

    [Theory]
    [InlineData(RetakePolicies.Best, 2.0)]
    [InlineData(RetakePolicies.First, 1.0)]
    [InlineData(RetakePolicies.Last, 0.0)]
    public void Retake_Policy_Picks_Score(string policy, double expected)
    {
        var book = new QuizBook(_dir.File("q"), _time);
        var options = new QuizSessionOptions(RetakePolicy: policy, AllowRetake: true);
        var s1 = Started(book, options, null, ("PC01", "Nguyễn Văn An"));
        book.Accept("PC01", Final(s1.Args.Id, 1, 1)); // 1 điểm
        _time.Now = _time.Now.AddMinutes(20);
        var s2 = Started(book, options, s1.RunId, ("PC02", "Nguyễn Văn An"));
        book.Accept("PC02", Final(s2.Args.Id, 1, 0)); // 2 điểm
        _time.Now = _time.Now.AddMinutes(20);
        var s3 = Started(book, options, s1.RunId, ("PC03", "Nguyễn Văn An"));
        book.Accept("PC03", Final(s3.Args.Id, 0, 1)); // 0 điểm
        var an = book.RunResults(s1.RunId!, Class).Single(e => e.StudentName == "Nguyễn Văn An");
        Assert.Equal(expected, an.Result!.Score);
    }

    [Fact]
    public void Review_Hides_Answers_Unless_Allowed()
    {
        var book = new QuizBook(_dir.File("q"), _time);
        // không trộn đề, để so thẳng với thứ tự gốc (đề có trộn: Review_Uses_The_Order_The_Student_Saw)
        var r = Started(book, new QuizSessionOptions(VariantModes.None), null, ("PC01", "Nguyễn Văn An"));
        Assert.Null(QuizBook.BuildReview(r, "PC01", ReviewModes.Marks)); // chưa nộp
        book.Accept("PC01", Final(r.Args.Id, 1, 1));
        var marks = QuizBook.BuildReview(r, "PC01", ReviewModes.Marks)!;
        Assert.Equal([true, false], marks.Items.Select(i => i.Correct));
        Assert.All(marks.Items, i => Assert.Null(i.Answer));
        var answers = QuizBook.BuildReview(r, "PC01", ReviewModes.Answers)!;
        Assert.Equal(["B", "A"], answers.Items.Select(i => i.Answer));
        var score = QuizBook.BuildReview(r, "PC01", ReviewModes.Score)!;
        Assert.Empty(score.Items);
        Assert.Equal(1, score.Score);
        book.MarkPublished(r.Args.Id, review: true);
        Assert.NotNull(r.ReviewPublishedAt);
    }

    [Fact]
    public void Review_Uses_The_Order_The_Student_Saw()
    {
        var book = new QuizBook(_dir.File("q"), _time);
        var questions = Enumerable.Range(1, 8).Select(i => new QuizQuestion("q" + i, "Câu gốc " + i, ["w", "x", "y", "z"])).ToList();
        questions.Add(new QuizQuestion("q9", "Xếp nhóm", ["Lợn", "Ngô", "Gà"], false, 1, QuizKinds.Group, "aW1n", null, ["Động vật", "Thực vật"]));
        var key = questions.Select(q => new QuizKeyQuestion(q, q.Kind is null ? [2] : [0, 1, 0])).ToList();
        var args = new QuizStartArgs(StreamIds.New(), "Đề", questions, ShuffleQuestions: true, ShuffleChoices: true);
        var r = book.OpenSession(args, key, null, null, "7A", null, ["Nguyễn Văn An"], false, ["PC01"]);
        Assert.Null(book.Join("PC01", new QuizJoinMessage(args.Id, "Nguyễn Văn An")).Error);
        book.Begin(args.Id);
        var sent = book.ArgsFor(r, "PC01", late: false);
        Assert.NotNull(sent.Seed);
        Assert.Equal(sent.Seed, book.ArgsFor(r, "PC01", late: true).Seed); // nối lại không bị trộn lại
        var seen = QuizOrder.Build(sent.Questions, sent.Seed, sent.ShuffleQuestions, sent.ShuffleChoices);

        var answers = questions.ToDictionary(q => q.Id, q => q.Kind is null ? new List<int> { 1 } : [0, 0, -1]);
        book.Accept("PC01", new QuizAnswerMessage(args.Id, "Nguyễn Văn An", answers, true));
        var review = QuizBook.BuildReview(r, "PC01", ReviewModes.Answers)!;
        Assert.Equal(seen.Select(s => s.Question.Text), review.Items.Select(i => i.Text));
        Assert.NotEqual(questions.Select(q => q.Text), review.Items.Select(i => i.Text));
        foreach (var item in review.Items.Where(i => i.Kind is null))
        {
            Assert.Equal("x", item.Choices[item.Given[0] - 'A']);
            Assert.Equal("y", item.Choices[item.Answer![0] - 'A']);
        }
        var group = review.Items.Single(i => i.Kind == QuizKinds.Group);
        Assert.Contains("Ngô → Động vật", group.Given);
        Assert.Contains("Gà → (bỏ trống)", group.Given);
        Assert.Contains("Ngô → Thực vật", group.Answer);
        Assert.Equal("aW1n", group.Image);
    }

    [Fact]
    public void Same_Displayed_Time_Shares_The_Rank()
    {
        var ranking = QuizStatsResult.Compute([new("An", "7A", 10, TimeSpan.FromSeconds(1200.2)), new("Bình", "7A", 10, TimeSpan.FromSeconds(1200.9))]).Ranking;
        Assert.All(ranking, r => Assert.Equal(1, r.Rank));
    }

    [Fact]
    public void Stats_Ranking_Ties_And_Titles()
    {
        static TimeSpan m(double x) => TimeSpan.FromMinutes(x);
        var stats = QuizStatsResult.Compute(
        [
            new("An", "7A", 9.5, m(10)), new("Bình", "7A", 9.5, m(12)), new("Châu", "7A", 8, m(9)), new("Dung", "7A", 8, m(9)),
            new("Giang", "7A", 4, m(15)), new("Hà", "7A", null, null),
        ], praiseFrom: 8);
        Assert.Equal(5, stats.Submitted);
        Assert.Equal(6, stats.Total);
        Assert.Equal(8, stats.Median);
        Assert.Equal(7.8, stats.Average);
        Assert.Equal(0.8, stats.PassRate, 3);
        Assert.Equal([1, 2, 3, 3, 5], stats.Ranking.Select(r => r.Rank));
        Assert.Equal("🏆 Thủ khoa", stats.Ranking[0].Title);
        Assert.Equal("🥉 Hạng ba", stats.Ranking[3].Title); // đồng hạng 3
        Assert.Equal("", stats.Ranking[4].Title);
        Assert.Equal(2, stats.Histogram[9]);
        Assert.Equal(1, stats.Histogram[4]);
        Assert.Equal(2, stats.Grades[ScoreGrades.Excellent]);
        Assert.Equal(1, stats.Grades[ScoreGrades.Weak]);
        Assert.Equal(ScoreGrades.Fair, ScoreGrades.Of(6.5));
    }

    [Fact]
    public void Question_Analysis_And_Progress()
    {
        var book = new QuizBook(_dir.File("q"), _time);
        var r = Started(book, null, null, ("PC01", "Nguyễn Văn An"), ("PC02", "Trần Thị Bình"));
        book.Accept("PC01", Final(r.Args.Id, 1, 0));
        book.Accept("PC02", Final(r.Args.Id, 1, 1));
        var q = QuestionStat.Analyze([r]);
        Assert.Equal(2, q[0].Right);
        Assert.Equal(1, q[1].Right);
        Assert.Equal("A", q[1].Key);
        Assert.StartsWith("B", q[1].CommonWrong);

        _time.Now = _time.Now.AddDays(7);
        var r2 = Started(book, null, null, ("PC01", "Nguyễn Văn An"), ("PC02", "Trần Thị Bình"));
        book.Accept("PC01", Final(r2.Args.Id, 0, 1));
        book.Accept("PC02", Final(r2.Args.Id, 1, 0));
        var m = QuizProgress.Build(book, "lop7", Class);
        Assert.Equal(2, m.Columns.Count);
        var an = m.Rows.Single(x => x.Name == "Nguyễn Văn An");
        Assert.Equal([10.0, 0.0], an.Scores);
        Assert.Equal(-10, an.Trend);
        Assert.Equal([null, null], m.Rows.Single(x => x.Name == "Phạm Thu Dung").Scores);

        // kỳ thi không lưu hồ sơ tiến bộ thì không vào ma trận
        Started(book, new QuizSessionOptions(SaveProgress: false), null, ("PC03", "Lê Minh Châu"));
        Assert.Equal(2, QuizProgress.Build(book, "lop7", Class).Columns.Count);
    }

    [Fact]
    public void New_Args_Validate()
    {
        var args = new QuizStartArgs(StreamIds.New(), "T", [new QuizQuestion("q1", "1+1", ["1", "2"])], DurationMinutes: 5);
        Assert.Null(args.Validate());
        Assert.Equal("bad-elapsed", (args with { ElapsedSeconds = -1 }).Validate());
        Assert.Equal("bad-code", (args with { Code = new string('1', 11) }).Validate());
        Assert.Equal("bad-seconds", new QuizPauseArgs(args.Id, true, -5).Validate());
        Assert.Null(new QuizPauseArgs(args.Id, true, 60).Validate());
    }
}
