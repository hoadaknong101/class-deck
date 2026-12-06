using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace QLPM.Agent;

/// <summary>
/// Khóa màn hình theo lệnh GV: phủ một cửa sổ đen lên mọi màn hình và nuốt toàn bộ chuột/bàn phím
/// bằng hook mức thấp (WH_KEYBOARD_LL / WH_MOUSE_LL).
/// Giới hạn: Ctrl+Alt+Del (Secure Attention Sequence) không chặn được từ chế độ người dùng; học sinh vẫn
/// mở được màn hình bảo mật (khóa máy, đăng xuất, Task Manager). Agent tự mở khóa khi mất kết nối GV.
/// Cũng dùng để chiếu màn hình GV: màn hình chính hiện ảnh (<see cref="SetImage"/>); nếu không khóa input thì
/// lớp phủ không "luôn trên cùng", học sinh vẫn Alt+Tab sang việc khác được.
/// </summary>
internal sealed class BlankScreen : IDisposable
{
    private readonly List<BlankForm> _forms = [];
    private readonly System.Windows.Forms.Timer _reassert = new() { Interval = 500 };
    private readonly NativeHooks.HookProc _keyboardProc;
    private readonly NativeHooks.HookProc _mouseProc;
    private IntPtr _keyboardHook, _mouseHook;
    private string _text = "";
    private bool _lockInput = true;
    private Image? _image;

    public BlankScreen()
    {
        _keyboardProc = (code, w, l) => code >= 0 && Active && _lockInput ? 1 : NativeHooks.CallNextHookEx(IntPtr.Zero, code, w, l);
        _mouseProc = (code, w, l) => code >= 0 && Active && _lockInput ? 1 : NativeHooks.CallNextHookEx(IntPtr.Zero, code, w, l);
        _reassert.Tick += (_, _) => BringToTop();
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
    }

    public bool Active { get; private set; }

    /// <summary>Cửa sổ phải luôn nằm trên lớp khóa (chỉ báo "GV đang xem").</summary>
    public Form? KeepAbove { get; set; }

    /// <summary>Gọi trên luồng UI.</summary>
    public void Show(string text, bool lockInput = true)
    {
        _text = text;
        _lockInput = lockInput;
        Active = true;
        RebuildForms();
        if (lockInput)
        {
            InstallHooks();
            _reassert.Start();
        }
        else
        {
            _reassert.Stop();
            RemoveHooks();
        }
    }

    /// <summary>Hiện ảnh trên màn hình chính (chiếu màn hình). Lớp phủ giữ ảnh; ảnh cũ được giải phóng.</summary>
    public void SetImage(Image image)
    {
        var old = _image;
        _image = image;
        foreach (var f in _forms) if (f.IsPrimary) f.SetImage(image);
        old?.Dispose();
    }

    /// <summary>Gọi trên luồng UI.</summary>
    public void Hide()
    {
        Active = false;
        _reassert.Stop();
        RemoveHooks();
        CloseForms();
        _image?.Dispose();
        _image = null;
    }

    private void OnDisplayChanged(object? sender, EventArgs e)
    {
        // SystemEvents gọi trên luồng UI đã tạo ra nó (luồng chính STA).
        if (Active) RebuildForms();
    }

    private void RebuildForms()
    {
        CloseForms();
        foreach (var screen in Screen.AllScreens)
        {
            var form = new BlankForm(_text, screen.Bounds, screen.Primary, _lockInput);
            if (screen.Primary && _image is not null) form.SetImage(_image);
            form.Show();
            NativeShow.Force(form, NativeShow.SW_SHOW);
            _forms.Add(form);
        }
        BringToTop();
    }

    private void CloseForms()
    {
        foreach (var f in _forms) f.CloseForReal();
        _forms.Clear();
    }

    private void BringToTop()
    {
        // Cửa sổ "luôn trên cùng" khác (Task Manager…) có thể đè lên: đẩy lại định kỳ.
        foreach (var f in _forms)
        {
            if (f.IsDisposed) continue;
            NativeHooks.SetWindowPos(f.Handle, NativeHooks.HWND_TOPMOST, 0, 0, 0, 0,
                NativeHooks.SWP_NOMOVE | NativeHooks.SWP_NOSIZE | NativeHooks.SWP_SHOWWINDOW);
        }
        if (KeepAbove is { IsDisposed: false, Visible: true } above)
            NativeHooks.SetWindowPos(above.Handle, NativeHooks.HWND_TOPMOST, 0, 0, 0, 0,
                NativeHooks.SWP_NOMOVE | NativeHooks.SWP_NOSIZE | NativeHooks.SWP_NOACTIVATE);
        var primary = _forms.FirstOrDefault(f => f.IsPrimary) ?? _forms.FirstOrDefault();
        if (primary is not null && !primary.IsDisposed) NativeHooks.SetForegroundWindow(primary.Handle);
    }

    private void InstallHooks()
    {
        var module = NativeHooks.GetModuleHandle(null);
        if (_keyboardHook == IntPtr.Zero)
            _keyboardHook = NativeHooks.SetWindowsHookEx(NativeHooks.WH_KEYBOARD_LL, _keyboardProc, module, 0);
        if (_mouseHook == IntPtr.Zero)
            _mouseHook = NativeHooks.SetWindowsHookEx(NativeHooks.WH_MOUSE_LL, _mouseProc, module, 0);
        if (_keyboardHook == IntPtr.Zero || _mouseHook == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Không cài được hook chặn bàn phím/chuột.");
    }

    private void RemoveHooks()
    {
        if (_keyboardHook != IntPtr.Zero) { NativeHooks.UnhookWindowsHookEx(_keyboardHook); _keyboardHook = IntPtr.Zero; }
        if (_mouseHook != IntPtr.Zero) { NativeHooks.UnhookWindowsHookEx(_mouseHook); _mouseHook = IntPtr.Zero; }
    }

    public void Dispose()
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        Hide();
        _reassert.Dispose();
    }

    private sealed class BlankForm : Form
    {
        private const int WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80;
        private readonly bool _topmost;
        private readonly Label _label;
        private readonly PictureBox _picture;
        private bool _allowClose;

        public BlankForm(string text, Rectangle bounds, bool primary, bool topmost)
        {
            IsPrimary = primary;
            _topmost = topmost;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = !topmost; // chiếu không khóa: học sinh Alt+Tab quay lại được
            Text = "QLPM — màn hình giáo viên";
            Icon = AppIcon.Window;
            TopMost = topmost;
            StartPosition = FormStartPosition.Manual;
            Bounds = bounds;
            BackColor = Color.FromArgb(16, 24, 40);
            if (topmost) Cursor.Hide();
            _picture = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Black, Visible = false };
            _label = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 28f, FontStyle.Bold),
                Text = text,
            };
            Controls.Add(_picture);
            Controls.Add(_label);
        }

        public void SetImage(Image image)
        {
            _picture.Image = image;
            _picture.Visible = true;
            _label.Visible = false;
        }

        public bool IsPrimary { get; }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                if (_topmost) cp.ExStyle |= WS_EX_TOPMOST | WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        public void CloseForReal()
        {
            _allowClose = true;
            if (_topmost) Cursor.Show();
            _picture.Image = null; // ảnh do BlankScreen sở hữu
            Close();
            Dispose();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_allowClose) e.Cancel = true;
            base.OnFormClosing(e);
        }
    }
}

internal static class NativeHooks
{
    public const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14;
    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;

    public delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);
}
