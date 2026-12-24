namespace QLPM.Core.Classroom;

/// <summary>Một HS trong bảng xếp hạng: điểm thang 10 (null: chưa nộp), thời gian làm bài.</summary>
public sealed record RankInput(string Name, string? ClassName, double? Score10, TimeSpan? Time, int? Session = null, string? Machine = null);

public sealed record RankRow(int Rank, string Name, string? ClassName, double Score10, string Grade, TimeSpan? Time, string Title, bool Praised, int? Session, string? Machine);

/// <summary>Xếp loại theo thang 10.</summary>
public static class ScoreGrades
{
    public const string Excellent = "Xuất sắc", Good = "Giỏi", Fair = "Khá", Pass = "Đạt", Weak = "Cần cố gắng";
    public static readonly string[] All = [Excellent, Good, Fair, Pass, Weak];

    public static string Of(double s) => s >= 9 ? Excellent : s >= 8 ? Good : s >= 6.5 ? Fair : s >= 5 ? Pass : Weak;

    public static string Range(string grade) => grade switch
    {
        Excellent => "≥ 9", Good => "8 – 9", Fair => "6,5 – 8", Pass => "5 – 6,5", _ => "< 5",
    };
}

/// <summary>Thống kê kết quả và bảng xếp hạng (cửa sổ Thống kê &amp; xếp hạng).</summary>
public sealed record QuizStatsResult(
    int Submitted, int Total, double? Average, double? Median, double? Highest, double? Lowest, TimeSpan? AverageTime,
    double PassRate, double GoodRate, int[] Histogram, IReadOnlyDictionary<string, int> Grades, IReadOnlyList<RankRow> Ranking)
{
    /// <summary>
    /// <paramref name="praiseFrom"/>: điểm từ mức này được tuyên dương. Xếp hạng: điểm cao trước, bằng điểm thì làm nhanh hơn trước;
    /// bằng cả điểm và thời gian (hoặc không rõ thời gian) thì cùng hạng.
    /// </summary>
    public static QuizStatsResult Compute(IReadOnlyList<RankInput> inputs, double praiseFrom = 8)
    {
        // Bảng hiện tới giây: phần lẻ của giây không được làm hai em cùng "20′00″" khác hạng
        var done = inputs.Where(i => i.Score10 is not null)
            .Select(i => i with { Time = i.Time is { } t ? TimeSpan.FromSeconds(Math.Floor(t.TotalSeconds)) : null }).ToList();
        var scores = done.Select(i => i.Score10!.Value).OrderBy(x => x).ToList();
        double? median = scores.Count == 0 ? null
            : scores.Count % 2 == 1 ? scores[scores.Count / 2] : Math.Round((scores[scores.Count / 2 - 1] + scores[scores.Count / 2]) / 2, 2);
        var times = done.Where(i => i.Time is not null).Select(i => i.Time!.Value).ToList();
        var hist = new int[10];
        foreach (var s in scores) hist[Math.Clamp((int)Math.Floor(s), 0, 9)]++; // 9–10 gồm cả 10
        var grades = ScoreGrades.All.ToDictionary(g => g, g => scores.Count(s => ScoreGrades.Of(s) == g));

        var ordered = done.OrderByDescending(i => i.Score10).ThenBy(i => i.Time ?? TimeSpan.MaxValue).ThenBy(i => i.Name, StringComparer.CurrentCulture).ToList();
        var ranking = new List<RankRow>();
        for (int k = 0; k < ordered.Count; k++)
        {
            var i = ordered[k];
            int rank = k > 0 && ordered[k - 1].Score10 == i.Score10 && ordered[k - 1].Time == i.Time ? ranking[k - 1].Rank : k + 1;
            double s = i.Score10!.Value;
            bool praised = s >= praiseFrom;
            string title = rank switch
            {
                1 => "🏆 Thủ khoa",
                2 => "🥈 Á khoa",
                3 => "🥉 Hạng ba",
                _ => praised ? "⭐ Tuyên dương" : "",
            };
            if (rank <= 3 && s < 5) title = ""; // không vinh danh bài chưa đạt
            ranking.Add(new RankRow(rank, i.Name, i.ClassName, s, ScoreGrades.Of(s), i.Time, title, praised, i.Session, i.Machine));
        }
        return new QuizStatsResult(done.Count, inputs.Count,
            scores.Count == 0 ? null : Math.Round(scores.Average(), 2), median,
            scores.Count == 0 ? null : scores[^1], scores.Count == 0 ? null : scores[0],
            times.Count == 0 ? null : TimeSpan.FromSeconds(Math.Round(times.Average(t => t.TotalSeconds))),
            scores.Count == 0 ? 0 : (double)scores.Count(s => s >= 5) / scores.Count,
            scores.Count == 0 ? 0 : (double)scores.Count(s => s >= 8) / scores.Count,
            hist, grades, ranking);
    }
}

/// <summary>Phân tích từng câu của một kỳ thi: tỉ lệ đúng, phương án sai nhiều nhất.</summary>
public sealed record QuestionStat(int Number, string Text, string Kind, double Points, int Answered, int Right, double AverageScore, string Key, string? CommonWrong)
{
    public double RightRate => Answered == 0 ? 0 : (double)Right / Answered;

    /// <summary>Rút gọn câu dài; câu có công thức giữ nguyên, vì cắt giữa công thức thì chỉ còn mã LaTeX.</summary>
    private static string Brief(string text) => text.Length > 120 && !ExamMath.HasMath(text) ? text[..119] + "…" : text;

    /// <summary>Các ca cùng đề: gộp bài đã nộp. Câu theo thứ tự đề gốc (mã câu giống nhau giữa các ca).</summary>
    public static List<QuestionStat> Analyze(IReadOnlyList<QuizRecord> sessions)
    {
        var list = new List<QuestionStat>();
        if (sessions.Count == 0) return list;
        var finals = sessions.SelectMany(s => s.Results.Where(kv => kv.Value.Final && !s.Transferred.ContainsKey(kv.Key)).Select(kv => kv.Value)).ToList();
        int n = 0;
        foreach (var k in sessions[0].Key)
        {
            n++;
            int right = 0;
            double sum = 0;
            var wrong = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var r in finals)
            {
                var (got, full) = QuizScoring.ScoreOne(k, r.Answers, r.Texts);
                sum += got;
                if (full) { right++; continue; }
                string a = QuizScoring.AnswerText(k.Question, r.Answers, r.Texts);
                if (a.Length > 0) wrong[a] = wrong.GetValueOrDefault(a) + 1;
            }
            string kind = k.Question.Kind switch
            {
                QuizKinds.TrueFalse => "Đúng/Sai", QuizKinds.Short => "Trả lời ngắn", QuizKinds.Fill => "Điền khuyết", QuizKinds.Order => "Sắp xếp",
                QuizKinds.Match => "Nối cột", QuizKinds.Group => "Phân loại", _ => k.Question.Multiple ? "Nhiều đáp án" : "Trắc nghiệm",
            };
            string text = k.Question.Text.Replace(QuizKinds.BlankToken, "___").ReplaceLineEndings(" ");
            var common = wrong.OrderByDescending(kv => kv.Value).FirstOrDefault();
            list.Add(new QuestionStat(n, Brief(text), kind, k.Question.Points, finals.Count, right,
                finals.Count == 0 ? 0 : Math.Round(sum / finals.Count, 2), QuizBook.KeyText(k),
                common.Key is null ? null : $"{common.Key} ({common.Value} HS)"));
        }
        return list;
    }
}

/// <summary>Hồ sơ tiến bộ: điểm thang 10 của từng HS qua các kỳ thi của một lớp.</summary>
public sealed record ProgressMatrix(IReadOnlyList<ProgressColumn> Columns, IReadOnlyList<ProgressRow> Rows);
public sealed record ProgressColumn(string RunId, string Title, DateTimeOffset At);
public sealed record ProgressRow(string Name, IReadOnlyList<double?> Scores, double? Average, double? Trend, bool InClass);

public static class QuizProgress
{
    /// <summary>
    /// Các kỳ thi của lớp <paramref name="classId"/> có ghi hồ sơ tiến bộ, cũ trước. Mỗi HS một dòng: điểm từng kỳ thi (theo cách lấy điểm
    /// của kỳ thi đó), điểm TB, xu hướng = trung bình 2 lần gần nhất − trung bình các lần trước (cần ≥ 2 lần thi).
    /// </summary>
    public static ProgressMatrix Build(QuizBook book, string classId, IReadOnlyList<string> students)
    {
        var runs = book.Runs.Where(g => g[0].ClassId == classId && g[0].SaveProgress).OrderBy(g => g[0].StartedAt).ToList();
        var columns = runs.Select(g => new ProgressColumn(g[0].RunId!, g[0].Args.Title, g[0].StartedAt)).ToList();
        var byRun = runs.Select(g => book.RunResults(g[0].RunId!, students)
                .Where(e => e.Result is { Final: true, Score: not null })
                .ToDictionary(e => QuizNames.Key(e.StudentName), e => ExamPaper.ToScale10(e.Result!.Score!.Value, e.Record!.Key.Sum(k => k.Question.Points))))
            .ToList();
        var names = students.Select(QuizNames.Clean).Where(n => n.Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
        var inClass = names.Select(QuizNames.Key).ToHashSet(StringComparer.Ordinal);
        var outsiders = byRun.SelectMany(d => d.Keys).Where(k => !inClass.Contains(k)).Distinct().ToList();
        var rows = new List<ProgressRow>();
        foreach (var (name, key, member) in names.Select(n => (n, QuizNames.Key(n), true))
                     .Concat(outsiders.Select(k => (FindName(runs, k) ?? k, k, false))))
        {
            var scores = byRun.Select(d => d.TryGetValue(key, out var s) ? s : (double?)null).ToList();
            var taken = scores.Where(s => s is not null).Select(s => s!.Value).ToList();
            double? trend = null;
            if (taken.Count >= 2)
            {
                var recent = taken.TakeLast(Math.Min(2, taken.Count - 1)).ToList();
                var earlier = taken.Take(taken.Count - recent.Count).ToList();
                trend = Math.Round(recent.Average() - earlier.Average(), 2);
            }
            rows.Add(new ProgressRow(name, scores, taken.Count == 0 ? null : Math.Round(taken.Average(), 2), trend, member));
        }
        return new ProgressMatrix(columns, rows);
    }

    private static string? FindName(IEnumerable<IReadOnlyList<QuizRecord>> runs, string key) =>
        runs.SelectMany(g => g).SelectMany(r => r.Joined.Values.Concat(r.Results.Values.Select(x => x.StudentName)))
            .FirstOrDefault(n => QuizNames.Key(n) == key);
}
