using System.Text.Json;
using QLPM.Core.Protocol;

namespace QLPM.Core.Classroom;

/// <summary>File kèm của bản nháp: chỉ nhớ đường dẫn, không chép. <see cref="Name"/> là tên gửi cho HS.</summary>
public sealed record DraftFile(string Path, string Name);

public static class DueKinds
{
    public const string None = "none", After = "after", At = "at";
}

/// <summary>Nội dung form soạn bài. Cho phép giá trị chưa hợp lệ: kiểm khi giao, không kiểm khi lưu.</summary>
public sealed record AssignmentDraft(string Id, DateTimeOffset SavedAt, string Title, string? ClassName, string? ClassId, string Instructions,
    List<DraftFile> Files, string DueKind, int? DueMinutes, DateTimeOffset? DueAt, bool CloseAtDue, int MaxSubmitMB, string? FromTemplate = null)
{
    internal bool IsReadable => StreamIds.IsValid(Id) && Title is not null && Instructions is not null && DueKind is not null && Files is not null && Files.All(f => f is { Path: not null, Name: not null });
}

/// <summary>Bản nháp trên đĩa, mỗi bản một file. An toàn đa luồng.</summary>
public sealed class AssignmentDraftStore
{
    public const int MaxCount = 100;

    private readonly string _dir;
    private readonly object _lock = new();
    private readonly Dictionary<string, AssignmentDraft> _drafts = [];
    private readonly List<string> _broken = [];

    public AssignmentDraftStore(string dir)
    {
        _dir = dir;
        if (!Directory.Exists(dir)) return;
        foreach (string file in Directory.EnumerateFiles(dir, "*.json"))
            try
            {
                if (JsonSerializer.Deserialize<AssignmentDraft>(File.ReadAllText(file), QlpmJson.Options) is { IsReadable: true } draft && draft.Id == Path.GetFileNameWithoutExtension(file)) _drafts[draft.Id] = draft;
                else _broken.Add(Path.GetFileName(file));
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { _broken.Add(Path.GetFileName(file)); }
    }

    /// <summary>File nháp không đọc được, để Console ghi cảnh báo.</summary>
    public IReadOnlyList<string> BrokenFiles => _broken;

    /// <summary>Bản mới lưu đứng trước.</summary>
    public IReadOnlyList<AssignmentDraft> All { get { lock (_lock) return _drafts.Values.OrderByDescending(d => d.SavedAt).ToList(); } }

    public AssignmentDraft? Get(string id) { lock (_lock) return _drafts.GetValueOrDefault(id); }

    /// <summary>Lưu bản mới hoặc thay bản cùng id. Trả "too-many" khi đã đủ bản; ném lỗi ghi đĩa, lúc đó bản trước còn nguyên.</summary>
    public string? Save(AssignmentDraft draft)
    {
        if (!draft.IsReadable) throw new ArgumentException("bản nháp không hợp lệ", nameof(draft));
        lock (_lock)
        {
            if (!_drafts.ContainsKey(draft.Id) && _drafts.Count >= MaxCount) return "too-many";
            Directory.CreateDirectory(_dir);
            string path = Path.Combine(_dir, draft.Id + ".json");
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(draft, QlpmJson.Options));
            File.Move(path + ".tmp", path, overwrite: true);
            _drafts[draft.Id] = draft;
            return null;
        }
    }

    public void Delete(string id)
    {
        if (!StreamIds.IsValid(id)) return;
        lock (_lock)
        {
            File.Delete(Path.Combine(_dir, id + ".json"));
            _drafts.Remove(id);
        }
    }
}

/// <summary>Khi nào tự lưu: 1 giây sau thay đổi cuối, gõ liên tục thì vẫn lưu trước khi đủ 3 giây.</summary>
public sealed class AutoSaveTimer(string saved)
{
    public static readonly TimeSpan Quiet = TimeSpan.FromSeconds(1), Longest = TimeSpan.FromSeconds(2.5);

    private string _saved = saved, _seen = saved;
    private DateTimeOffset _changedAt, _firstAt;

    public bool IsPending => _seen != _saved;

    /// <summary>Gọi mỗi nửa giây với nội dung hiện tại. True: lưu ngay.</summary>
    public bool Tick(string content, DateTimeOffset now)
    {
        if (content == _saved) { _seen = content; return false; }
        if (!IsPending) _firstAt = now;
        if (content != _seen) (_seen, _changedAt) = (content, now);
        return now - _changedAt >= Quiet || now - _firstAt >= Longest;
    }

    public void Saved(string content) => _saved = _seen = content;
}
