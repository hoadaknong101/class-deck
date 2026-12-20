namespace QLPM.Core.Classroom;

/// <summary>
/// Công thức trong nội dung câu hỏi: $…$ (trong dòng) và $$…$$ (dòng riêng), viết bằng LaTeX. Chỉ để vẽ ra màn hình / Word,
/// không bao giờ chạy lệnh nào: các lệnh đọc/ghi tệp của TeX bị từ chối ngay cả khi bộ vẽ không hiểu chúng. \$ là dấu đô la thường.
/// </summary>
public static class ExamMath
{
    public const int MaxFormulaLength = 1000, MaxFormulas = 60;

    /// <summary>Một đoạn: chữ thường, công thức trong dòng hoặc công thức dòng riêng.</summary>
    public readonly record struct Segment(string Text, bool IsMath, bool IsDisplay);

    private static readonly string[] Forbidden =
        [@"\input", @"\include", @"\write", @"\openout", @"\openin", @"\read", @"\immediate", @"\csname", @"\catcode", @"\def", @"\newcommand", @"\renewcommand", @"\special"];

    public static bool HasMath(string? text) => text is not null && Split(text).Any(s => s.IsMath);

    /// <summary>Tách chữ / công thức. Dấu $ không đóng thì coi là chữ thường.</summary>
    public static List<Segment> Split(string text)
    {
        var result = new List<Segment>();
        var plain = new System.Text.StringBuilder();
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c == '\\' && i + 1 < text.Length && text[i + 1] == '$') { plain.Append('$'); i += 2; continue; }
            if (c != '$') { plain.Append(c); i++; continue; }
            bool display = i + 1 < text.Length && text[i + 1] == '$';
            string close = display ? "$$" : "$";
            int start = i + close.Length;
            int end = FindClose(text, start, close);
            if (end < 0 || end == start) { plain.Append(text, i, close.Length); i += close.Length; continue; }
            if (plain.Length > 0) { result.Add(new Segment(plain.ToString(), false, false)); plain.Clear(); }
            result.Add(new Segment(text[start..end].Trim(), true, display));
            i = end + close.Length;
        }
        if (plain.Length > 0) result.Add(new Segment(plain.ToString(), false, false));
        return result;
    }

    private static int FindClose(string text, int from, string close)
    {
        for (int j = from; j <= text.Length - close.Length; j++)
        {
            if (text[j] == '\\') { j++; continue; }
            if (string.CompareOrdinal(text, j, close, 0, close.Length) == 0)
            {
                if (close == "$" && j + 1 < text.Length && text[j + 1] == '$') return -1; // "$a$$" lẫn lộn: coi như chữ
                return j;
            }
        }
        return -1;
    }

    /// <summary>Lỗi nếu công thức quá dài, quá nhiều, hoặc dùng lệnh TeX bị cấm; null nếu dùng được.</summary>
    public static string? Check(string? text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains('$')) return null;
        var formulas = Split(text).Where(s => s.IsMath).ToList();
        if (formulas.Count > MaxFormulas) return $"quá nhiều công thức (tối đa {MaxFormulas})";
        foreach (var f in formulas)
        {
            if (f.Text.Length > MaxFormulaLength) return $"công thức dài quá {MaxFormulaLength} ký tự";
            if (Forbidden.FirstOrDefault(cmd => f.Text.Contains(cmd, StringComparison.Ordinal)) is { } bad) return $"công thức dùng lệnh {bad} không được phép";
        }
        return null;
    }

    /// <summary>Chữ thay cho công thức khi không vẽ được (bỏ dấu $).</summary>
    public static string Plain(string text) => string.Concat(Split(text).Select(s => s.Text));
}
