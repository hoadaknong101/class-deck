using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using QLPM.Core.Admin;

namespace QLPM.Core.Classroom;

/// <summary>
/// Dạng câu hỏi: ba dạng theo cấu trúc đề mới (từ 2025) – nhiều lựa chọn, đúng/sai (4 ý a–d), trả lời ngắn – và các dạng thêm:
/// nhiều đáp án đúng, điền khuyết, sắp xếp, nối cột, phân loại.
/// </summary>
public static class ExamQuestionKinds
{
    public const string Choice = "choice";
    public const string TrueFalse = "truefalse";
    public const string ShortAnswer = "short";
    /// <summary>Nhiều lựa chọn, có thể có nhiều đáp án đúng (phải chọn đủ và đúng mới được điểm).</summary>
    public const string Multi = "multi";
    /// <summary>Điền khuyết: chỗ trống viết trong nội dung câu là [[đáp án]] (nhiều đáp án chấp nhận cách nhau bằng ;).</summary>
    public const string Fill = "fill";
    /// <summary>Sắp xếp: <see cref="ExamQuestion.Choices"/> theo đúng thứ tự; máy HS nhận thứ tự xáo trộn.</summary>
    public const string Order = "order";
    /// <summary>Nối cột: Choices là cột trái, Options là cột phải; Correct[i] = chỉ số ở cột phải nối với dòng trái i.</summary>
    public const string Match = "match";
    /// <summary>Phân loại: Choices là các mục, Options là các nhóm; Correct[i] = nhóm của mục i.</summary>
    public const string Group = "group";

    public static readonly IReadOnlyList<string> All = [Choice, TrueFalse, ShortAnswer, Multi, Fill, Order, Match, Group];

    public static bool IsChoiceLike(string kind) => kind is Choice or Multi;
    /// <summary>Dạng có cột phải / nhóm (<see cref="ExamQuestion.Options"/>).</summary>
    public static bool HasOptions(string kind) => kind is Match or Group;

    public static string Label(string kind) => kind switch
    {
        TrueFalse => "Đúng/Sai",
        ShortAnswer => "Trả lời ngắn",
        Multi => "Nhiều đáp án đúng",
        Fill => "Điền khuyết",
        Order => "Sắp xếp thứ tự",
        Match => "Nối cột",
        Group => "Phân loại",
        _ => "Nhiều lựa chọn",
    };

    /// <summary>Viết tắt ở danh sách / thống kê.</summary>
    public static string Short(string kind) => kind switch
    {
        TrueFalse => "Đ/S",
        ShortAnswer => "TLN",
        Multi => "NĐA",
        Fill => "ĐK",
        Order => "SX",
        Match => "NC",
        Group => "PL",
        _ => "TN",
    };
}

/// <summary>Cách chấm câu Đúng/Sai (nhiều ý).</summary>
public static class TrueFalseScoring
{
    /// <summary>Bậc thang theo chương trình GDPT 2018 (câu 4 ý, 1 điểm): đúng 1 ý 0,1; 2 ý 0,25; 3 ý 0,5; 4 ý 1 (nhân theo điểm của câu).</summary>
    public const string Ladder = "ladder";
    /// <summary>Chia đều điểm của câu cho các ý.</summary>
    public const string Even = "even";

    public static string Label(string mode) => mode == Even ? "Chia đều điểm cho từng ý" : "Bậc thang GDPT 2018 (0,1 – 0,25 – 0,5 – 1)";

    /// <summary>Điểm câu Đúng/Sai khi đúng <paramref name="right"/> trên <paramref name="count"/> ý.</summary>
    public static double Score(string mode, int right, int count, double points)
    {
        if (count <= 0 || right <= 0) return 0;
        if (right >= count) return points;
        if (mode == Even || count != 4) return Math.Round(points * right / count, 2);
        double[] ladder = [0, 0.1, 0.25, 0.5, 1];
        return Math.Round(points * ladder[right], 2);
    }
}

/// <summary>Một câu trong đề (có đáp án; chỉ nằm ở máy GV).</summary>
public sealed class ExamQuestion
{
    public string Kind { get; set; } = ExamQuestionKinds.Choice;
    public string Text { get; set; } = "";
    /// <summary>Nhiều lựa chọn: các phương án A, B, C…; Đúng/Sai: các ý a), b), c)…</summary>
    public List<string> Choices { get; set; } = [];
    /// <summary>Nhiều lựa chọn: chỉ số phương án đúng; Đúng/Sai: chỉ số các ý ĐÚNG (ý còn lại là sai).</summary>
    public List<int> Correct { get; set; } = [];
    /// <summary>Trả lời ngắn: đáp án; nhiều đáp án chấp nhận được cách nhau bằng dấu ;</summary>
    public string? Answer { get; set; }
    /// <summary>Lời giải / giải thích (chỉ GV xem, hiện khi công bố bài chữa).</summary>
    public string? Explanation { get; set; }
    /// <summary>Chuyên đề (tùy chọn).</summary>
    public string? Topic { get; set; }
    /// <summary>Mức độ: NB, TH, VD, VDC (tùy chọn).</summary>
    public string? Level { get; set; }
    /// <summary>Ảnh minh họa của câu (PNG/JPEG/GIF/BMP, tối đa 2 MB), lưu trong tệp đề.</summary>
    public byte[]? Image { get; set; }
    public double Points { get; set; } = 0.25;
    /// <summary>Nối cột: các dòng cột phải (có thể nhiều hơn cột trái để gây nhiễu). Phân loại: tên các nhóm.</summary>
    public List<string> Options { get; set; } = [];
    /// <summary>Cho phép đảo thứ tự phương án khi thi (tắt cho câu kiểu "Cả A và B đều đúng").</summary>
    public bool Shuffle { get; set; } = true;

    /// <summary>Điểm mặc định theo cấu trúc đề 2025 (thang 10): nhiều lựa chọn 0,25; Đúng/Sai 1; trả lời ngắn 0,25.</summary>
    public static double DefaultPoints(string kind) => kind switch
    {
        ExamQuestionKinds.TrueFalse => 1,
        ExamQuestionKinds.Fill or ExamQuestionKinds.Order or ExamQuestionKinds.Match or ExamQuestionKinds.Group => 0.5,
        _ => 0.25,
    };
    /// <summary>Phần của đề ("PHẦN I. …"): trộn câu chỉ trong cùng phần.</summary>
    public string? Part { get; set; }

    /// <summary>Mức độ nhận thức (mã lưu trong đề → tên hiện).</summary>
    public static readonly IReadOnlyList<(string Code, string Name)> Levels =
        [("NB", "Nhận biết"), ("TH", "Thông hiểu"), ("VD", "Vận dụng"), ("VDC", "Vận dụng cao")];

    /// <summary>Mã mức độ từ chữ người dùng nhập ("Nhận biết", "nb", "VD cao"…); không nhận ra thì null.</summary>
    public static string? NormalizeLevel(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        string v = s.Trim();
        foreach (var (code, name) in Levels)
            if (string.Equals(v, code, StringComparison.OrdinalIgnoreCase) || string.Equals(v, name, StringComparison.CurrentCultureIgnoreCase)) return code;
        string k = new string(v.Where(char.IsLetter).ToArray()).ToUpperInvariant();
        return k switch
        {
            "NB" or "NHẬNBIẾT" or "NHANBIET" or "BIẾT" => "NB",
            "TH" or "THÔNGHIỂU" or "THONGHIEU" or "HIỂU" => "TH",
            "VD" or "VẬNDỤNG" or "VANDUNG" => "VD",
            "VDC" or "VẬNDỤNGCAO" or "VANDUNGCAO" or "VDCAO" => "VDC",
            _ => v.Length <= 10 ? v : null,
        };
    }

    public ExamQuestion Clone()
    {
        var q = (ExamQuestion)MemberwiseClone();
        q.Choices = [.. Choices];
        q.Correct = [.. Correct];
        q.Options = [.. Options];
        return q;
    }
}

/// <summary>Một đề trong thư viện: lưu thành tệp .qlpmexam (JSON) trong thư mục Đề thi.</summary>
public sealed class ExamPaper
{
    public const int CurrentVersion = 1, MaxQuestions = 200, MaxChoices = 8;
    public const string FileExtension = ".qlpmexam";

    public int Version { get; set; } = CurrentVersion;
    public string Id { get; set; } = ClassBook.NewId();
    public string Title { get; set; } = "";
    public string Subject { get; set; } = "";
    /// <summary>Khối / lớp: "8", "10A1"…</summary>
    public string Grade { get; set; } = "";
    public int DurationMinutes { get; set; } = 45;
    public string? Note { get; set; }
    /// <summary>Cách chấm câu Đúng/Sai: <see cref="TrueFalseScoring"/>.</summary>
    public string TrueFalseScoring { get; set; } = Classroom.TrueFalseScoring.Ladder;
    public List<ExamQuestion> Questions { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Tệp đang lưu (không ghi vào JSON).</summary>
    [JsonIgnore] public string? FilePath { get; set; }

    public double MaxScore => Math.Round(Questions.Sum(q => q.Points), 2);

    /// <summary>"Tổng: 5 câu (2 TN • 1 Đ/S • 2 TLN) · 2 điểm → quy về thang 10".</summary>
    public static string Summary(IReadOnlyList<ExamQuestion> questions)
    {
        var kinds = ExamQuestionKinds.All
            .Select(k => (questions.Count(q => q.Kind == k), ExamQuestionKinds.Short(k))).Where(x => x.Item1 > 0).Select(x => $"{x.Item1} {x.Item2}");
        double max = Math.Round(questions.Sum(q => q.Points), 2);
        string scale = max <= 0 ? "" : Math.Abs(max - 10) < 0.001 ? " · đúng thang 10" : $" · gốc {ExamText.FormatPoints(max)} đ → quy về thang 10 (× {ExamText.FormatPoints(Math.Round(10 / max, 3))})";
        return $"Tổng: {questions.Count} câu" + (questions.Count > 0 ? $" ({string.Join(" • ", kinds)})" : "") + scale;
    }

    /// <summary>Điểm quy về thang 10 (làm tròn 2 chữ số).</summary>
    public static double ToScale10(double score, double max) => max <= 0 ? 0 : Math.Round(score * 10 / max, 2);
    public int Count(string kind) => Questions.Count(q => q.Kind == kind);

    public List<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(Title) || Title.Length > 150) errors.Add("Tên đề trống hoặc dài quá 150 ký tự.");
        if (Subject.Length > 60) errors.Add("Tên môn dài quá 60 ký tự.");
        if (Grade.Length > 20) errors.Add("Khối/lớp dài quá 20 ký tự.");
        if (DurationMinutes is < 1 or > 300) errors.Add("Thời lượng phải từ 1 đến 300 phút.");
        if (Questions.Count == 0) errors.Add("Đề chưa có câu hỏi nào.");
        if (Questions.Count > MaxQuestions) errors.Add($"Một đề tối đa {MaxQuestions} câu.");
        for (int i = 0; i < Questions.Count; i++)
            if (ExamText.CheckQuestion(Questions[i]) is { } e) errors.Add($"Câu {i + 1}: {e}");
        return errors;
    }

    public ExamPaper Clone()
    {
        var p = (ExamPaper)MemberwiseClone();
        p.Questions = Questions.Select(q => q.Clone()).ToList();
        return p;
    }

    public static ExamPaper? FromJson(string json)
    {
        try
        {
            var p = JsonSerializer.Deserialize<ExamPaper>(json, RoomFiles.Json);
            if (p is null || p.Version > CurrentVersion) return null;
            p.Questions ??= [];
            return p;
        }
        catch (JsonException) { return null; }
    }

    public string ToJson() => JsonSerializer.Serialize(this, RoomFiles.Json);
}

/// <summary>
/// Thư viện đề: mỗi đề một tệp .qlpmexam trong thư mục Đề thi (mở được bằng Explorer, chép sang máy khác được).
/// Xóa đề = chuyển vào thư mục con "Đã xóa" (lấy lại được bằng cách chép ra).
/// </summary>
public sealed class ExamLibrary
{
    public const string TrashFolder = "Đã xóa";
    private readonly TimeProvider _time;

    public ExamLibrary(string folder, TimeProvider? time = null)
    {
        Folder = folder;
        _time = time ?? TimeProvider.System;
    }

    public static string DefaultFolder => Path.Combine(QlpmPaths.ClassFilesDir, "Đề thi");

    public string Folder { get; }

    /// <summary>Đọc lại mọi đề trong thư mục (bỏ tệp hỏng), mới sửa trước.</summary>
    public List<ExamPaper> LoadAll(List<string>? skipped = null)
    {
        var result = new List<ExamPaper>();
        if (!Directory.Exists(Folder)) return result;
        foreach (var file in Directory.EnumerateFiles(Folder, "*" + ExamPaper.FileExtension))
        {
            ExamPaper? p = null;
            try { p = ExamPaper.FromJson(File.ReadAllText(file)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            if (p is null) { skipped?.Add(Path.GetFileName(file)); continue; }
            p.FilePath = file;
            result.Add(p);
        }
        return result.OrderByDescending(p => p.UpdatedAt).ThenBy(p => p.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Lưu đề (tạo mới hoặc ghi đè tệp đang có). Đổi tên đề thì đổi cả tên tệp. Trả lỗi hoặc null.</summary>
    public string? Save(ExamPaper paper)
    {
        var errors = paper.Validate();
        if (errors.Count > 0) return string.Join("\n", errors.Take(8));
        Directory.CreateDirectory(Folder);
        var now = _time.GetUtcNow();
        if (paper.CreatedAt == default) paper.CreatedAt = now;
        paper.UpdatedAt = now;
        paper.Title = paper.Title.Trim();
        string? old = paper.FilePath;
        string wanted = SafeFileName(paper.Title);
        string path = old is not null && string.Equals(Path.GetFileNameWithoutExtension(old), wanted, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Path.GetDirectoryName(old), Folder, StringComparison.OrdinalIgnoreCase) ? old : UniquePath(wanted);
        File.WriteAllText(path + ".tmp", paper.ToJson(), new UTF8Encoding(false));
        File.Move(path + ".tmp", path, overwrite: true);
        if (old is not null && !string.Equals(old, path, StringComparison.OrdinalIgnoreCase) && File.Exists(old)
            && string.Equals(Path.GetDirectoryName(old), Folder, StringComparison.OrdinalIgnoreCase))
            File.Delete(old);
        paper.FilePath = path;
        return null;
    }

    /// <summary>Bản sao với Id mới, tên "… (bản sao)".</summary>
    public ExamPaper Duplicate(ExamPaper paper)
    {
        var copy = paper.Clone();
        copy.Id = ClassBook.NewId();
        copy.FilePath = null;
        copy.CreatedAt = default;
        string title = paper.Title.Length > 135 ? paper.Title[..135] : paper.Title;
        copy.Title = title + " (bản sao)";
        for (int n = 2; LoadAll().Any(p => string.Equals(p.Title, copy.Title, StringComparison.CurrentCultureIgnoreCase)); n++)
            copy.Title = $"{title} (bản sao {n})";
        return copy;
    }

    /// <summary>Chuyển tệp đề vào thư mục "Đã xóa".</summary>
    public void Delete(ExamPaper paper)
    {
        if (paper.FilePath is not { } path || !File.Exists(path)) return;
        string trash = Path.Combine(Folder, TrashFolder);
        Directory.CreateDirectory(trash);
        string target = Path.Combine(trash, Path.GetFileName(path));
        if (File.Exists(target))
            target = Path.Combine(trash, $"{Path.GetFileNameWithoutExtension(path)} {_time.GetLocalNow():yyyyMMdd-HHmmss}{ExamPaper.FileExtension}");
        File.Move(path, target);
        try { File.SetLastWriteTime(target, _time.GetLocalNow().DateTime); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Đề trong thùng rác (thư mục "Đã xóa"), mới xóa trước. Đề hỏng được bỏ qua.</summary>
    public List<(ExamPaper Paper, DateTime DeletedAt)> LoadTrash()
    {
        string trash = Path.Combine(Folder, TrashFolder);
        var result = new List<(ExamPaper, DateTime)>();
        if (!Directory.Exists(trash)) return result;
        foreach (var file in Directory.EnumerateFiles(trash, "*" + ExamPaper.FileExtension))
        {
            ExamPaper? p = null;
            try { p = ExamPaper.FromJson(File.ReadAllText(file)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            if (p is null) continue;
            p.FilePath = file;
            DateTime at;
            try { at = File.GetLastWriteTime(file) > File.GetCreationTime(file) ? File.GetLastWriteTime(file) : File.GetCreationTime(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { at = default; }
            result.Add((p, at));
        }
        return result.OrderByDescending(x => x.Item2).Select(x => (x.Item1, x.Item2)).ToList();
    }

    /// <summary>Lấy đề từ thùng rác về thư viện (trùng tên tệp thì thêm số).</summary>
    public void Restore(ExamPaper trashed)
    {
        if (trashed.FilePath is not { } path || !File.Exists(path) || !IsInTrash(path)) return;
        Directory.CreateDirectory(Folder);
        string target = UniquePath(SafeFileName(trashed.Title));
        File.Move(path, target);
        trashed.FilePath = target;
    }

    /// <summary>Xóa hẳn một đề trong thùng rác (không lấy lại được).</summary>
    public void Purge(ExamPaper trashed)
    {
        if (trashed.FilePath is { } path && File.Exists(path) && IsInTrash(path)) File.Delete(path);
    }

    private bool IsInTrash(string path) =>
        string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetFullPath(Path.Combine(Folder, TrashFolder)), StringComparison.OrdinalIgnoreCase);

    /// <summary>Đọc gói đề (.qlpmexam) từ nơi khác; trả đề (chưa lưu, Id mới) hoặc lỗi.</summary>
    public static (ExamPaper? Paper, string? Error) ReadPackage(string path)
    {
        string json;
        try { json = File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (null, "Không đọc được file: " + ex.Message); }
        var p = ExamPaper.FromJson(json);
        if (p is null) return (null, "File không phải gói đề QLPM, hoặc do bản QLPM mới hơn tạo.");
        p.Id = ClassBook.NewId();
        p.FilePath = null;
        return (p, null);
    }

    private string UniquePath(string name)
    {
        string path = Path.Combine(Folder, name + ExamPaper.FileExtension);
        for (int n = 2; File.Exists(path); n++) path = Path.Combine(Folder, $"{name} ({n}){ExamPaper.FileExtension}");
        return path;
    }

    /// <summary>Tên tệp an toàn từ tên đề (giữ dấu tiếng Việt, bỏ ký tự cấm, tối đa 80 ký tự).</summary>
    public static string SafeFileName(string title)
    {
        var invalid = Path.GetInvalidFileNameChars();
        string s = new(title.Select(c => invalid.Contains(c) ? ' ' : c).ToArray());
        s = string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim('.', ' ');
        if (s.Length > 80) s = s[..80].TrimEnd('.', ' ');
        return s.Length == 0 ? "de-thi" : s;
    }

    /// <summary>
    /// Chuyển đề sang bài thi chạy trên máy HS: giữ nguyên ba dạng câu (nhiều lựa chọn, Đúng/Sai chấm theo cách của đề, trả lời ngắn),
    /// ảnh (thu nhỏ bằng <paramref name="shrinkImage"/> cho vừa một lệnh), phần, công thức.
    /// <paramref name="legacy"/>: cho máy bản cũ: tách mỗi ý Đúng/Sai thành một câu hai lựa chọn, bỏ câu trả lời ngắn và ảnh.
    /// </summary>
    public static (List<QuizKeyQuestion> Key, List<string> Warnings) ToQuiz(ExamPaper paper, Func<byte[], int, byte[]?>? shrinkImage = null, bool legacy = false)
    {
        var key = new List<QuizKeyQuestion>();
        var warnings = new List<string>();
        int n = 0, skipped = 0, skippedNew = 0, droppedImages = 0;
        var rng = new Random();
        int images = legacy ? 0 : paper.Questions.Count(q => q.Image is not null);
        // ảnh: chia đều ngân sách của lệnh (base64 dài hơn ảnh gốc 4/3)
        int budget = images == 0 ? 0 : Math.Min(QuizKinds.MaxImageChars, QuizKinds.MaxTotalImageChars / images) * 3 / 4 - 64;
        foreach (var q in paper.Questions)
        {
            n++;
            string? image = null;
            if (!legacy && q.Image is { } raw)
            {
                byte[]? fit = raw.Length <= budget ? raw : shrinkImage?.Invoke(raw, budget);
                if (fit is not null && fit.Length <= budget) image = Convert.ToBase64String(fit);
                else droppedImages++;
            }
            string? part = q.Part is { Length: > 200 } p ? p[..200] : q.Part;
            int before = key.Count;
            switch (q.Kind)
            {
                case ExamQuestionKinds.TrueFalse when legacy:
                    double each = q.Choices.Count == 0 ? 0 : Math.Round(q.Points / q.Choices.Count, 2);
                    for (int i = 0; i < q.Choices.Count; i++)
                    {
                        string text = $"{q.Text}\nÝ {(char)('a' + i)}: {q.Choices[i]}";
                        if (text.Length > 2000) text = text[^2000..];
                        key.Add(new QuizKeyQuestion(new QuizQuestion($"q{n}{(char)('a' + i)}", text, ["Đúng", "Sai"], false, each),
                            [q.Correct.Contains(i) ? 0 : 1]));
                    }
                    break;
                case ExamQuestionKinds.TrueFalse:
                    key.Add(new QuizKeyQuestion(new QuizQuestion($"q{n}", q.Text, [.. q.Choices], false, q.Points, QuizKinds.TrueFalse, image, part),
                        [.. q.Correct], null, paper.TrueFalseScoring));
                    break;
                case ExamQuestionKinds.ShortAnswer when legacy:
                    skipped++;
                    break;
                case ExamQuestionKinds.ShortAnswer:
                    key.Add(new QuizKeyQuestion(new QuizQuestion($"q{n}", q.Text, [], false, q.Points, QuizKinds.Short, image, part), [], q.Answer));
                    break;
                case ExamQuestionKinds.Fill or ExamQuestionKinds.Order or ExamQuestionKinds.Match or ExamQuestionKinds.Group when legacy:
                    skippedNew++;
                    break;
                case ExamQuestionKinds.Fill:
                {
                    var blanks = ExamText.Blanks(q.Text);
                    string text = ExamText.BlankPattern().Replace(q.Text, QuizKinds.BlankToken);
                    key.Add(new QuizKeyQuestion(new QuizQuestion($"q{n}", text, [], false, q.Points, QuizKinds.Fill, image, part), [], string.Join("\n", blanks)));
                    break;
                }
                case ExamQuestionKinds.Order:
                {
                    // máy HS nhận các mục đã xáo (không trùng thứ tự đúng); đáp án = vị trí trong danh sách gửi đi theo thứ tự đúng
                    var perm = Shuffled(q.Choices.Count, rng);
                    key.Add(new QuizKeyQuestion(new QuizQuestion($"q{n}", q.Text, perm.Select(i => q.Choices[i]).ToList(), false, q.Points, QuizKinds.Order, image, part),
                        Enumerable.Range(0, q.Choices.Count).Select(j => perm.IndexOf(j)).ToList()));
                    break;
                }
                case ExamQuestionKinds.Match:
                {
                    var perm = Shuffled(q.Options.Count, rng);
                    key.Add(new QuizKeyQuestion(new QuizQuestion($"q{n}", q.Text, [.. q.Choices], false, q.Points, QuizKinds.Match, image, part,
                        perm.Select(i => q.Options[i]).ToList()), q.Correct.Select(c => perm.IndexOf(c)).ToList()));
                    break;
                }
                case ExamQuestionKinds.Group:
                    key.Add(new QuizKeyQuestion(new QuizQuestion($"q{n}", q.Text, [.. q.Choices], false, q.Points, QuizKinds.Group, image, part, [.. q.Options]),
                        [.. q.Correct]));
                    break;
                default:
                    key.Add(new QuizKeyQuestion(new QuizQuestion($"q{n}", q.Text, [.. q.Choices], q.Kind == ExamQuestionKinds.Multi || q.Correct.Count > 1, q.Points,
                        legacy ? null : QuizKinds.Choice, image, legacy ? null : part), [.. q.Correct]));
                    break;
            }
            if (!string.IsNullOrWhiteSpace(q.Explanation))
                for (int i = before; i < key.Count; i++) key[i] = key[i] with { Explanation = q.Explanation };
        }
        if (legacy && paper.Count(ExamQuestionKinds.TrueFalse) > 0)
            warnings.Add("Câu Đúng/Sai được tách thành từng ý (chọn Đúng hoặc Sai), điểm của câu chia đều cho các ý.");
        if (skipped > 0)
            warnings.Add($"{skipped} câu trả lời ngắn không thi được trên máy bản cũ nên đã bỏ.");
        if (skippedNew > 0)
            warnings.Add($"{skippedNew} câu điền khuyết / sắp xếp / nối cột / phân loại không thi được trên máy bản cũ nên đã bỏ.");
        if (droppedImages > 0)
            warnings.Add($"{droppedImages} ảnh quá lớn, không thu nhỏ vừa lệnh gửi đề nên máy học sinh sẽ không thấy ảnh đó.");
        return (key, warnings);
    }

    /// <summary>Hoán vị ngẫu nhiên 0..n-1, khác thứ tự ban đầu khi n ≥ 2.</summary>
    private static List<int> Shuffled(int n, Random rng)
    {
        var perm = Enumerable.Range(0, n).ToList();
        if (n < 2) return perm;
        do perm = perm.OrderBy(_ => rng.Next()).ToList();
        while (perm.Select((v, i) => v == i).All(x => x));
        return perm;
    }
}

/// <summary>
/// Thứ tự in trên đề giấy của câu sắp xếp và nối cột. GV soạn đúng thứ tự / đúng cặp, in nguyên thì đề lộ luôn đáp án (1a 2b 3c). Cố định theo
/// số câu để đề in, bản xem trước và bảng đáp án khớp nhau.
/// </summary>
public static class ExamPrint
{
    /// <summary>Câu sắp xếp: vị trí in → chỉ số mục.</summary>
    public static List<int> Items(ExamQuestion q, int number) => Order(q.Choices.Count, number, order => order.Select((v, i) => v == i).All(same => same));

    /// <summary>Câu nối cột: vị trí in ở cột phải → chỉ số dòng cột phải.</summary>
    public static List<int> Options(ExamQuestion q, int number) =>
        Order(q.Options.Count, number, order => q.Correct.Select((c, i) => order.IndexOf(c) == i).All(same => same));

    private static List<int> Order(int count, int number, Func<List<int>, bool> leaks)
    {
        var rng = new Random(number * 7919 + count);
        var order = Enumerable.Range(0, count).OrderBy(_ => rng.Next()).ToList();
        if (leaks(order)) order.Reverse();
        return order;
    }
}

/// <summary>
/// Soạn đề bằng văn bản (dán từ Word được), mở rộng định dạng của trang Thi cho ba dạng câu:
/// <code>
/// PHẦN I. Trắc nghiệm nhiều lựa chọn
/// Câu 1: Thủ đô của Việt Nam là? (0,25 điểm)
/// A. Huế   *B. Hà Nội   C. Đà Nẵng   D. Cần Thơ
///
/// PHẦN II. Đúng/Sai
/// Câu 2: Về mạng máy tính:
/// *a) Internet là mạng toàn cầu.
/// b) Wi-Fi luôn cần dây cáp.
///
/// PHẦN III. Trả lời ngắn
/// Câu 3: 2 + 3 = ?
/// Trả lời: 5
/// </code>
/// * trước phương án đúng (nhiều * = chọn nhiều đáp án) hoặc trước ý ĐÚNG; ý a), b)… (chữ thường + ngoặc) là câu Đúng/Sai.
/// "Trả lời:" (hoặc "Đáp án:") sau câu không có phương án là câu trả lời ngắn (nhiều đáp án chấp nhận cách nhau bằng ;). "Lời giải:" ghi lời giải.
/// </summary>
public static partial class ExamText
{
    [GeneratedRegex(@"^\s*(\*)?\s*([A-H])\s*[\.\)]\s*(.*)$")]
    private static partial Regex ChoiceLine();
    [GeneratedRegex(@"^\s*(\*)?\s*([a-h])\s*\)\s*(.*)$")]
    private static partial Regex StatementLine();
    [GeneratedRegex(@"^\s*(\*)?\s*([a-h])\s*\.\s*(.*)$")]
    private static partial Regex LowerChoiceLine();
    /// <summary>Phương án tiếp theo trên cùng dòng ("A. x    B. y"): cách ít nhất 2 khoảng trắng hoặc Tab.</summary>
    [GeneratedRegex(@"(?:\t|\s{2,})(\*?)\s*([A-Ha-h])\s*([\.\)])\s+")]
    private static partial Regex InlineChoice();
    [GeneratedRegex(@"^\s*(?:Câu|Cau|Question|Q)\s*(\d+)\s*(?:\([^)]*\))?\s*[:\.\)]?\s*(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex QuestionLine();
    [GeneratedRegex(@"^\s*(\d{1,3})\s*[\.\)]\s+(.*)$")]
    private static partial Regex NumberedLine();
    [GeneratedRegex(@"^\s*(?:PHẦN|Phần|PHAN|Phan|PART|Part)\s+([IVX]+|\d+)\b", RegexOptions.None)]
    private static partial Regex PartLine();
    [GeneratedRegex(@"^\s*(?:Đáp án|Dap an|Đáp số|Trả lời|Tra loi|Answer)\s*[:：]\s*(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex AnswerLine();
    [GeneratedRegex(@"^\s*(?:Lời giải|Loi giai|Giải thích|Hướng dẫn giải|HD)\s*[:：]\s*(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex ExplanationLine();


    /// <summary>Chỗ trống của câu điền khuyết: [[đáp án]].</summary>
    [GeneratedRegex(@"\[\[(.*?)\]\]")]
    public static partial Regex BlankPattern();
    /// <summary>"Dạng: sắp xếp | nối cột | phân loại | nhiều đáp án".</summary>
    [GeneratedRegex(@"^\s*(?:Dạng|Dang|Loại câu)\s*[:：]\s*(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex KindLine();
    /// <summary>Phân loại: "Nhóm: Động vật | Thực vật".</summary>
    [GeneratedRegex(@"^\s*(?:Nhóm|Nhom|Các nhóm)\s*[:：]\s*(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex GroupsLine();
    /// <summary>Mục của câu sắp xếp / nối cột / phân loại: "- nội dung".</summary>
    [GeneratedRegex(@"^\s*[-•–]\s+(.*)$")]
    private static partial Regex ItemLine();

    public const int MaxBlanks = 10, MaxGroupItems = 12, MaxGroups = 6;

    /// <summary>Đáp án các chỗ trống [[…]] trong nội dung câu điền khuyết.</summary>
    public static List<string> Blanks(string? text) =>
        text is null ? [] : BlankPattern().Matches(text).Select(m => m.Groups[1].Value.Trim()).ToList();

    /// <summary>
    /// Các mục của câu sắp xếp (theo đúng thứ tự), nối cột ("trái = phải"; "= phải" là dòng gây nhiễu ở cột phải)
    /// hoặc phân loại ("mục = nhóm", <paramref name="groups"/> là các nhóm khai báo trước). Dùng chung cho văn bản, Word, Excel.
    /// </summary>
    public static void ApplyItems(ExamQuestion q, IReadOnlyList<string> items, IReadOnlyList<string>? groups = null)
    {
        if (q.Kind == ExamQuestionKinds.Order)
        {
            q.Choices = items.Select(i => i.Trim()).Where(i => i.Length > 0).ToList();
            q.Options = [];
            q.Correct = [];
            return;
        }
        bool match = q.Kind == ExamQuestionKinds.Match;
        var lefts = new List<string>();
        var rights = new List<string>(groups ?? []);
        var map = new List<int>();
        foreach (var it in items)
        {
            int eq = match ? it.IndexOf('=') : it.LastIndexOf('=');
            string left = eq < 0 ? it.Trim() : it[..eq].Trim(), right = eq < 0 ? "" : it[(eq + 1)..].Trim();
            int ri = right.Length == 0 ? -1 : rights.FindIndex(r => string.Equals(r, right, StringComparison.CurrentCultureIgnoreCase));
            if (right.Length > 0 && ri < 0) { rights.Add(right); ri = rights.Count - 1; }
            if (left.Length == 0) continue;
            lefts.Add(left);
            map.Add(ri);
        }
        q.Choices = lefts;
        q.Options = rights;
        q.Correct = map.All(i => i >= 0) ? map : [];
    }

    /// <summary>Đọc chữ sau "Dạng:" thành mã dạng câu (null nếu không nhận ra).</summary>
    public static string? KindFromText(string s)
    {
        string k = new string(s.Where(char.IsLetter).ToArray()).ToLowerInvariant();
        return k switch
        {
            _ when k.StartsWith("sắpxếp") || k.StartsWith("sapxep") || k.StartsWith("thứtự") || k == "order" => ExamQuestionKinds.Order,
            _ when k.StartsWith("nối") || k.StartsWith("noi") || k == "match" || k.StartsWith("ghép") => ExamQuestionKinds.Match,
            _ when k.StartsWith("phânloại") || k.StartsWith("phanloai") || k.StartsWith("phânnhóm") || k == "group" => ExamQuestionKinds.Group,
            _ when k.StartsWith("nhiềuđápán") || k.StartsWith("nhieudapan") || k == "multi" => ExamQuestionKinds.Multi,
            _ when k.StartsWith("điềnkhuyết") || k.StartsWith("dienkhuyet") || k == "fill" => ExamQuestionKinds.Fill,
            _ when k.StartsWith("đúngsai") || k.StartsWith("dungsai") => ExamQuestionKinds.TrueFalse,
            _ when k.StartsWith("trảlờingắn") || k.StartsWith("traloingan") => ExamQuestionKinds.ShortAnswer,
            _ when k.StartsWith("nhiềulựachọn") || k.StartsWith("trắcnghiệm") => ExamQuestionKinds.Choice,
            _ => null,
        };
    }

    [GeneratedRegex(@"\(\s*(\d+(?:[\.,]\d+)?)\s*(?:điểm|diem|đ|pts?|points?)\s*\)", RegexOptions.IgnoreCase)]
    private static partial Regex PointsTag();

    /// <param name="Lines">Dòng bắt đầu (đếm từ 1) của từng câu trong <paramref name="Questions"/>.</param>
    public sealed record ParseResult(List<ExamQuestion> Questions, List<string> Errors, List<int> Lines);

    /// <summary>Kiểm tra một câu; trả lỗi (tiếng Việt) hoặc null.</summary>
    public static string? CheckQuestion(ExamQuestion q, bool requireAnswer = true)
    {
        if (string.IsNullOrWhiteSpace(q.Text)) return "thiếu nội dung câu hỏi.";
        if (q.Text.Length > 2000) return "câu hỏi dài quá 2000 ký tự.";
        if (q.Points is < 0 or > 100 || double.IsNaN(q.Points)) return "điểm phải từ 0 đến 100.";
        switch (q.Kind)
        {
            case ExamQuestionKinds.Choice:
                if (q.Choices.Count < 2) return "cần ít nhất 2 phương án (A., B., …).";
                if (q.Choices.Count > ExamPaper.MaxChoices) return $"tối đa {ExamPaper.MaxChoices} phương án.";
                if (q.Choices.Any(c => string.IsNullOrWhiteSpace(c) || c.Length > 500)) return "có phương án trống hoặc dài quá 500 ký tự.";
                if (requireAnswer && q.Correct.Count == 0) return "chưa đánh dấu đáp án đúng (thêm * trước phương án).";
                if (q.Correct.Any(i => i < 0 || i >= q.Choices.Count)) return "đáp án không khớp phương án nào.";
                return CheckExtras(q);
            case ExamQuestionKinds.TrueFalse:
                if (q.Choices.Count is < 2 or > ExamPaper.MaxChoices) return "câu Đúng/Sai cần từ 2 đến 8 ý a), b), …";
                if (q.Choices.Any(c => string.IsNullOrWhiteSpace(c) || c.Length > 500)) return "có ý trống hoặc dài quá 500 ký tự.";
                if (q.Correct.Any(i => i < 0 || i >= q.Choices.Count)) return "đáp án không khớp ý nào.";
                return CheckExtras(q);
            case ExamQuestionKinds.ShortAnswer:
                if (requireAnswer && string.IsNullOrWhiteSpace(q.Answer)) return "câu trả lời ngắn chưa có \"Trả lời: …\".";
                if ((q.Answer?.Length ?? 0) > 200) return "đáp án dài quá 200 ký tự.";
                return CheckExtras(q);
            case ExamQuestionKinds.Multi:
                if (q.Choices.Count < 2) return "cần ít nhất 2 phương án (A., B., …).";
                if (q.Choices.Count > ExamPaper.MaxChoices) return $"tối đa {ExamPaper.MaxChoices} phương án.";
                if (q.Choices.Any(c => string.IsNullOrWhiteSpace(c) || c.Length > 500)) return "có phương án trống hoặc dài quá 500 ký tự.";
                if (requireAnswer && q.Correct.Count == 0) return "chưa đánh dấu các đáp án đúng.";
                if (q.Correct.Any(i => i < 0 || i >= q.Choices.Count)) return "đáp án không khớp phương án nào.";
                return CheckExtras(q);
            case ExamQuestionKinds.Fill:
            {
                var blanks = Blanks(q.Text);
                if (blanks.Count == 0) return "câu điền khuyết cần ít nhất một chỗ trống viết là [[đáp án]].";
                if (blanks.Count > MaxBlanks) return $"tối đa {MaxBlanks} chỗ trống.";
                if (blanks.Any(b => b.Length == 0 || b.Length > 200 || b.Contains('\n'))) return "chỗ trống [[…]] chưa ghi đáp án hoặc đáp án dài quá 200 ký tự.";
                return CheckExtras(q);
            }
            case ExamQuestionKinds.Order:
                if (q.Choices.Count is < 2 or > ExamPaper.MaxChoices) return $"câu sắp xếp cần từ 2 đến {ExamPaper.MaxChoices} mục.";
                if (q.Choices.Any(c => string.IsNullOrWhiteSpace(c) || c.Length > 500)) return "có mục trống hoặc dài quá 500 ký tự.";
                if (q.Choices.Distinct(StringComparer.CurrentCultureIgnoreCase).Count() != q.Choices.Count) return "các mục sắp xếp không được trùng nhau.";
                return CheckExtras(q);
            case ExamQuestionKinds.Match:
            case ExamQuestionKinds.Group:
            {
                bool match = q.Kind == ExamQuestionKinds.Match;
                int maxItems = match ? ExamPaper.MaxChoices : MaxGroupItems, maxOptions = match ? ExamPaper.MaxChoices : MaxGroups;
                if (q.Choices.Count < 2 || q.Choices.Count > maxItems) return match ? $"câu nối cột cần từ 2 đến {maxItems} dòng ở cột trái." : $"câu phân loại cần từ 2 đến {maxItems} mục.";
                if (q.Options.Count < 2 || q.Options.Count > maxOptions) return match ? $"cột phải cần từ 2 đến {maxOptions} dòng." : $"cần từ 2 đến {maxOptions} nhóm.";
                if (q.Choices.Concat(q.Options).Any(c => string.IsNullOrWhiteSpace(c) || c.Length > 500)) return "có dòng trống hoặc dài quá 500 ký tự.";
                if (requireAnswer && q.Correct.Count != q.Choices.Count) return match ? "chưa nối đủ các dòng." : "chưa xếp nhóm cho đủ các mục.";
                if (q.Correct.Any(i => i < 0 || i >= q.Options.Count)) return "đáp án không khớp cột phải / nhóm nào.";
                return CheckExtras(q);
            }
            default:
                return "dạng câu không hỗ trợ.";
        }
    }

    public const int MaxImageBytes = 2 * 1024 * 1024;

    private static string? CheckExtras(ExamQuestion q)
    {
        if ((ExamMath.Check(q.Text) ?? q.Choices.Concat(q.Options).Select(ExamMath.Check).FirstOrDefault(e => e is not null) ?? ExamMath.Check(q.Explanation)) is { } math) return math + ".";
        if ((q.Explanation?.Length ?? 0) > 4000) return "lời giải dài quá 4000 ký tự.";
        if ((q.Topic?.Length ?? 0) > 100 || (q.Level?.Length ?? 0) > 10) return "chuyên đề hoặc mức độ quá dài.";
        if (q.Image is { } img && (img.Length > MaxImageBytes || !IsImage(img))) return "ảnh không phải PNG/JPEG/GIF/BMP hoặc lớn hơn 2 MB.";
        return null;
    }

    /// <summary>Nhận dạng ảnh theo vài byte đầu.</summary>
    public static bool IsImage(byte[] b) =>
        b.Length > 8 && ((b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) || (b[0] == 0xFF && b[1] == 0xD8)
                         || (b[0] == 'G' && b[1] == 'I' && b[2] == 'F') || (b[0] == 'B' && b[1] == 'M'));

    /// <summary>Đúng/Sai dạng chữ: "ĐSĐS", "Đ-S-Đ-S", "D S D S", "TFTF" → chỉ số các ý đúng; sai dạng thì null.</summary>
    public static List<int>? ParseTrueFalseKey(string s, int count)
    {
        var marks = new List<bool>();
        foreach (char ch in s.ToUpperInvariant())
        {
            if (ch is 'Đ' or 'D' or 'T') marks.Add(true);
            else if (ch is 'S' or 'F') marks.Add(false);
            else if (!(char.IsWhiteSpace(ch) || ch is '-' or ',' or ';' or '/' or '|' or '.')) return null;
        }
        if (marks.Count != count) return null;
        return marks.Select((m, i) => (m, i)).Where(x => x.m).Select(x => x.i).ToList();
    }

    /// <summary>Đáp án nhiều lựa chọn: "B", "A,C", "AC" → chỉ số; sai dạng thì null.</summary>
    public static List<int>? ParseChoiceKey(string s, int count)
    {
        var idx = new List<int>();
        foreach (char ch in s.ToUpperInvariant())
        {
            if (ch is >= 'A' and <= 'H') { int i = ch - 'A'; if (i >= count) return null; if (!idx.Contains(i)) idx.Add(i); }
            else if (!(char.IsWhiteSpace(ch) || ch is ',' or ';' or '-' or '/' or '.')) return null;
        }
        return idx.Count == 0 ? null : idx.Order().ToList();
    }

    [GeneratedRegex(@"(?:Câu|Cau|C)?\s*(\d{1,3})\s*[\.\):\-–]?\s*([^\s,;]+)", RegexOptions.IgnoreCase)]
    private static partial Regex NumberedAnswer();

    /// <summary>
    /// Dán chuỗi đáp án cho nhiều câu: "1B 2C 3ĐSĐS 4.2048", "Câu 1: B; Câu 2: C", hoặc không đánh số "B C ĐSĐS 2048"
    /// (lần lượt theo câu), hoặc liền "BCADB" (lần lượt các câu nhiều lựa chọn). Trả số câu đã đặt và lỗi.
    /// </summary>
    public static (int Applied, List<string> Errors) ApplyAnswerString(IReadOnlyList<ExamQuestion> questions, string text)
    {
        var errors = new List<string>();
        int applied = 0;
        text = text.Trim();
        if (text.Length == 0) return (0, ["Chưa nhập chuỗi đáp án."]);
        if (text.Length > 5000) return (0, ["Chuỗi đáp án dài quá 5000 ký tự."]);

        bool Apply(int index, string value)
        {
            if (index < 0 || index >= questions.Count) { errors.Add($"Câu {index + 1}: đề không có câu này."); return false; }
            var q = questions[index];
            switch (q.Kind)
            {
                case ExamQuestionKinds.TrueFalse:
                    if (ParseTrueFalseKey(value, q.Choices.Count) is not { } tf) { errors.Add($"Câu {index + 1}: \"{value}\" phải là {q.Choices.Count} chữ Đ/S."); return false; }
                    q.Correct = tf;
                    break;
                case ExamQuestionKinds.ShortAnswer:
                    if (value.Length > 200) { errors.Add($"Câu {index + 1}: đáp án dài quá 200 ký tự."); return false; }
                    q.Answer = value;
                    break;
                case ExamQuestionKinds.Fill or ExamQuestionKinds.Order or ExamQuestionKinds.Match or ExamQuestionKinds.Group:
                    errors.Add($"Câu {index + 1}: đáp án câu {ExamQuestionKinds.Label(q.Kind).ToLowerInvariant()} nằm ngay trong câu, sửa trong biểu mẫu.");
                    return false;
                default:
                    if (ParseChoiceKey(value, q.Choices.Count) is not { } ch) { errors.Add($"Câu {index + 1}: \"{value}\" không phải phương án A–{(char)('A' + Math.Max(0, q.Choices.Count - 1))}."); return false; }
                    q.Correct = ch;
                    break;
            }
            applied++;
            return true;
        }

        // liền một khối chữ A–H: lần lượt các câu nhiều lựa chọn
        if (Regex.IsMatch(text, @"^[A-Ha-h]+$") && text.Length > 1)
        {
            var choiceIdx = questions.Select((q, i) => (q, i)).Where(x => ExamQuestionKinds.IsChoiceLike(x.q.Kind)).Select(x => x.i).ToList();
            for (int k = 0; k < text.Length; k++)
            {
                if (k >= choiceIdx.Count) { errors.Add($"Chuỗi có {text.Length} chữ nhưng đề chỉ có {choiceIdx.Count} câu nhiều lựa chọn."); break; }
                Apply(choiceIdx[k], text[k].ToString());
            }
            return (applied, errors);
        }

        var tokens = text.Split([' ', '\t', '\n', '\r', ',', ';'], StringSplitOptions.RemoveEmptyEntries);
        bool numbered = tokens.Length > 0 && tokens.All(t => Regex.IsMatch(t, @"^(?:Câu|Cau|C)?\d") || Regex.IsMatch(t, @"^(?:Câu|Cau)$", RegexOptions.IgnoreCase))
                        || Regex.IsMatch(text, @"^\s*(?:Câu|Cau)?\s*\d+\s*[\.\):\-–]", RegexOptions.IgnoreCase);
        if (numbered)
        {
            foreach (Match m in NumberedAnswer().Matches(text))
                Apply(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) - 1, m.Groups[2].Value);
        }
        else
        {
            for (int k = 0; k < tokens.Length; k++)
            {
                if (k >= questions.Count) { errors.Add($"Có {tokens.Length} đáp án nhưng đề chỉ có {questions.Count} câu."); break; }
                Apply(k, tokens[k]);
            }
        }
        if (applied == 0 && errors.Count == 0) errors.Add("Không đọc được đáp án nào.");
        return (applied, errors);
    }

    /// <param name="requireAnswers">false: nhận cả câu chưa có đáp án (đáp án điền sau, vd. từ bảng đáp án cuối file Word).</param>
    public static ParseResult Parse(string text, bool requireAnswers = true)
    {
        var questions = new List<ExamQuestion>();
        var errors = new List<string>();
        var lines = new List<int>();
        var stem = new StringBuilder();
        var choices = new List<string>();
        var correct = new List<int>();
        var items = new List<string>();
        var groups = new List<string>();
        string? kind = null, answer = null, part = null, explanation = null, special = null;
        int lineNo = 0, startLine = 0;

        void Flush()
        {
            string q = stem.ToString().Trim();
            if (q.Length == 0 && choices.Count == 0 && answer is null && explanation is null && items.Count == 0) return;
            int n = questions.Count + 1;
            string questionKind = special is ExamQuestionKinds.Order or ExamQuestionKinds.Match or ExamQuestionKinds.Group ? special
                : kind == ExamQuestionKinds.Choice && (special == ExamQuestionKinds.Multi || correct.Count > 1) ? ExamQuestionKinds.Multi
                : kind is null && choices.Count == 0 && answer is null && Blanks(q).Count > 0 ? ExamQuestionKinds.Fill
                : kind ?? (answer is not null || (!requireAnswers && choices.Count == 0) ? ExamQuestionKinds.ShortAnswer : ExamQuestionKinds.Choice);
            double points = ExamQuestion.DefaultPoints(questionKind);
            var m = PointsTag().Match(q);
            if (m.Success)
            {
                points = double.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
                q = PointsTag().Replace(q, "").Trim();
            }
            var question = new ExamQuestion
            {
                Kind = questionKind,
                Text = q, Choices = [.. choices], Correct = [.. correct], Answer = answer, Points = points, Part = part, Explanation = explanation,
            };
            if (question.Kind != ExamQuestionKinds.ShortAnswer) question.Answer = null;
            if (questionKind is ExamQuestionKinds.Order or ExamQuestionKinds.Match or ExamQuestionKinds.Group) ApplyItems(question, items, groups);
            if (CheckQuestion(question, requireAnswers) is { } error) errors.Add($"Dòng {startLine}: câu {n} {error}");
            else { questions.Add(question); lines.Add(startLine); }
            stem.Clear();
            choices.Clear();
            correct.Clear();
            kind = null;
            answer = null;
            explanation = null;
            special = null;
            items.Clear();
            groups.Clear();
        }

        bool AddOption(string optionKind, char letter, bool star, string body, int line)
        {
            int index = char.ToLowerInvariant(letter) - 'a';
            if (kind is not null && kind != optionKind)
            {
                errors.Add($"Dòng {line}: một câu không được trộn phương án A. B. với ý a) b).");
                return false;
            }
            if (index != choices.Count)
            {
                errors.Add($"Dòng {line}: {(optionKind == ExamQuestionKinds.TrueFalse ? "ý" : "phương án")} {letter} không đúng thứ tự.");
                return false;
            }
            kind = optionKind;
            choices.Add(body.Trim());
            if (star) correct.Add(index);
            return true;
        }

        foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            lineNo++;
            string line = raw.TrimEnd();
            if (string.IsNullOrWhiteSpace(line))
            {
                if (choices.Count > 0 || answer is not null || explanation is not null || items.Count > 0) Flush();
                continue;
            }
            if (PartLine().IsMatch(line))
            {
                Flush();
                part = line.Trim();
                if (part.Length > 200) part = part[..200];
                continue;
            }
            if (stem.Length > 0 && ExplanationLine().Match(line) is { Success: true } ex)
            {
                explanation = ex.Groups[1].Value.Trim();
                continue;
            }
            if (explanation is not null && !QuestionLine().IsMatch(line) && !PartLine().IsMatch(line))
            {
                explanation += "\n" + line.Trim(); // lời giải nhiều dòng
                continue;
            }
            if (stem.Length > 0 && choices.Count == 0 && KindLine().Match(line) is { Success: true } kl && KindFromText(kl.Groups[1].Value) is { } sk)
            {
                special = sk;
                continue;
            }
            if (stem.Length > 0 && special == ExamQuestionKinds.Group && GroupsLine().Match(line) is { Success: true } gl)
            {
                groups.AddRange(gl.Groups[1].Value.Split('|', ';').Select(x => x.Trim()).Where(x => x.Length > 0));
                continue;
            }
            if (stem.Length > 0 && special is ExamQuestionKinds.Order or ExamQuestionKinds.Match or ExamQuestionKinds.Group && ItemLine().Match(line) is { Success: true } il)
            {
                items.Add(il.Groups[1].Value.Trim());
                continue;
            }
            if (stem.Length > 0 && AnswerLine().Match(line) is { Success: true } a && choices.Count == 0)
            {
                answer = a.Groups[1].Value.Trim();
                continue;
            }
            if (stem.Length > 0 && TryOptions(line, lineNo, AddOption)) continue;

            var question = QuestionLine().Match(line);
            var numbered = question.Success ? Match.Empty : NumberedLine().Match(line);
            if (question.Success || numbered.Success || choices.Count > 0 || answer is not null || items.Count > 0)
            {
                Flush();
                startLine = lineNo;
                stem.Append(question.Success ? question.Groups[2].Value : numbered.Success ? numbered.Groups[2].Value : line.Trim());
                continue;
            }
            if (stem.Length == 0) startLine = lineNo;
            if (stem.Length > 0) stem.Append('\n');
            stem.Append(line.Trim());
        }
        Flush();
        if (questions.Count == 0 && errors.Count == 0) errors.Add("Chưa có câu hỏi nào.");
        return new ParseResult(questions, errors, lines);
    }

    /// <summary>Dòng phương án/ý (có thể nhiều phương án trên một dòng, cách nhau bằng Tab hoặc ≥ 2 khoảng trắng).</summary>
    private static bool TryOptions(string line, int lineNo, Func<string, char, bool, string, int, bool> add)
    {
        string optionKind;
        Match first;
        if ((first = StatementLine().Match(line)).Success) optionKind = ExamQuestionKinds.TrueFalse;
        else if ((first = ChoiceLine().Match(line)).Success || (first = LowerChoiceLine().Match(line)).Success) optionKind = ExamQuestionKinds.Choice;
        else return false;

        // tách "A. x    B. y    C. z" thành từng phương án, chỉ khi các chữ cái nối tiếp nhau và cùng kiểu
        string rest = first.Groups[3].Value;
        char firstLetter = first.Groups[2].Value[0];
        var bounds = new List<(char Letter, bool Star, int From, int Cut)> { (firstLetter, first.Groups[1].Success, 0, 0) };
        char expected = (char)(firstLetter + 1);
        foreach (Match m in InlineChoice().Matches(rest))
        {
            char letter = m.Groups[2].Value[0];
            bool sameCase = char.IsUpper(letter) == char.IsUpper(firstLetter);
            bool sameStyle = optionKind != ExamQuestionKinds.TrueFalse || m.Groups[3].Value == ")";
            if (letter != expected || !sameCase || !sameStyle) continue;
            bounds.Add((letter, m.Groups[1].Value == "*", m.Index + m.Length, m.Index));
            expected++;
        }
        for (int i = 0; i < bounds.Count; i++)
        {
            int end = i + 1 < bounds.Count ? bounds[i + 1].Cut : rest.Length;
            if (!add(optionKind, bounds[i].Letter, bounds[i].Star, rest[bounds[i].From..end], lineNo)) return true;
        }
        return true;
    }
    /// <summary>Đề → văn bản soạn được (ngược của <see cref="Parse"/>).</summary>
    public static string Format(IReadOnlyList<ExamQuestion> questions)
    {
        var sb = new StringBuilder();
        string? part = null;
        int n = 0;
        foreach (var q in questions)
        {
            n++;
            if (q.Part != part && q.Part is { Length: > 0 })
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(q.Part).Append("\n\n");
            }
            part = q.Part;
            sb.Append("Câu ").Append(n).Append(": ").Append(q.Text);
            if (Math.Abs(q.Points - ExamQuestion.DefaultPoints(q.Kind)) > 0.0001) sb.Append(" (").Append(FormatPoints(q.Points)).Append(" điểm)");
            sb.Append('\n');
            switch (q.Kind)
            {
                case ExamQuestionKinds.Order:
                    sb.Append("Dạng: sắp xếp\n");
                    foreach (var c in q.Choices) sb.Append("- ").Append(c).Append('\n');
                    break;
                case ExamQuestionKinds.Match:
                    sb.Append("Dạng: nối cột\n");
                    for (int i = 0; i < q.Choices.Count; i++)
                        sb.Append("- ").Append(q.Choices[i]).Append(" = ").Append(i < q.Correct.Count && q.Correct[i] >= 0 && q.Correct[i] < q.Options.Count ? q.Options[q.Correct[i]] : "").Append('\n');
                    for (int j = 0; j < q.Options.Count; j++)
                        if (!q.Correct.Contains(j)) sb.Append("- = ").Append(q.Options[j]).Append('\n');
                    break;
                case ExamQuestionKinds.Group:
                    sb.Append("Dạng: phân loại\nNhóm: ").Append(string.Join(" | ", q.Options)).Append('\n');
                    for (int i = 0; i < q.Choices.Count; i++)
                        sb.Append("- ").Append(q.Choices[i]).Append(" = ").Append(i < q.Correct.Count && q.Correct[i] >= 0 && q.Correct[i] < q.Options.Count ? q.Options[q.Correct[i]] : "").Append('\n');
                    break;
                case ExamQuestionKinds.Multi when q.Correct.Count < 2:
                    sb.Append("Dạng: nhiều đáp án\n");
                    break;
            }
            for (int i = 0; i < q.Choices.Count && q.Kind is not (ExamQuestionKinds.Order or ExamQuestionKinds.Match or ExamQuestionKinds.Group); i++)
            {
                if (q.Correct.Contains(i)) sb.Append('*');
                sb.Append(q.Kind == ExamQuestionKinds.TrueFalse ? $"{(char)('a' + i)}) " : $"{(char)('A' + i)}. ").Append(q.Choices[i]).Append('\n');
            }
            if (q.Kind == ExamQuestionKinds.ShortAnswer) sb.Append("Trả lời: ").Append(q.Answer).Append('\n');
            if (q.Explanation is { Length: > 0 } ex) sb.Append("Lời giải: ").Append(ex).Append('\n');
            sb.Append('\n');
        }
        return sb.ToString();
    }

    public static string FormatPoints(double p) => p.ToString("0.##", CultureInfo.GetCultureInfo("vi-VN"));

    /// <summary>Đáp án dạng ngắn của một câu: "B", "A, C", "a Đ – b S – …", hoặc đáp án trả lời ngắn.</summary>
    public static string AnswerText(ExamQuestion q) => q.Kind switch
    {
        ExamQuestionKinds.TrueFalse => string.Join(" – ", q.Choices.Select((_, i) => $"{(char)('a' + i)} {(q.Correct.Contains(i) ? "Đ" : "S")}")),
        ExamQuestionKinds.ShortAnswer => q.Answer ?? "",
        ExamQuestionKinds.Fill => string.Join(" | ", Blanks(q.Text)),
        ExamQuestionKinds.Order => string.Join(" → ", q.Choices),
        ExamQuestionKinds.Match => string.Join(", ", q.Correct.Select((c, i) => $"{i + 1}–{(char)('a' + c)}")),
        ExamQuestionKinds.Group => string.Join(", ", q.Correct.Select((c, i) => $"{q.Choices.ElementAtOrDefault(i)} → {q.Options.ElementAtOrDefault(c)}")),
        _ => string.Join(", ", q.Correct.Order().Select(i => ((char)('A' + i)).ToString())),
    };
}
