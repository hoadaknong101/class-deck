namespace QLPM.Core.Classroom;

/// <summary>
/// Thứ tự câu và phương án một máy HS hiện ra. Máy HS dùng để vẽ đề, máy GV dùng cùng hạt giống để bài chữa khớp số câu và chữ A, B, C mà
/// HS đã thấy. Không đổi cách rút số ngẫu nhiên ở đây: Agent bản khác dùng cùng hạt giống phải ra cùng thứ tự.
/// </summary>
public static class QuizOrder
{
    /// <param name="Question">Câu gốc.</param>
    /// <param name="Choices">Vị trí hiện → chỉ số gốc của phương án (hoặc dòng của câu phân loại).</param>
    public sealed record Item(QuizQuestion Question, List<int> Choices);

    /// <param name="seed">Null: mỗi lần gọi một thứ tự khác.</param>
    public static List<Item> Build(IReadOnlyList<QuizQuestion> questions, int? seed, bool shuffleQuestions, bool shuffleChoices)
    {
        var rng = seed is { } s ? new Random(s) : new Random();
        // xáo câu trong từng phần (giữ thứ tự các phần: PHẦN I trước PHẦN II…)
        var ordered = shuffleQuestions
            ? questions.Select((q, i) => (q, i)).GroupBy(x => x.q.Part ?? "").OrderBy(g => g.Min(x => x.i))
                .SelectMany(g => g.OrderBy(_ => rng.Next()).Select(x => x.q)).ToList()
            : questions;
        var items = new List<Item>();
        foreach (var q in ordered)
        {
            var order = Enumerable.Range(0, q.Choices.Count).ToList();
            // Đúng/Sai, sắp xếp, nối cột và câu gõ chữ giữ nguyên thứ tự
            bool shuffles = q.Kind is null or QuizKinds.Choice or QuizKinds.Group;
            if (shuffleChoices && shuffles) order = order.OrderBy(_ => rng.Next()).ToList();
            items.Add(new Item(q, order));
        }
        return items;
    }
}
