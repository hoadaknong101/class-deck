using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using QLPM.Core.Admin;

namespace QLPM.Helper;

/// <summary>
/// Gửi Ctrl+Alt+Del (SAS) tới phiên console như khi bấm trên bàn phím thật. Windows chỉ cho dịch vụ làm việc này khi
/// chính sách SoftwareSASGeneration cho phép (1 = dịch vụ, 3 = dịch vụ và Ease of Access). Bộ cài QLPM Học sinh đặt 1.
/// </summary>
public static class SecureAttention
{
    private const string PolicyKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";

    public static bool PolicyAllows()
    {
        using var key = Registry.LocalMachine.OpenSubKey(PolicyKey);
        return key?.GetValue("SoftwareSASGeneration") is int v && (v & 1) == 1;
    }

    /// <returns>Mã lỗi, null nếu đã gửi.</returns>
    public static string? Send()
    {
        if (!PolicyAllows()) return "sas-disabled-by-policy";
        // Dịch vụ gọi SendSAS khi đang mạo danh một token thì SAS đi tới phiên của token đó (tài liệu SendSAS).
        // Ưu tiên token của chính người dùng đang ngồi máy (cách Microsoft mô tả); chưa ai đăng nhập (màn hình đăng nhập)
        // thì mạo danh SYSTEM đã gắn phiên console.
        IntPtr token = IntPtr.Zero, impersonation = IntPtr.Zero;
        try
        {
            uint? user = SessionProcess.ActiveUserSession();
            if (user is not null && WTSQueryUserToken(user.Value, out token))
            {
                if (!DuplicateTokenEx(token, 0x02000000, IntPtr.Zero, 2 /*SecurityImpersonation*/, 2 /*TokenImpersonation*/, out impersonation))
                    throw new Win32Exception();
            }
            else
            {
                uint? session = ConsoleSession();
                if (session is null) return "no-console-session";
                if (!OpenProcessToken(Process.GetCurrentProcess().Handle, 0xF01FF, out token)) throw new Win32Exception();
                if (!DuplicateTokenEx(token, 0x02000000, IntPtr.Zero, 2, 2, out impersonation)) throw new Win32Exception();
                uint s = session.Value;
                if (!SetTokenInformation(impersonation, 12 /*TokenSessionId*/, ref s, sizeof(uint))) throw new Win32Exception();
            }
            if (!SetThreadToken(IntPtr.Zero, impersonation)) throw new Win32Exception();
            try { SendSAS(false); }
            finally { RevertToSelf(); }
            return null;
        }
        catch (Win32Exception ex)
        {
            return "sas-error-" + ex.NativeErrorCode;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return "sas-not-available";
        }
        finally
        {
            if (impersonation != IntPtr.Zero) CloseHandle(impersonation);
            if (token != IntPtr.Zero) CloseHandle(token);
        }
    }

    private static uint? ConsoleSession()
    {
        uint s = WTSGetActiveConsoleSessionId();
        return s == 0xFFFFFFFF ? null : s;
    }

    [DllImport("sas.dll")] private static extern void SendSAS(bool asUser);
    [DllImport("wtsapi32.dll", SetLastError = true)] private static extern bool WTSQueryUserToken(uint session, out IntPtr token);
    [DllImport("kernel32.dll")] private static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attributes, int level, int type, out IntPtr newToken);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool SetTokenInformation(IntPtr token, int infoClass, ref uint info, int length);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool SetThreadToken(IntPtr thread, IntPtr token);
    [DllImport("advapi32.dll")] private static extern bool RevertToSelf();
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}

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
