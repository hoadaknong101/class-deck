namespace QLPM.Core.Classroom;

/// <summary>
/// Trộn đề thành nhiều mã đề (đảo câu trong từng PHẦN, đảo phương án của câu cho phép đảo) và tạo đề ngẫu nhiên từ thư viện
/// theo số câu mỗi dạng × mức độ. Cùng hạt giống thì cùng kết quả (in lại được đúng mã đề cũ).
/// </summary>
public static class ExamVariants
{
    public const int MaxCodes = 24;

    /// <summary>Một mã đề: bản sao đề đã trộn, tiêu đề giữ nguyên.</summary>
    public sealed record Variant(string Code, ExamPaper Paper);

    /// <summary>Các mã đề <paramref name="firstCode"/>, firstCode+1… (vd. 101, 102…).</summary>
    public static List<Variant> Make(ExamPaper paper, int count, int firstCode = 101, bool shuffleQuestions = true, bool shuffleChoices = true, int seed = 0)
    {
        count = Math.Clamp(count, 1, MaxCodes);
        var list = new List<Variant>();
        for (int i = 0; i < count; i++)
        {
            int code = firstCode + i;
            // không dùng GetHashCode/HashCode.Combine: .NET đổi chúng mỗi lần mở chương trình, in lại hôm sau sẽ ra đề khác với bảng đáp án cũ
            var rng = new Random(VariantModes.SeedFor(paper.Id, FormattableString.Invariant($"{seed}:{code}")));
            list.Add(new Variant(code.ToString(System.Globalization.CultureInfo.InvariantCulture), Shuffle(paper, rng, shuffleQuestions, shuffleChoices)));
        }
        return list;
    }

    /// <summary>Bản sao đề đã trộn: câu đổi chỗ trong cùng PHẦN (thứ tự các PHẦN giữ nguyên); phương án đổi chỗ và đáp án đi theo.</summary>
    public static ExamPaper Shuffle(ExamPaper paper, Random rng, bool shuffleQuestions = true, bool shuffleChoices = true)
    {
        var copy = paper.Clone();
        if (shuffleQuestions)
        {
            var groups = new List<List<ExamQuestion>>();
            string? part = null;
            foreach (var q in copy.Questions)
            {
                if (groups.Count == 0 || q.Part != part) groups.Add([]);
                part = q.Part;
                groups[^1].Add(q);
            }
            copy.Questions = groups.SelectMany(g => g.OrderBy(_ => rng.Next()).ToList()).ToList();
        }
        if (shuffleChoices)
            foreach (var q in copy.Questions)
            {
                if (!ExamQuestionKinds.IsChoiceLike(q.Kind) || !q.Shuffle || q.Choices.Count < 2) continue;
                var order = Enumerable.Range(0, q.Choices.Count).OrderBy(_ => rng.Next()).ToList();
                q.Choices = order.Select(i => q.Choices[i]).ToList();
                q.Correct = q.Correct.Select(c => order.IndexOf(c)).Where(c => c >= 0).Order().ToList();
            }
        return copy;
    }

    /// <summary>Đáp án ngắn của một câu dùng cho bảng đáp án: "B", "AC", "ĐSĐS", "1024".</summary>
    public static string Key(ExamQuestion q) => q.Kind switch
    {
        ExamQuestionKinds.TrueFalse => string.Concat(q.Choices.Select((_, k) => q.Correct.Contains(k) ? "Đ" : "S")),
        ExamQuestionKinds.ShortAnswer => q.Answer ?? "",
        ExamQuestionKinds.Choice or ExamQuestionKinds.Multi => string.Concat(q.Correct.Order().Select(k => (char)('A' + k))),
        _ => ExamText.AnswerText(q),
    };

    // ───────────── Đề ngẫu nhiên ─────────────

    /// <summary>Cần <see cref="Count"/> câu dạng <see cref="Kind"/>, mức độ <see cref="Level"/> (null = mức nào cũng được).</summary>
    public sealed record Slot(string Kind, string? Level, int Count);

    /// <summary>Lọc câu nguồn: môn, khối (rỗng = tất cả), chuyên đề (rỗng = tất cả).</summary>
    public sealed record Filter(string? Subject, string? Grade, IReadOnlyCollection<string>? Topics);

    public sealed record RandomResult(ExamPaper Paper, List<string> Shortages);

    /// <summary>Câu trong thư viện khớp bộ lọc, bỏ câu trùng nội dung (cùng câu nằm ở nhiều đề).</summary>
    public static List<ExamQuestion> Pool(IEnumerable<ExamPaper> papers, Filter filter)
    {
        var cmp = StringComparer.CurrentCultureIgnoreCase;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<ExamQuestion>();
        foreach (var p in papers)
        {
            if (filter.Subject is { Length: > 0 } s && !cmp.Equals(p.Subject, s)) continue;
            if (filter.Grade is { Length: > 0 } g && !cmp.Equals(p.Grade, g)) continue;
            foreach (var q in p.Questions)
            {
                if (filter.Topics is { Count: > 0 } topics && (q.Topic is null || !topics.Contains(q.Topic, cmp))) continue;
                if (ExamText.CheckQuestion(q) is not null) continue;
                string key = q.Kind + "\n" + q.Text.Trim() + "\n" + string.Join("\n", q.Choices);
                if (seen.Add(key)) list.Add(q);
            }
        }
        return list;
    }

    /// <summary>Đếm câu sẵn có cho một ô (dạng × mức độ).</summary>
    public static int Available(IReadOnlyList<ExamQuestion> pool, string kind, string? level) =>
        pool.Count(q => q.Kind == kind && (level is null || q.Level == level));

    /// <summary>
    /// Bốc câu ngẫu nhiên theo các ô; ô có mức độ cụ thể bốc trước, ô "mức nào cũng được" bốc sau từ câu còn lại.
    /// Câu xếp theo dạng (TN → Đ/S → TLN), mỗi dạng một PHẦN như đề 2025. Thiếu câu thì báo trong <see cref="RandomResult.Shortages"/>.
    /// </summary>
    public static RandomResult Random(IReadOnlyList<ExamQuestion> pool, IEnumerable<Slot> slots, ExamPaper template, int seed)
    {
        var rng = new Random(seed);
        var used = new HashSet<ExamQuestion>(ReferenceEqualityComparer.Instance);
        var picked = new List<ExamQuestion>();
        var shortages = new List<string>();
        foreach (var slot in slots.Where(s => s.Count > 0).OrderBy(s => s.Level is null ? 1 : 0))
        {
            var candidates = pool.Where(q => q.Kind == slot.Kind && (slot.Level is null || q.Level == slot.Level) && !used.Contains(q))
                                 .OrderBy(_ => rng.Next()).Take(slot.Count).ToList();
            foreach (var q in candidates) used.Add(q);
            picked.AddRange(candidates);
            if (candidates.Count < slot.Count)
            {
                string level = slot.Level is null ? "" : " " + (ExamQuestion.Levels.FirstOrDefault(l => l.Code == slot.Level).Name ?? slot.Level);
                shortages.Add($"{ExamQuestionKinds.Label(slot.Kind)}{level}: cần {slot.Count}, chỉ có {candidates.Count}");
            }
        }
        string[] order = [.. ExamQuestionKinds.All];
        string[] roman = ["I", "II", "III", "IV", "V", "VI", "VII", "VIII"];
        string PartName(int index, string kind) => kind switch
        {
            ExamQuestionKinds.Choice => "Trắc nghiệm nhiều phương án lựa chọn",
            ExamQuestionKinds.TrueFalse => "Trắc nghiệm đúng sai",
            ExamQuestionKinds.ShortAnswer => "Trắc nghiệm trả lời ngắn",
            _ => ExamQuestionKinds.Label(kind),
        } is var name ? $"PHẦN {roman[index]}. {name}" : "";
        var paper = template.Clone();
        paper.Id = ClassBook.NewId();
        paper.FilePath = null;
        paper.CreatedAt = paper.UpdatedAt = default;
        var kinds = order.Where(k => picked.Any(q => q.Kind == k)).ToList();
        paper.Questions = picked
            .OrderBy(q => Array.IndexOf(order, q.Kind))
            .ThenBy(q => ExamQuestion.Levels.ToList().FindIndex(l => l.Code == q.Level) is var i && i < 0 ? 9 : i)
            .Select(q =>
            {
                var c = q.Clone();
                c.Part = kinds.Count > 1 ? PartName(kinds.IndexOf(q.Kind), q.Kind) : null;
                return c;
            }).ToList();
        return new RandomResult(paper, shortages);
    }
}
