using System.Text.Json;
using Microsoft.Extensions.Logging;
using QLPM.Core.Protocol;

namespace QLPM.Core.Admin;

/// <summary>Nơi thật sự áp chính sách (registry policy trình duyệt, Windows Firewall). Helper dùng bản Win32; test dùng bản giả.</summary>
public interface IWebPolicyBackend
{
    void Apply(BrowserPolicy policy);
    /// <summary>Gỡ sạch mọi thứ QLPM đã áp. Phải chạy được nhiều lần.</summary>
    void Clear();
}

/// <summary>
/// Quản lý chính sách lọc web có thời hạn thuê. Trạng thái ghi ra file (thư mục chỉ SYSTEM/Admin ghi được) để
/// sau khi khởi động lại máy, Helper biết còn hạn thì áp lại, hết hạn thì gỡ.
/// </summary>
public sealed class WebPolicyManager
{
    private readonly IWebPolicyBackend _backend;
    private readonly string _statePath;
    private readonly ILogger _log;
    private readonly Func<DateTimeOffset> _now;
    private readonly object _lock = new();
    private State? _state;

    public WebPolicyManager(IWebPolicyBackend backend, string statePath, ILogger log, Func<DateTimeOffset>? now = null)
    {
        _backend = backend;
        _statePath = statePath;
        _log = log;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public string Mode { get { lock (_lock) return _state?.Args.Mode ?? WebModes.Off; } }
    public DateTimeOffset? ExpiresAt { get { lock (_lock) return _state?.ExpiresAt; } }

    /// <summary>Gọi lúc Helper khởi động: áp lại nếu còn hạn, gỡ sạch nếu không.</summary>
    public void Restore()
    {
        lock (_lock)
        {
            State? saved = null;
            try
            {
                if (File.Exists(_statePath)) saved = JsonSerializer.Deserialize<State>(File.ReadAllText(_statePath), QlpmJson.Options);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                _log.LogWarning("Không đọc được trạng thái lọc web: {Message}", ex.Message);
            }

            if (saved is not null && saved.ExpiresAt > _now() && saved.Args.Validate() is null)
            {
                _log.LogInformation("Áp lại chính sách web {Mode} (còn hạn tới {Expires:u}).", saved.Args.Mode, saved.ExpiresAt);
                _backend.Apply(BrowserPolicy.From(saved.Args));
                _state = saved;
            }
            else
            {
                _backend.Clear(); // luôn dọn: có thể lần trước tắt máy giữa chừng
                _state = null;
                TryDelete();
            }
        }
    }

    /// <summary>Áp (hoặc gia hạn) chính sách. Mode "off" gỡ ngay.</summary>
    public object Set(WebPolicyArgs args)
    {
        lock (_lock)
        {
            if (args.Mode == WebModes.Off)
            {
                ClearLocked("teacher");
                return new { mode = WebModes.Off };
            }

            var expires = _now().AddSeconds(args.LeaseSeconds);
            bool renewOnly = _state is not null && SameRules(_state.Args, args);
            if (!renewOnly)
            {
                _backend.Clear();
                _backend.Apply(BrowserPolicy.From(args));
                _log.LogInformation("Áp chính sách web {Mode} ({Count} tên miền), hạn {Lease}s.", args.Mode, args.NormalizedDomains.Count, args.LeaseSeconds);
            }
            _state = new State(args, expires);
            Save();
            return new { mode = args.Mode, domains = args.NormalizedDomains.Count, expiresAt = expires, renewed = renewOnly };
        }
    }

    /// <summary>Gọi định kỳ (mỗi vài giây). Hết hạn thuê thì gỡ chính sách.</summary>
    public bool CheckExpiry()
    {
        lock (_lock)
        {
            if (_state is null || _state.ExpiresAt > _now()) return false;
            ClearLocked("lease-expired");
            return true;
        }
    }

    private void ClearLocked(string reason)
    {
        if (_state is not null) _log.LogInformation("Gỡ chính sách web {Mode} ({Reason}).", _state.Args.Mode, reason);
        _backend.Clear();
        _state = null;
        TryDelete();
    }

    private static bool SameRules(WebPolicyArgs a, WebPolicyArgs b) =>
        a.Mode == b.Mode && a.NormalizedDomains.SequenceEqual(b.NormalizedDomains, StringComparer.OrdinalIgnoreCase);

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
        File.WriteAllText(_statePath, JsonSerializer.Serialize(_state, QlpmJson.Options));
    }

    private void TryDelete()
    {
        try { if (File.Exists(_statePath)) File.Delete(_statePath); }
        catch (IOException) { }
    }

    private sealed record State(WebPolicyArgs Args, DateTimeOffset ExpiresAt);
}
