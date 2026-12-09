using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using QLPM.Core.Admin;

namespace QLPM.Helper;

/// <summary>Registry thật cho <see cref="ExamSessionPolicy"/>: HKU\&lt;SID HS&gt; (hồ sơ đang nạp vì HS đang đăng nhập) và HKLM.</summary>
public sealed class Win32PolicyRegistry : IPolicyRegistry
{
    public string? ActiveUserSid()
    {
        uint? session = SessionProcess.ActiveUserSession();
        if (session is null) return null;
        if (!WTSQueryUserToken(session.Value, out var token)) return null;
        try
        {
            using var identity = new System.Security.Principal.WindowsIdentity(token);
            return identity.User?.Value;
        }
        finally { CloseHandle(token); }
    }

    public int? Get(string? sid, PolicyValue value)
    {
        using var key = Root(sid).OpenSubKey(Path(sid, value));
        return key?.GetValue(value.Name) is int v ? v : null;
    }

    public void Set(string? sid, PolicyValue value, int? data)
    {
        if (data is null)
        {
            using var existing = Root(sid).OpenSubKey(Path(sid, value), writable: true);
            existing?.DeleteValue(value.Name, throwOnMissingValue: false);
            return;
        }
        using var key = Root(sid).CreateSubKey(Path(sid, value), writable: true);
        key.SetValue(value.Name, data.Value, RegistryValueKind.DWord);
    }

    private static RegistryKey Root(string? sid) => sid is null ? Registry.LocalMachine : Registry.Users;

    /// <summary>HKU\&lt;SID&gt;\... (hồ sơ HS đang nạp vì HS đang đăng nhập) hoặc HKLM\...</summary>
    private static string Path(string? sid, PolicyValue value) => sid is null ? value.Key : sid + "\\" + value.Key;

    [DllImport("wtsapi32.dll", SetLastError = true)] private static extern bool WTSQueryUserToken(uint session, out IntPtr token);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}
