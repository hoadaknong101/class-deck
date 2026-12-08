using Microsoft.Extensions.Logging;
using QLPM.Core.Classroom;

namespace QLPM.Core.Agent;

/// <summary>Tiến trình trong phiên của HS.</summary>
public sealed record ExamProcess(int Id, string Name);

/// <summary>Môi trường máy lúc vào thi.</summary>
/// <param name="VirtualMachine">Tên hãng máy ảo nếu phát hiện (VMware, VirtualBox, Hyper-V…), null nếu máy thật.</param>
public sealed record ExamEnvironment(string? VirtualMachine, bool RemoteSession, int Screens, bool HelperRunning);

/// <summary>Phần phụ thuộc Windows của <see cref="ExamGuard"/> (Agent cài; test dùng bản giả).</summary>
public interface IExamPlatform
{
    /// <summary>Tiến trình trong phiên đăng nhập của HS (không gồm chính Agent).</summary>
    IReadOnlyList<ExamProcess> Processes();
    /// <summary>Đóng tiến trình. False khi không đủ quyền (ứng dụng chạy admin) hoặc đã thoát.</summary>
    bool TryClose(ExamProcess process);
    /// <summary>Tên tiến trình đang giữ cửa sổ trên cùng nếu KHÔNG phải Agent; null nếu là Agent hoặc không có.</summary>
    string? ForegroundOutsider();
    /// <summary>Kéo cửa sổ thi lên lại.</summary>
    void Refocus();
    void ClearClipboard();
    ExamEnvironment Environment();
    /// <summary>Desktop đang nhận input không phải desktop thường của HS (đang ở Ctrl+Alt+Del, màn hình khóa, UAC).</summary>
    bool OnSecureDesktop() => false;
}

/// <summary>
/// Giữ chế độ thi nghiêm ngặt trên máy HS: mỗi nhịp (≈1 giây) đóng ứng dụng cấm, kéo cửa sổ thi lên nếu HS rời đi,
/// và báo GV. Sự kiện lặp (cùng loại + chi tiết) trong <see cref="RepeatWindow"/> được gộp thành một tin có Count,
/// nên HS bấm phím Win liên tục không làm ngập kết nối.
/// </summary>
public sealed class ExamGuard
{
    private readonly string _quizId;
    private readonly ExamLockdown _lockdown;
    private readonly IExamPlatform _platform;
    private readonly Action<ExamEventMessage> _report;
    private readonly TimeProvider _time;
    private readonly ILogger _log;
    private readonly IReadOnlySet<string> _blocked;
    private readonly object _lock = new();
    private readonly Dictionary<(string Kind, string Detail), Pending> _recent = new();
    private readonly HashSet<int> _failedClose = [];
    private bool _running;
    private DateTimeOffset _startedAt;

    private sealed class Pending
    {
        public DateTimeOffset LastSent;
        public int Unsent;
    }

    public ExamGuard(string quizId, ExamLockdown lockdown, IExamPlatform platform, Action<ExamEventMessage> report, ILogger log,
        TimeProvider? time = null)
    {
        _quizId = quizId;
        _lockdown = lockdown;
        _platform = platform;
        _report = report;
        _log = log;
        _time = time ?? TimeProvider.System;
        _blocked = lockdown.BlockedApps();
    }

    public TimeSpan RepeatWindow { get; init; } = TimeSpan.FromSeconds(15);
    /// <summary>
    /// Vài giây đầu cửa sổ thi có thể chưa giành được focus (Windows chặn đổi cửa sổ trên cùng): chỉ kéo lên, không tính vi phạm.
    /// </summary>
    public TimeSpan StartGrace { get; init; } = TimeSpan.FromSeconds(3);
    public int FocusLostCount { get; private set; }
    public int ClosedCount { get; private set; }

    /// <param name="keysBlocked">Hook bàn phím cài được chưa (Agent cài trước khi gọi).</param>
    public void Start(bool keysBlocked, int screensCovered)
    {
        lock (_lock) { _running = true; _startedAt = _time.GetUtcNow(); }
        var env = _platform.Environment();
        var parts = new List<string>();
        if (_lockdown.BlockKeys) parts.Add(keysBlocked ? "chặn phím" : "KHÔNG chặn được phím");
        if (_lockdown.CloseApps) parts.Add($"đóng {_blocked.Count} loại ứng dụng");
        if (_lockdown.CoverOtherScreens && env.Screens > 1) parts.Add($"che {screensCovered}/{env.Screens - 1} màn hình phụ");
        if (_lockdown.ClearClipboard) parts.Add("xóa clipboard");
        Send(ExamEventKinds.LockdownOn, string.Join(", ", parts), force: true);
        if (_lockdown.BlockKeys && !keysBlocked) Send(ExamEventKinds.LockdownFailed, "hook bàn phím", force: true);
        if (env.VirtualMachine is { } vm) Send(ExamEventKinds.VirtualMachine, vm, force: true);
        if (env.RemoteSession) Send(ExamEventKinds.RemoteSession, null, force: true);
        if (!env.HelperRunning) Send(ExamEventKinds.HelperMissing, null, force: true);
        if (_lockdown.ClearClipboard) Safe(_platform.ClearClipboard);
        Tick();
    }

    /// <summary>Một nhịp kiểm tra (Agent gọi mỗi giây trên luồng UI).</summary>
    public void Tick()
    {
        lock (_lock) if (!_running) return;
        if (_lockdown.CloseApps) CloseBlockedApps();
        bool secure = false;
        try { secure = _platform.OnSecureDesktop(); }
        catch (Exception ex) { _log.LogDebug(ex, "Không đọc được desktop đang nhận input."); }
        if (secure && !_onSecureDesktop) Send(ExamEventKinds.SecureDesktop, null); // báo khi vừa vào, không báo mỗi giây
        _onSecureDesktop = secure;
        if (secure) { FlushDue(); return; } // cửa sổ thi không kéo lên được trên desktop bảo mật
        string? outsider = null;
        try { outsider = _platform.ForegroundOutsider(); }
        catch (Exception ex) { _log.LogDebug(ex, "Không đọc được cửa sổ trên cùng."); }
        if (outsider is not null && _time.GetUtcNow() - _startedAt < StartGrace)
        {
            Safe(_platform.Refocus);
        }
        else if (outsider is not null)
        {
            FocusLostCount++;
            Send(ExamEventKinds.FocusLost, outsider);
            if (_lockdown.ClearClipboard) Safe(_platform.ClearClipboard);
            Safe(_platform.Refocus);
        }
        FlushDue();
    }

    private bool _onSecureDesktop;

    /// <summary>Hook bàn phím chặn một tổ hợp (vd. "Win", "Alt+Tab").</summary>
    public void KeyBlocked(string combo) => Send(ExamEventKinds.KeyBlocked, combo);

    public void Stop()
    {
        lock (_lock)
        {
            if (!_running) return;
            _running = false;
        }
        FlushDue(all: true);
        Send(ExamEventKinds.LockdownOff, null, force: true);
    }

    private void CloseBlockedApps()
    {
        IReadOnlyList<ExamProcess> processes;
        try { processes = _platform.Processes(); }
        catch (Exception ex) { _log.LogDebug(ex, "Không liệt kê được tiến trình."); return; }
        foreach (var p in processes)
        {
            string name = ExamLockdown.Normalize(p.Name);
            if (!_blocked.Contains(name)) continue;
            bool closed;
            try { closed = _platform.TryClose(p); }
            catch (Exception) { closed = false; }
            if (closed)
            {
                ClosedCount++;
                _log.LogInformation("Thi nghiêm ngặt: đóng {App} (pid {Pid}).", name, p.Id);
                Send(ExamEventKinds.AppClosed, name);
            }
            else if (_failedClose.Add(p.Id))
            {
                // Báo một lần cho mỗi tiến trình không đóng được (thường là chạy quyền admin): không lặp mỗi giây.
                Send(ExamEventKinds.AppNotClosed, name, force: true);
            }
        }
    }

    private void Send(string kind, string? detail, bool force = false)
    {
        var now = _time.GetUtcNow();
        var key = (kind, detail ?? "");
        lock (_lock)
        {
            if (!force && _recent.TryGetValue(key, out var p) && now - p.LastSent < RepeatWindow)
            {
                p.Unsent++;
                return;
            }
            _recent[key] = new Pending { LastSent = now };
        }
        Emit(kind, detail, 1, now);
    }

    /// <summary>Gửi các lần lặp đã gộp khi hết cửa sổ gộp (hoặc tất cả khi dừng).</summary>
    private void FlushDue(bool all = false)
    {
        var now = _time.GetUtcNow();
        List<(string Kind, string Detail, int Count)> due = [];
        lock (_lock)
        {
            foreach (var (key, p) in _recent)
            {
                if (p.Unsent == 0 || (!all && now - p.LastSent < RepeatWindow)) continue;
                due.Add((key.Kind, key.Detail, p.Unsent));
                p.Unsent = 0;
                p.LastSent = now;
            }
        }
        foreach (var (kind, detail, count) in due) Emit(kind, detail.Length == 0 ? null : detail, count, now);
    }

    private void Emit(string kind, string? detail, int count, DateTimeOffset at)
    {
        if (detail is { Length: > 200 }) detail = detail[..200];
        try { _report(new ExamEventMessage(_quizId, kind, detail, count, at)); }
        catch (Exception ex) { _log.LogDebug(ex, "Gửi sự kiện thi lỗi."); }
    }

    private void Safe(Action action)
    {
        try { action(); }
        catch (Exception ex) { _log.LogDebug(ex, "Thao tác chế độ thi lỗi."); }
    }
}

/// <summary>Kiểm tra môi trường máy cho chế độ thi.</summary>
public static class ExamChecks
{
    private static readonly (string Needle, string Name)[] VmSignatures =
    [
        ("vmware", "VMware"), ("virtualbox", "VirtualBox"), ("innotek", "VirtualBox"), ("qemu", "QEMU"), ("kvm", "KVM"),
        ("xen", "Xen"), ("parallels", "Parallels"), ("bochs", "Bochs"), ("virtual machine", "Hyper-V"), ("bhyve", "bhyve"),
    ];

    /// <summary>Tên máy ảo theo hãng/model BIOS (Hyper-V: "Microsoft Corporation" + "Virtual Machine"), null nếu máy thật.</summary>
    public static string? VirtualMachineName(string? manufacturer, string? model)
    {
        string text = ((manufacturer ?? "") + " " + (model ?? "")).ToLowerInvariant();
        foreach (var (needle, name) in VmSignatures)
            if (text.Contains(needle, StringComparison.Ordinal)) return name;
        return null;
    }

    public static string? ReadVirtualMachine()
    {
        static string? Reg(string name)
        {
            try
            {
                using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
                return k?.GetValue(name)?.ToString();
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
        }
        return VirtualMachineName(Reg("SystemManufacturer"), Reg("SystemProductName"));
    }
}
