using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using QLPM.Core.Agent;
using QLPM.Core.Protocol;

namespace QLPM.Helper;

/// <summary>
/// Tiến trình chạy quyền SYSTEM nhưng trong phiên Windows của người dùng đang ngồi máy (hiện trên màn hình của họ).
/// Dùng cho bộ cài có giao diện và bộ phát input quyền SYSTEM.
/// </summary>
public sealed class SessionProcess : IDisposable
{
    private readonly SafeProcessHandle _handle;

    private SessionProcess(SafeProcessHandle handle, int id) { _handle = handle; Id = id; }

    public int Id { get; }

    /// <summary>Phiên console đang có người đăng nhập, hoặc null (màn hình đăng nhập, không ai ngồi máy).</summary>
    public static uint? ActiveUserSession()
    {
        uint session = WTSGetActiveConsoleSessionId();
        if (session == 0xFFFFFFFF) return null;
        if (!WTSQueryUserToken(session, out var userToken)) return null; // không có người dùng đăng nhập
        CloseHandle(userToken);
        return session;
    }

    public static SessionProcess Start(uint session, string exe, string arguments, string? workingDirectory, bool showWindow)
    {
        const uint TOKEN_ALL = 0xF01FF;
        if (!OpenProcessToken(Process.GetCurrentProcess().Handle, TOKEN_ALL, out var token)) throw new Win32Exception();
        IntPtr primary = IntPtr.Zero;
        try
        {
            if (!DuplicateTokenEx(token, 0x02000000 /*MAXIMUM_ALLOWED*/, IntPtr.Zero, 2 /*SecurityImpersonation*/, 1 /*TokenPrimary*/, out primary))
                throw new Win32Exception();
            if (!SetTokenInformation(primary, 12 /*TokenSessionId*/, ref session, sizeof(uint))) throw new Win32Exception();

            var si = new STARTUPINFO
            {
                cb = Marshal.SizeOf<STARTUPINFO>(),
                lpDesktop = @"winsta0\default",
                dwFlags = 0x1, // STARTF_USESHOWWINDOW
                wShowWindow = (short)(showWindow ? 5 : 0),
            };
            uint flags = 0x00000400 /*CREATE_UNICODE_ENVIRONMENT*/ | (showWindow ? 0x10u /*CREATE_NEW_CONSOLE*/ : 0x08000000u /*CREATE_NO_WINDOW*/);
            string commandLine = $"\"{exe}\" {arguments}".TrimEnd();
            if (!CreateProcessAsUser(primary, null, commandLine, IntPtr.Zero, IntPtr.Zero, false, flags, IntPtr.Zero,
                    workingDirectory ?? Path.GetDirectoryName(exe), ref si, out var pi))
                throw new Win32Exception();
            CloseHandle(pi.hThread);
            return new SessionProcess(new SafeProcessHandle(pi.hProcess, ownsHandle: true), pi.dwProcessId);
        }
        finally
        {
            if (primary != IntPtr.Zero) CloseHandle(primary);
            CloseHandle(token);
        }
    }

    public bool HasExited => WaitForSingleObject(_handle, 0) == 0;

    public int ExitCode => GetExitCodeProcess(_handle, out uint code) ? unchecked((int)code) : -1;

    public async Task<int> WaitForExitAsync(CancellationToken ct)
    {
        using var wait = new ManualResetEvent(false) { SafeWaitHandle = new SafeWaitHandle(_handle.DangerousGetHandle(), ownsHandle: false) };
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = ThreadPool.RegisterWaitForSingleObject(wait, (_, _) => tcs.TrySetResult(), null, Timeout.Infinite, executeOnlyOnce: true);
        try { await tcs.Task.WaitAsync(ct).ConfigureAwait(false); }
        finally { registration.Unregister(null); }
        GetExitCodeProcess(_handle, out uint code);
        return unchecked((int)code);
    }

    public void KillTree()
    {
        try { using var p = Process.GetProcessById(Id); p.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { }
    }

    public void Dispose() => _handle.Dispose();

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [DllImport("kernel32.dll")] private static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("wtsapi32.dll", SetLastError = true)] private static extern bool WTSQueryUserToken(uint session, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attributes, int level, int type, out IntPtr newToken);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SetTokenInformation(IntPtr token, int infoClass, ref uint info, int length);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessAsUser(IntPtr token, string? app, string commandLine, IntPtr pa, IntPtr ta, bool inherit,
        uint flags, IntPtr env, string? dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint ms);
    [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(SafeProcessHandle handle, out uint code);
}

/// <summary>
/// Quản lý bộ phát input quyền SYSTEM (QLPM.Helper.exe --input-proxy) trong phiên HS. Nhiều "người giữ" cùng lúc:
/// lệnh GV có hạn thuê, và mỗi lần cài có giao diện. Hết người giữ thì tắt bộ phát (HS dùng lại chuột/phím).
/// </summary>
public sealed class InputProxyManager(ILogger<InputProxyManager> log) : IDisposable
{
    private readonly object _lock = new();
    private readonly Dictionary<string, (DateTime Until, bool Lock)> _holders = new();
    private SessionProcess? _proxy;
    private uint _session;
    private bool _locked;
    private string? _startError;

    /// <summary>Giữ bộ phát tới <paramref name="until"/>.</summary>
    /// <returns>null nếu đang chạy; "no-user-session" (chưa ai đăng nhập) hoặc "proxy-start-failed: …" (kèm lý do Windows).</returns>
    public string? Hold(string holder, DateTime until, bool lockLocalInput)
    {
        lock (_lock)
        {
            uint? session = SessionProcess.ActiveUserSession();
            if (session is null) return "no-user-session";
            _holders[holder] = (until, lockLocalInput);
            EnsureRunning(session.Value);
            if (_proxy is not null) return null;
            _holders.Remove(holder);
            return "proxy-start-failed: " + (_startError ?? "?");
        }
    }

    /// <summary>Bộ phát vừa bật đã thoát ngay (vd. thiếu quyền trong phiên HS): mã thoát, để báo GV thay vì im lặng.</summary>
    public int? ExitedCode
    {
        get
        {
            lock (_lock)
            {
                if (_proxy is not { HasExited: true } proxy) return null;
                return proxy.ExitCode;
            }
        }
    }

    public void Release(string holder)
    {
        lock (_lock)
        {
            if (_holders.Remove(holder)) Reconcile();
        }
    }

    public IDisposable? HoldWhile(string holder, bool lockLocalInput) =>
        Hold(holder, DateTime.MaxValue, lockLocalInput) is null ? new Releaser(() => Release(holder)) : null;

    /// <summary>Gọi định kỳ: bỏ người giữ hết hạn, chạy lại bộ phát nếu nó chết hoặc người dùng đổi phiên.</summary>
    public void CheckExpiry()
    {
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            foreach (var key in _holders.Where(h => h.Value.Until <= now).Select(h => h.Key).ToList())
            {
                _holders.Remove(key);
                log.LogInformation("Hết hạn giữ bộ phát input SYSTEM: {Holder}", key);
            }
            Reconcile();
        }
    }

    public bool Active { get { lock (_lock) return _proxy is not null; } }

    private void Reconcile()
    {
        if (_holders.Count == 0) { StopProxy("không còn ai giữ"); return; }
        uint? session = SessionProcess.ActiveUserSession();
        if (session is null) { StopProxy("không có người dùng đăng nhập"); return; }
        EnsureRunning(session.Value);
    }

    private void EnsureRunning(uint session)
    {
        bool wantLock = _holders.Values.Any(h => h.Lock);
        if (_proxy is not null && (_proxy.HasExited || _session != session || _locked != wantLock)) StopProxy("khởi động lại");
        if (_proxy is not null) return;
        try
        {
            string exe = Environment.ProcessPath ?? throw new InvalidOperationException("Không biết đường dẫn Helper.");
            _proxy = SessionProcess.Start(session, exe, $"--input-proxy --session {session} --parent {Environment.ProcessId} --lock {(wantLock ? 1 : 0)}", null, showWindow: false);
            (_session, _locked, _startError) = (session, wantLock, null);
            log.LogWarning("Bật bộ phát input quyền SYSTEM trong phiên {Session} (PID {Pid}), khóa input HS: {Lock}. Người giữ: {Holders}",
                session, _proxy.Id, wantLock, string.Join(", ", _holders.Keys));
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            log.LogError("Không bật được bộ phát input SYSTEM: {Message}", ex.Message);
            _startError = ex is Win32Exception w ? $"{w.Message} ({w.NativeErrorCode})" : ex.Message;
            _proxy = null;
        }
    }

    private void StopProxy(string reason)
    {
        if (_proxy is null) return;
        log.LogWarning("Tắt bộ phát input quyền SYSTEM ({Reason}).", reason);
        _proxy.KillTree();
        _proxy.Dispose();
        _proxy = null;
    }

    public void Dispose()
    {
        lock (_lock) { _holders.Clear(); StopProxy("Helper dừng"); }
    }

    private sealed class Releaser(Action release) : IDisposable
    {
        private int _done;
        public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) release(); }
    }
}

/// <summary>
/// Chế độ --input-proxy: chạy quyền SYSTEM trong phiên HS. Nhận lô sự kiện từ Agent qua pipe và phát bằng SendInput
/// trên desktop đang nhận input (kể cả cửa sổ admin/SYSTEM và màn hình UAC). Khi --lock 1: hook LL chặn chuột/phím thật
/// của HS và input do tiến trình quyền thấp hơn phát ra, chỉ để input của chính bộ phát này đi qua.
/// Chỉ nhận kết nối từ QLPM.Agent.exe cài trong Program Files, cùng phiên. Tự thoát khi Helper thoát.
/// </summary>
public static class InputProxy
{
    public static int Run(string[] args)
    {
        string Arg(string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault() ?? "";
        int session = int.Parse(Arg("--session"));
        int parent = int.Parse(Arg("--parent"));
        bool lockInput = Arg("--lock") == "1";
        string agentPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Agent", "QLPM.Agent.exe"));
        if (Process.GetCurrentProcess().SessionId != session) return 2;

        using var parentProcess = Process.GetProcessById(parent);
        var exit = new CancellationTokenSource();
        _ = Task.Run(async () => { await parentProcess.WaitForExitAsync().ConfigureAwait(false); exit.Cancel(); });

        if (lockInput) StartHooks(exit.Token);

        var thread = new Thread(() => Serve(session, agentPath, exit.Token)) { IsBackground = true, Name = "input-proxy" };
        thread.Start();
        // Luồng riêng: SetThreadDesktop chỉ đổi được desktop của luồng chưa có cửa sổ/hook.
        var screen = new Thread(() => ServeScreen(session, agentPath, exit.Token)) { IsBackground = true, Name = "screen-proxy" };
        screen.Start();
        exit.Token.WaitHandle.WaitOne();
        return 0;
    }

    private static void Serve(int session, string agentPath, CancellationToken ct)
    {
        var injector = new Win32InputInjector();
        IntPtr currentDesktop = IntPtr.Zero;
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try { pipe = CreatePipe(session); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(1000); // tên pipe đang bị chiếm (Agent sẽ từ chối pipe không phải của SYSTEM)
                continue;
            }
            using var _ = pipe;
            try
            {
                pipe.WaitForConnection();
                if (!IsTrustedClient(pipe, session, agentPath)) continue;
                while (!ct.IsCancellationRequested)
                {
                    byte[]? frame = FrameIO.ReadAsync(pipe, ct, 64 * 1024).GetAwaiter().GetResult();
                    if (frame is null) break;
                    var events = JsonSerializer.Deserialize<InputEvent[]>(frame, QlpmJson.Options);
                    if (events is null) continue;
                    currentDesktop = FollowInputDesktop(currentDesktop);
                    foreach (var e in events.Take(InputMessage.MaxEvents))
                        if (e is not null && InputValidation.IsValid(e)) injector.Inject(e);
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or OperationCanceledException) { }
            finally { injector.ReleaseAll(); }
        }
    }

    /// <summary>
    /// Chụp desktop đang nhận input (kể cả UAC, màn hình khóa, Ctrl+Alt+Del) cho Agent. Chỉ chạy khi GV đã bật
    /// "Quyền SYSTEM" (bộ phát này chỉ tồn tại lúc đó), và chỉ trả cho đúng QLPM.Agent.exe cùng phiên.
    /// </summary>
    private static void ServeScreen(int session, string agentPath, CancellationToken ct)
    {
        var capturer = new GdiScreenCapturer();
        IntPtr currentDesktop = IntPtr.Zero;
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try { pipe = CreatePipe(session, ScreenProxyNames.Pipe(session), PipeDirection.InOut); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(1000);
                continue;
            }
            using var _ = pipe;
            try
            {
                pipe.WaitForConnection();
                if (!IsTrustedClient(pipe, session, agentPath)) continue;
                while (!ct.IsCancellationRequested)
                {
                    byte[]? frame = FrameIO.ReadAsync(pipe, ct, 4096).GetAwaiter().GetResult();
                    if (frame is null) break;
                    var request = JsonSerializer.Deserialize<ScreenProxyRequest>(frame, QlpmJson.Options);
                    currentDesktop = FollowInputDesktop(currentDesktop);
                    using var shot = request is null ? null : capturer.Capture(Math.Clamp(request.MaxWidth, 64, 7680), request.Region);
                    byte[]? pixels = shot?.GetBgra();
                    var reply = shot is null || pixels is null
                        ? new ScreenProxyReply(false, 0, 0, null)
                        : new ScreenProxyReply(true, shot.Width, shot.Height, DesktopName(currentDesktop));
                    FrameIO.WriteAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(reply, QlpmJson.Options), ct).GetAwaiter().GetResult();
                    if (reply.Ok) FrameIO.WriteAsync(pipe, pixels, ct).GetAwaiter().GetResult();
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or OperationCanceledException) { }
        }
    }

    private static string? DesktopName(IntPtr desktop)
    {
        if (desktop == IntPtr.Zero) return null;
        var buffer = new char[256];
        return GetUserObjectInformation(desktop, 2, buffer, buffer.Length * 2, out int needed) ? new string(buffer, 0, Math.Max(0, needed / 2 - 1)) : null;
    }

    private static NamedPipeServerStream CreatePipe(int session) => CreatePipe(session, InputProxyNames.Pipe(session), PipeDirection.In);

    private static NamedPipeServerStream CreatePipe(int session, string name, PipeDirection direction)
    {
        var security = new PipeSecurity();
        security.SetOwner(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(name, direction, 1,
            PipeTransmissionMode.Byte, PipeOptions.None, 0, 0, security);
    }

    /// <summary>Bên kia pipe phải là đúng QLPM.Agent.exe đã cài (thư mục Program Files, HS không sửa được), cùng phiên.</summary>
    private static bool IsTrustedClient(NamedPipeServerStream pipe, int session, string agentPath)
    {
        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint pid)) return false;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return process.SessionId == session &&
                   string.Equals(Path.GetFullPath(process.MainModule?.FileName ?? ""), agentPath, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { return false; }
    }

    /// <summary>SendInput chỉ tới desktop của luồng gọi: chuyển theo desktop đang nhận input (Default hoặc Winlogon/UAC).</summary>
    private static IntPtr FollowInputDesktop(IntPtr current)
    {
        IntPtr desktop = OpenInputDesktop(0, false, 0x10000000 /*GENERIC_ALL*/);
        if (desktop == IntPtr.Zero) return current;
        if (SetThreadDesktop(desktop))
        {
            if (current != IntPtr.Zero) CloseDesktop(current);
            return desktop;
        }
        CloseDesktop(desktop);
        return current;
    }

    // ───── Khóa input thật của HS ─────

    private const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14;
    private const uint LLKHF_LOWER_IL_INJECTED = 0x02, LLKHF_INJECTED = 0x10, LLMHF_INJECTED = 0x01, LLMHF_LOWER_IL_INJECTED = 0x02;
    private static HookProc? _keyboardProc, _mouseProc; // giữ tham chiếu để GC không thu

    private static void StartHooks(CancellationToken ct)
    {
        var thread = new Thread(() =>
        {
            _keyboardProc = (code, wParam, lParam) =>
            {
                if (code >= 0)
                {
                    uint flags = (uint)Marshal.ReadInt32(lParam, 8);
                    if ((flags & LLKHF_INJECTED) == 0 || (flags & LLKHF_LOWER_IL_INJECTED) != 0) return 1;
                }
                return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
            };
            _mouseProc = (code, wParam, lParam) =>
            {
                if (code >= 0)
                {
                    uint flags = (uint)Marshal.ReadInt32(lParam, 12);
                    if ((flags & LLMHF_INJECTED) == 0 || (flags & LLMHF_LOWER_IL_INJECTED) != 0) return 1;
                }
                return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
            };
            IntPtr module = GetModuleHandle(null);
            IntPtr kb = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardProc, module, 0);
            IntPtr ms = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, module, 0);
            uint threadId = GetCurrentThreadId();
            using var reg = ct.Register(() => PostThreadMessage(threadId, 0x0012 /*WM_QUIT*/, IntPtr.Zero, IntPtr.Zero));
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref msg); DispatchMessage(ref msg); }
            UnhookWindowsHookEx(kb);
            UnhookWindowsHookEx(ms);
        }) { IsBackground = true, Name = "input-lock" };
        thread.Start();
    }

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint threadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetThreadDesktop(IntPtr desktop);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetUserObjectInformation(IntPtr obj, int index, [Out] char[] info, int length, out int needed);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);
}
