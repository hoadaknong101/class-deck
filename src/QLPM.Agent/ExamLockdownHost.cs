using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using QLPM.Core.Agent;
using QLPM.Core.Classroom;

namespace QLPM.Agent;

/// <summary>
/// Chế độ thi nghiêm ngặt trên máy HS (phần Windows): hook bàn phím chặn phím thoát, che màn hình phụ, nhịp 1 giây gọi
/// <see cref="ExamGuard"/> (đóng ứng dụng cấm, kéo cửa sổ thi lên, báo GV). Tạo khi mở bài thi có Lockdown,
/// Dispose khi nộp bài / GV thu bài.
/// <para>
/// Giới hạn: Ctrl+Alt+Del và Win+L do Windows xử lý trước mọi hook, không chặn được (HS vào màn hình bảo mật thì
/// cửa sổ thi mất focus và GV được báo). Ứng dụng chạy quyền admin không đóng được từ phiên HS (báo "không đóng được").
/// </para>
/// </summary>
internal sealed class ExamLockdownHost : IDisposable
{
    private readonly ExamLockdown _lockdown;
    private readonly ExamGuard _guard;
    private readonly System.Windows.Window _window;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    private readonly NativeHooks.HookProc _keyboardProc;
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    private readonly List<CoverForm> _covers = [];
    private readonly ILogger _log;
    private IntPtr _keyboardHook;
    private bool _disposed;

    public ExamLockdownHost(AgentClient client, QuizSession session, System.Windows.Window window, ILogger log)
    {
        _log = log;
        _lockdown = session.Args.Lockdown!;
        _window = window;
        _keyboardProc = OnKey;
        var platform = new WindowsExamPlatform(this, client);
        _guard = new ExamGuard(session.Args.Id, _lockdown, platform, client.ReportExamEvent, log);
        _timer.Tick += (_, _) => _guard.Tick();
    }

    public void Start()
    {
        bool keys = !_lockdown.BlockKeys || InstallHook();
        if (_lockdown.CoverOtherScreens) CoverOtherScreens();
        _guard.Start(keys, _covers.Count);
        _timer.Start();
    }

    private bool InstallHook()
    {
        _keyboardHook = NativeHooks.SetWindowsHookEx(NativeHooks.WH_KEYBOARD_LL, _keyboardProc, NativeHooks.GetModuleHandle(null), 0);
        if (_keyboardHook == IntPtr.Zero)
            _log.LogWarning(new Win32Exception(Marshal.GetLastWin32Error()), "Thi nghiêm ngặt: không cài được hook bàn phím.");
        return _keyboardHook != IntPtr.Zero;
    }

    // ── Hook bàn phím: phải trả lời thật nhanh; báo GV qua Post để không làm chậm hàng đợi phím của cả máy ──
    private const int VK_TAB = 0x09, VK_ESCAPE = 0x1B, VK_F4 = 0x73, VK_SNAPSHOT = 0x2C, VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_APPS = 0x5D;
    private const int VK_CONTROL = 0x11, VK_SHIFT = 0x10;
    private const int LLKHF_ALTDOWN = 0x20;
    private const int WM_KEYDOWN = 0x100, WM_SYSKEYDOWN = 0x104;

    [StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct KbdLlHookStruct { public int VkCode, ScanCode, Flags, Time; public IntPtr ExtraInfo; }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);

    private IntPtr OnKey(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && !_disposed)
        {
            var k = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
            bool alt = (k.Flags & LLKHF_ALTDOWN) != 0;
            bool ctrl = GetAsyncKeyState(VK_CONTROL) < 0;
            bool shift = GetAsyncKeyState(VK_SHIFT) < 0;
            string? combo = k.VkCode switch
            {
                VK_LWIN or VK_RWIN => "Win",
                VK_APPS => "Menu",
                VK_SNAPSHOT => "PrintScreen",
                VK_TAB when alt => "Alt+Tab",
                VK_ESCAPE when alt => "Alt+Esc",
                VK_ESCAPE when ctrl && shift => "Ctrl+Shift+Esc",
                VK_ESCAPE when ctrl => "Ctrl+Esc",
                VK_F4 when alt => "Alt+F4",
                _ => null,
            };
            if (combo is not null)
            {
                int msg = (int)wParam;
                if (msg is WM_KEYDOWN or WM_SYSKEYDOWN) Post(() => _guard.KeyBlocked(combo));
                return 1; // nuốt cả nhấn lẫn nhả
            }
        }
        return NativeHooks.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private void Post(Action action)
    {
        if (_ui is null) ThreadPool.QueueUserWorkItem(_ => action());
        else _ui.Post(_ => action(), null);
    }

    // ── Màn hình phụ: che bằng cửa sổ tối luôn trên cùng ──
    private void CoverOtherScreens()
    {
        foreach (var screen in Screen.AllScreens.Where(s => !s.Primary))
        {
            var form = new CoverForm(screen.Bounds);
            form.Show();
            _covers.Add(form);
        }
    }

    internal void Refocus()
    {
        if (_disposed) return;
        foreach (var c in _covers.Where(c => !c.IsDisposed))
            NativeHooks.SetWindowPos(c.Handle, NativeHooks.HWND_TOPMOST, 0, 0, 0, 0,
                NativeHooks.SWP_NOMOVE | NativeHooks.SWP_NOSIZE | NativeHooks.SWP_NOACTIVATE);
        if (_window.WindowState == System.Windows.WindowState.Minimized) _window.WindowState = System.Windows.WindowState.Maximized;
        _window.Topmost = false;
        _window.Topmost = true;
        _window.Activate();
        var handle = new System.Windows.Interop.WindowInteropHelper(_window).Handle;
        if (handle != IntPtr.Zero) NativeHooks.SetForegroundWindow(handle);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Dispose();
        if (_keyboardHook != IntPtr.Zero) { NativeHooks.UnhookWindowsHookEx(_keyboardHook); _keyboardHook = IntPtr.Zero; }
        foreach (var c in _covers) c.CloseForReal();
        _covers.Clear();
        _guard.Stop();
    }

    private sealed class CoverForm : Form
    {
        private bool _allowClose;

        public CoverForm(Rectangle bounds)
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Bounds = bounds;
            BackColor = Color.FromArgb(16, 24, 40);
            Text = "QLPM — đang thi";
            Controls.Add(new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 24f, FontStyle.Bold),
                Text = "🔒 Đang thi\nHãy làm bài trên màn hình chính.",
            });
        }

        protected override bool ShowWithoutActivation => true;

        public void CloseForReal()
        {
            _allowClose = true;
            Close();
            Dispose();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_allowClose) e.Cancel = true;
            base.OnFormClosing(e);
        }
    }

    /// <summary>Phần Windows của ExamGuard: tiến trình trong phiên HS, cửa sổ trên cùng, clipboard, môi trường.</summary>
    private sealed class WindowsExamPlatform(ExamLockdownHost host, AgentClient client) : IExamPlatform
    {
        private static readonly int OwnPid = System.Environment.ProcessId;
        private static readonly int OwnSession = Process.GetCurrentProcess().SessionId;

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        public IReadOnlyList<ExamProcess> Processes()
        {
            var list = new List<ExamProcess>();
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                {
                    try
                    {
                        if (p.Id != OwnPid && p.SessionId == OwnSession) list.Add(new ExamProcess(p.Id, p.ProcessName));
                    }
                    catch (InvalidOperationException) { } // đã thoát
                }
            }
            return list;
        }

        public bool TryClose(ExamProcess process)
        {
            try
            {
                using var p = Process.GetProcessById(process.Id);
                if (!string.Equals(p.ProcessName, process.Name, StringComparison.OrdinalIgnoreCase)) return false; // pid đã bị dùng lại
                p.Kill();
                return true;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
            {
                return false;
            }
        }

        public bool OnSecureDesktop() => InputDesktop.IsSecure(InputDesktop.CurrentName());

        public string? ForegroundOutsider()
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return null;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || pid == OwnPid) return null;
            try
            {
                using var p = Process.GetProcessById((int)pid);
                return p.ProcessName;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return "pid " + pid; }
        }

        public void Refocus() => host.Refocus();

        public void ClearClipboard()
        {
            try { Clipboard.Clear(); }
            catch (ExternalException) { } // ứng dụng khác đang giữ clipboard: lần sau
        }

        public ExamEnvironment Environment() => new(ExamChecks.ReadVirtualMachine(), SystemInformation.TerminalServerSession,
            Screen.AllScreens.Length, client.HelperAvailable);
    }
}
