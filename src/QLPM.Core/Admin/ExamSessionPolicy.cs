using System.Text.Json;
using Microsoft.Extensions.Logging;
using QLPM.Core.Protocol;

namespace QLPM.Core.Admin;

/// <summary>Một giá trị DWORD chính sách. <see cref="UserHive"/> = trong hồ sơ của HS đang đăng nhập (HKU\&lt;SID&gt;), không thì HKLM.</summary>
public sealed record PolicyValue(bool UserHive, string Key, string Name);

/// <summary>Đọc/ghi registry thật (Helper) hoặc giả (test).</summary>
public interface IPolicyRegistry
{
    /// <summary>SID của người dùng đang ngồi máy (phiên console), null nếu không có ai đăng nhập.</summary>
    string? ActiveUserSid();
    int? Get(string? sid, PolicyValue value);
    /// <summary>null = xóa giá trị.</summary>
    void Set(string? sid, PolicyValue value, int? data);
}

/// <summary>
/// Thi nghiêm ngặt: bỏ các lựa chọn trên màn hình Ctrl+Alt+Del (khóa máy, đổi người dùng, đăng xuất, đổi mật khẩu,
/// Task Manager) và Win+L, có thời hạn. Nhớ giá trị cũ vào file trạng thái để trả lại đúng như trước, kể cả khi máy
/// tắt giữa giờ thi (Helper khởi động lại sẽ trả lại nếu đã hết hạn).
/// </summary>
public sealed class ExamSessionPolicy
{
    private const string UserSystem = @"Software\Microsoft\Windows\CurrentVersion\Policies\System";
    private const string UserExplorer = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
    private const string MachineSystem = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";

    public static readonly IReadOnlyList<PolicyValue> Values =
    [
        new(true, UserSystem, "DisableLockWorkstation"), // Khóa máy, Win+L
        new(true, UserSystem, "DisableTaskMgr"),
        new(true, UserSystem, "DisableChangePassword"),
        new(true, UserExplorer, "NoLogoff"),             // Đăng xuất
        new(false, MachineSystem, "HideFastUserSwitching"), // Đổi người dùng
    ];

    public static readonly TimeSpan MaxLease = TimeSpan.FromHours(6);

    private readonly IPolicyRegistry _registry;
    private readonly string _statePath;
    private readonly ILogger _log;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private State? _state;

    public ExamSessionPolicy(IPolicyRegistry registry, string statePath, ILogger log, TimeProvider? time = null)
    {
        _registry = registry;
        _statePath = statePath;
        _log = log;
        _time = time ?? TimeProvider.System;
    }

    public bool Active { get { lock (_lock) return _state is not null; } }

    /// <summary>Bật (hoặc gia hạn) cho bài thi <paramref name="quizId"/>. Trả mã lỗi, null nếu đã áp.</summary>
    public string? Apply(string quizId, TimeSpan lease)
    {
        if (lease <= TimeSpan.Zero) return "bad-lease";
        if (lease > MaxLease) lease = MaxLease;
        lock (_lock)
        {
            var until = _time.GetUtcNow() + lease;
            if (_state is not null)
            {
                _state = _state with { QuizIds = [.. _state.QuizIds.Union([quizId])], Until = until > _state.Until ? until : _state.Until };
                Save();
                return null;
            }
            string? sid = _registry.ActiveUserSid();
            if (sid is null) return "no-user-session";
            var previous = new List<Saved>();
            foreach (var v in Values)
            {
                int? old = _registry.Get(v.UserHive ? sid : null, v);
                previous.Add(new Saved(v.UserHive, v.Key, v.Name, old));
            }
            // Lưu giá trị cũ TRƯỚC khi đổi: tắt máy giữa chừng vẫn trả lại được.
            _state = new State(sid, [quizId], until, previous);
            Save();
            foreach (var v in Values) _registry.Set(v.UserHive ? sid : null, v, 1);
            _log.LogWarning("Thi nghiêm ngặt: bỏ khóa máy/đổi người dùng/đăng xuất/Task Manager trên màn hình Ctrl+Alt+Del tới {Until:u}.", until);
            return null;
        }
    }

    /// <summary>GV thu bài: bỏ bài thi khỏi danh sách; hết bài thi thì trả lại như cũ.</summary>
    public void Release(string quizId)
    {
        lock (_lock)
        {
            if (_state is null || !_state.QuizIds.Contains(quizId)) return;
            var rest = _state.QuizIds.Where(q => q != quizId).ToList();
            if (rest.Count > 0) { _state = _state with { QuizIds = rest }; Save(); return; }
            RevertLocked("thu bài");
        }
    }

    /// <summary>Gọi định kỳ: hết hạn thì trả lại (phòng khi Console không gửi được lệnh thu bài).</summary>
    public void CheckExpiry()
    {
        lock (_lock)
        {
            if (_state is not null && _state.Until <= _time.GetUtcNow()) RevertLocked("hết hạn");
        }
    }

    /// <summary>Lúc Helper khởi động: còn hạn thì giữ, hết hạn thì trả lại.</summary>
    public void Restore()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(_statePath)) _state = JsonSerializer.Deserialize<State>(File.ReadAllText(_statePath), QlpmJson.Options);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                _log.LogError("Không đọc được trạng thái chính sách thi: {Message}", ex.Message);
            }
            if (_state is not null && _state.Until <= _time.GetUtcNow()) RevertLocked("hết hạn khi máy tắt");
        }
    }

    private void RevertLocked(string reason)
    {
        if (_state is null) return;
        foreach (var s in _state.Previous)
        {
            try { _registry.Set(s.UserHive ? _state.Sid : null, new PolicyValue(s.UserHive, s.Key, s.Name), s.Old); }
            catch (Exception ex) { _log.LogError("Không trả lại {Name}: {Message}", s.Name, ex.Message); }
        }
        _log.LogWarning("Trả lại các lựa chọn màn hình Ctrl+Alt+Del ({Reason}).", reason);
        _state = null;
        try { File.Delete(_statePath); }
        catch (IOException) { }
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_statePath))!);
        string temp = _statePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_state, QlpmJson.Options));
        File.Move(temp, _statePath, overwrite: true);
    }

    private sealed record Saved(bool UserHive, string Key, string Name, int? Old);
    private sealed record State(string Sid, List<string> QuizIds, DateTimeOffset Until, List<Saved> Previous);
}
