using System.Runtime.InteropServices;
using QLPM.Core.Protocol;

namespace QLPM.Core.Agent;

public interface IInputInjector
{
    /// <summary>Phát một sự kiện (đã được kiểm tra hợp lệ). Trả false nếu sự kiện bị bỏ.</summary>
    bool Inject(InputEvent e);

    /// <summary>Nhả mọi phím/nút đang giữ (khi kết thúc phiên, tránh kẹt Ctrl/Shift/chuột).</summary>
    void ReleaseAll();
}

/// <summary>Kiểm tra sự kiện input từ mạng trước khi phát vào máy.</summary>
public static class InputValidation
{
    public static bool IsValid(InputEvent e) => e.Kind switch
    {
        InputKinds.Move => e.X is >= 0 and <= 65535 && e.Y is >= 0 and <= 65535,
        InputKinds.Button => e.Button is >= 0 and <= 2,
        InputKinds.Wheel => e.Delta is >= -1200 and <= 1200 && e.Delta != 0,
        InputKinds.Key => e.Vk is >= 1 and <= 254,
        _ => false,
    };
}

/// <summary>
/// Phát input bằng SendInput trong phiên của học sinh. Giới hạn của Windows (UIPI): tiến trình quyền thường
/// không gửi input được vào cửa sổ chạy quyền admin, và không chạm được secure desktop (UAC, Ctrl+Alt+Del).
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class Win32InputInjector : IInputInjector
{
    private readonly object _lock = new();
    private readonly HashSet<int> _keysDown = [];
    private readonly HashSet<int> _buttonsDown = [];

    public bool Inject(InputEvent e)
    {
        if (!InputValidation.IsValid(e)) return false;
        lock (_lock)
        {
            var input = e.Kind switch
            {
                InputKinds.Move => Mouse(MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK, e.X, e.Y, 0),
                InputKinds.Button => Mouse(ButtonFlag(e.Button, e.Down), 0, 0, 0),
                InputKinds.Wheel => Mouse(MOUSEEVENTF_WHEEL, 0, 0, e.Delta),
                _ => Key(e.Vk, e.Down),
            };
            if (e.Kind == InputKinds.Button) Track(_buttonsDown, e.Button, e.Down);
            if (e.Kind == InputKinds.Key) Track(_keysDown, e.Vk, e.Down);
            return SendInput(1, [input], Marshal.SizeOf<INPUT>()) == 1;
        }
    }

    public void ReleaseAll()
    {
        lock (_lock)
        {
            var inputs = _keysDown.Select(vk => Key(vk, false))
                .Concat(_buttonsDown.Select(b => Mouse(ButtonFlag(b, false), 0, 0, 0))).ToArray();
            _keysDown.Clear();
            _buttonsDown.Clear();
            if (inputs.Length > 0) SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        }
    }

    private static void Track(HashSet<int> set, int value, bool down)
    {
        if (down) set.Add(value); else set.Remove(value);
    }

    private static uint ButtonFlag(int button, bool down) => (button, down) switch
    {
        (0, true) => MOUSEEVENTF_LEFTDOWN, (0, false) => MOUSEEVENTF_LEFTUP,
        (1, true) => MOUSEEVENTF_RIGHTDOWN, (1, false) => MOUSEEVENTF_RIGHTUP,
        (_, true) => MOUSEEVENTF_MIDDLEDOWN, _ => MOUSEEVENTF_MIDDLEUP,
    };

    private static INPUT Mouse(uint flags, int x, int y, int data) => new()
    {
        type = INPUT_MOUSE,
        u = new InputUnion { mi = new MOUSEINPUT { dx = x, dy = y, mouseData = data, dwFlags = flags } },
    };

    // Phím thuộc nhóm "extended" phải có cờ này, nếu không mũi tên/Insert/Delete… sẽ thành phím số bên phải.
    private static readonly HashSet<int> ExtendedKeys =
    [
        0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, // PgUp PgDn End Home ←↑→↓
        0x2D, 0x2E, 0x5B, 0x5C, 0x5D, 0x6F, 0x90,       // Insert Delete LWin RWin Apps Divide NumLock
        0xA3, 0xA5, 0x2C,                               // RCtrl RAlt PrintScreen
    ];

    private static INPUT Key(int vk, bool down)
    {
        uint flags = down ? 0u : KEYEVENTF_KEYUP;
        if (ExtendedKeys.Contains(vk)) flags |= KEYEVENTF_EXTENDEDKEY;
        return new INPUT
        {
            type = INPUT_KEYBOARD,
            u = new InputUnion { ki = new KEYBDINPUT { wVk = (ushort)vk, wScan = (ushort)MapVirtualKey((uint)vk, 0), dwFlags = flags } },
        };
    }

    private const uint INPUT_MOUSE = 0, INPUT_KEYBOARD = 1;
    private const uint MOUSEEVENTF_MOVE = 0x1, MOUSEEVENTF_LEFTDOWN = 0x2, MOUSEEVENTF_LEFTUP = 0x4,
        MOUSEEVENTF_RIGHTDOWN = 0x8, MOUSEEVENTF_RIGHTUP = 0x10, MOUSEEVENTF_MIDDLEDOWN = 0x20, MOUSEEVENTF_MIDDLEUP = 0x40,
        MOUSEEVENTF_WHEEL = 0x800, MOUSEEVENTF_VIRTUALDESK = 0x4000, MOUSEEVENTF_ABSOLUTE = 0x8000;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x1, KEYEVENTF_KEYUP = 0x2;

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint type; public InputUnion u; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT { public int dx, dy, mouseData; public uint dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);
}
