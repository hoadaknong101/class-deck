using System.Text.Json;
using QLPM.Core.Admin;

namespace QLPM.Core.Classroom;

/// <summary>bai-nop.json: thiết lập của máy, trình cài và Console cùng đọc, ghi (specs/005-thu-muc-bai-nop/data-model.md mục 1).</summary>
public sealed record SubmissionFolderFile
{
    public int Format { get; init; } = 1;
    public string Folder { get; init; } = "";
    public IReadOnlyList<string> Previous { get; init; } = [];
    public DateTimeOffset ChangedAt { get; init; }
    public string ChangedBy { get; init; } = "";
}

/// <summary>Cảnh báo cho GV về nơi lưu bài nộp (specs/005-thu-muc-bai-nop/contracts/giao-dien.md mục 2).</summary>
/// <param name="CanMove">Có bài lưu tạm chuyển được vào thư mục đang dùng.</param>
public sealed record SubmissionNotice(string Text, bool CanRecheck, bool CanMove);

/// <summary>
/// Các nơi chứa bài nộp trên máy GV: đang dùng, lưu tạm khi nơi đang dùng không ghi được, và các thư mục từng dùng.
/// Dùng chung giữa luồng mạng và luồng giao diện.
/// </summary>
public sealed class SubmissionFolders
{
    /// <summary>Đang lỗi thì thử lại sau khoảng này (FR-032).</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(1);

    private readonly string? _file;
    private readonly string _default;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private string _current;
    private List<string> _previous = [];
    private FolderProblem? _problem;
    private DateTimeOffset _checkedAt;
    private bool _settingsBroken;
    private readonly SortedSet<string> _rejected = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="file">bai-nop.json, null là không nhớ (test).</param>
    public SubmissionFolders(string? file, string defaultFolder, string fallback, TimeProvider? time = null)
    {
        (_file, _default, _current, Fallback, _time) = (file, defaultFolder, defaultFolder, fallback, time ?? TimeProvider.System);
        Reload();
    }

    public static string DefaultFile => Path.Combine(QlpmPaths.MachineDataDir, "giao-vien", "bai-nop.json");

    public static SubmissionFolders Load() => new(DefaultFile, QlpmPaths.SubmissionsDir, Path.Combine(QlpmPaths.UserDataDir, "bai-nop-tam"));

    /// <summary>Đổi thư mục, đổi tình trạng, có bài lưu tạm hoặc bị từ chối. Luồng bất kỳ, ngoài khóa.</summary>
    public event Action? Changed;

    public string Fallback { get; }
    public string DefaultFolder => _default;
    public string Current { get { lock (_lock) return _current; } }
    public IReadOnlyList<string> Previous { get { lock (_lock) return [.. _previous]; } }

    /// <summary>Nơi đang dùng không ghi được, kèm lý do. Null là bình thường.</summary>
    public FolderProblem? Problem { get { lock (_lock) return _problem; } }

    /// <summary>bai-nop.json hỏng hoặc trỏ vào nơi không được phép: đang dùng thư mục mặc định.</summary>
    public bool SettingsBroken { get { lock (_lock) return _settingsBroken; } }

    /// <summary>Máy có bài không lưu được ở đâu cả (FR-034), tới khi máy đó nộp lại được.</summary>
    public IReadOnlyList<string> Rejected { get { lock (_lock) return [.. _rejected]; } }

    /// <summary>Đang dùng, lưu tạm, từng dùng.</summary>
    public IReadOnlyList<string> All { get { lock (_lock) return [_current, Fallback, .. _previous]; } }

    // ───────────── Thiết lập ─────────────

    /// <summary>Đọc lại thiết lập: trình cài hoặc Console của tài khoản khác có thể đã đổi.</summary>
    public void Reload()
    {
        if (_file is null) return;
        SubmissionFolderFile? data = null;
        bool broken = false;
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                if (File.Exists(_file))
                {
                    data = JsonSerializer.Deserialize<SubmissionFolderFile>(File.ReadAllText(_file), RoomFiles.Json);
                    broken = data is null || data.Format != 1 || FolderCheck.Refuse(data.Folder) is not null;
                }
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 5) { Thread.Sleep(50); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { broken = true; break; }
        }
        lock (_lock)
        {
            string next = data is null || broken ? _default : Path.TrimEndingDirectorySeparator(Path.GetFullPath(data.Folder));
            if (!FolderCheck.Same(next, _current)) (_problem, _checkedAt) = (null, default);
            (_current, _settingsBroken) = (next, broken);
            _previous = (data?.Previous ?? []).Where(p => FolderCheck.Refuse(p) is null).Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)))
                .Where(p => !FolderCheck.Same(p, next)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        Changed?.Invoke();
    }

    /// <summary>Mã từ chối khi chọn thư mục này, chưa thử ghi.</summary>
    public string? Refuse(string folder) => FolderCheck.Refuse(folder, [.. All, _default]);

    /// <summary>Đổi thư mục đang dùng. Gọi sau khi đã thử ghi. Không ghi được thiết lập thì ném lỗi và giữ thư mục cũ.</summary>
    public void Change(string folder, string by = "console")
    {
        folder = FolderCheck.Normalize(folder);
        if (Refuse(folder) is { } code) throw new ArgumentException(code, nameof(folder));
        lock (_lock)
        {
            var previous = _previous.Prepend(_current).Where(p => !FolderCheck.Same(p, folder)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            Save(folder, previous, by);
            (_current, _previous, _problem, _checkedAt, _settingsBroken) = (folder, previous, null, _time.GetUtcNow(), false);
        }
        Changed?.Invoke();
    }

    /// <summary>Bỏ một thư mục khỏi danh sách từng dùng khi đã chuyển hết bài.</summary>
    public void Forget(string folder)
    {
        lock (_lock)
        {
            var previous = _previous.Where(p => !FolderCheck.Same(p, folder)).ToList();
            if (previous.Count == _previous.Count) return;
            Save(_current, previous, "console");
            _previous = previous;
        }
        Changed?.Invoke();
    }

    // Gọi trong _lock.
    private void Save(string folder, List<string> previous, string by)
    {
        if (_file is null) return;
        if (_settingsBroken) RoomFiles.KeepCopy(_file);
        RoomFiles.Save(_file, new SubmissionFolderFile { Folder = folder, Previous = previous, ChangedAt = _time.GetUtcNow(), ChangedBy = by });
    }

    // ───────────── Tình trạng ─────────────

    /// <summary>Thử ghi vào nơi đang dùng và cập nhật <see cref="Problem"/>.</summary>
    public async Task<FolderProblem?> CheckAsync(TimeSpan? timeout = null, Func<string, FolderProblem?>? probe = null)
    {
        string folder;
        lock (_lock) (folder, _checkedAt) = (_current, _time.GetUtcNow()); // đang thử thì đừng bắt đầu lượt nữa
        var problem = await FolderCheck.TryWriteAsync(folder, timeout, probe).ConfigureAwait(false);
        SetProblem(folder, problem);
        return problem;
    }

    /// <summary>Đang lỗi và đã tới lúc thử lại.</summary>
    public bool RetryDue { get { lock (_lock) return _problem is not null && _time.GetUtcNow() - _checkedAt >= RetryAfter; } }

    internal void ReportFailure(string folder, Exception ex) => SetProblem(folder, new FolderProblem(FolderCheck.CannotWrite, FolderCheck.Explain(ex)));

    private void SetProblem(string folder, FolderProblem? problem)
    {
        lock (_lock)
        {
            if (!FolderCheck.Same(folder, _current)) return; // GV vừa đổi sang thư mục khác
            _checkedAt = _time.GetUtcNow();
            if (_problem == problem) return;
            _problem = problem;
        }
        Changed?.Invoke();
    }

    internal void ReportSaved(string machine, bool temporary)
    {
        bool changed;
        lock (_lock) changed = _rejected.Remove(machine);
        if (changed || temporary) Changed?.Invoke();
    }

    internal void ReportRejected(string machine)
    {
        lock (_lock) _rejected.Add(machine);
        Changed?.Invoke();
    }

    public void ClearRejected()
    {
        lock (_lock)
        {
            if (_rejected.Count == 0) return;
            _rejected.Clear();
        }
        Changed?.Invoke();
    }

    // ───────────── Tìm bài ─────────────

    /// <summary>
    /// Thư mục của một lần nộp: chỗ đã ghi, không còn thì cùng tên thư mục con ở các nơi chứa bài (bài đã được chuyển, chép tay
    /// hoặc khôi phục sang máy khác). Null là không tìm thấy.
    /// </summary>
    public string? Locate(string recorded)
    {
        if (string.IsNullOrEmpty(recorded)) return null;
        if (Directory.Exists(recorded)) return recorded;
        var roots = All;
        var tails = new List<string>();
        foreach (string root in roots.Append(_default))
            if (FolderCheck.IsUnder(recorded, root) && !FolderCheck.Same(recorded, root)) tails.Add(Path.GetRelativePath(root, recorded));
        if (tails.Count == 0) // gốc lạ (máy khác): <lớp>\<bài>\<lần nộp> hoặc <bài>\<lần nộp>
        {
            string[] parts = recorded.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
            foreach (int count in new[] { 3, 2 })
                if (parts.Length > count) tails.Add(Path.Combine(parts[^count..]));
        }
        return roots.SelectMany(_ => tails, Path.Combine).FirstOrDefault(Directory.Exists);
    }

    /// <summary>Điều GV cần biết lúc này, null là bình thường. Đọc ổ đĩa của máy này.</summary>
    public SubmissionNotice? Notice()
    {
        int temporary = TemporaryCount();
        string folder;
        FolderProblem? problem;
        bool broken;
        string[] rejected;
        lock (_lock) (folder, problem, broken, rejected) = (_current, _problem, _settingsBroken, [.. _rejected]);
        string kept = temporary > 0 ? $" {temporary} lần nộp đang lưu tạm trên máy này, không mất bài." : "";
        if (rejected.Length > 0)
            return new($"Không lưu được bài của {string.Join(", ", rejected)}. Hãy đổi thư mục hoặc dọn ổ đĩa, rồi cho học sinh nộp lại." + kept, true, false);
        if (problem is not null)
            return new($"Không ghi được vào \"{folder}\": {problem.Detail}." + (temporary > 0 ? kept : " Bài nộp mới sẽ được lưu tạm trên máy này."), true, false);
        if (temporary > 0) return new($"Thư mục bài nộp đã ghi được. Còn {temporary} lần nộp đang lưu tạm.", false, true);
        return broken ? new($"Không đọc được thiết lập thư mục bài nộp, đang dùng \"{folder}\". Hãy chọn lại thư mục.", false, false) : null;
    }

    /// <summary>Số lần nộp đang nằm ở nơi lưu tạm.</summary>
    public int TemporaryCount() => SubmissionMover.CountSubmissions(Fallback);

    /// <summary>Các thư mục từng dùng còn file. Đọc ổ đĩa: gọi ở luồng nền.</summary>
    public IReadOnlyList<string> PreviousWithFiles() => Previous.Where(p => SubmissionMover.HasFiles(p)).ToList();

    /// <summary>Dọn phần nhận dở từ hơn một ngày trước (mất điện giữa lúc lưu).</summary>
    public void CleanLeftovers()
    {
        foreach (string root in new[] { Current, Fallback })
        {
            try
            {
                if (!Directory.Exists(root)) continue;
                foreach (string dir in Directory.EnumerateDirectories(root, SubmissionMover.PartPrefix + "*"))
                    if (_time.GetUtcNow() - Directory.GetLastWriteTimeUtc(dir) > TimeSpan.FromDays(1)) SubmissionMover.TryDeleteFolder(dir);
            }
            catch (Exception ex) when (FolderCheck.IsWriteError(ex)) { }
        }
    }
}
