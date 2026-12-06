using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using QLPM.Core.Admin;

namespace QLPM.Helper;

/// <summary>
/// Áp lọc web thật: policy trình duyệt trong HKLM\SOFTWARE\Policies (Chrome, Edge, Firefox) + luật Windows Firewall.
/// QLPM coi các danh sách URLBlocklist/URLAllowlist là của mình: gỡ chính sách sẽ xóa các danh sách này.
/// Trình duyệt Chromium tự đọc lại policy khi registry đổi (vài giây); Firefox chỉ đọc khi khởi động lại.
/// </summary>
public sealed class Win32WebPolicyBackend(ILogger<Win32WebPolicyBackend> log) : IWebPolicyBackend
{
    private const string FirewallRule4 = "QLPM-WebBlock", FirewallRule6 = "QLPM-WebBlock6";
    private const string MarkerKey = @"SOFTWARE\QLPM\WebPolicy";
    private static readonly string[] ChromiumKeys = [@"SOFTWARE\Policies\Google\Chrome", @"SOFTWARE\Policies\Microsoft\Edge"];
    private const string FirefoxKey = @"SOFTWARE\Policies\Mozilla\Firefox";

    // Mọi địa chỉ IPv4 công cộng: phần bù của 10/8, 127/8, 169.254/16, 172.16/12, 192.168/16, 0/8 và multicast trở lên.
    private const string PublicIPv4 =
        "1.0.0.0-9.255.255.255,11.0.0.0-126.255.255.255,128.0.0.0-169.253.255.255,169.255.0.0-172.15.255.255," +
        "172.32.0.0-192.167.255.255,192.169.0.0-223.255.255.255";

    public void Apply(BrowserPolicy policy)
    {
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using (var marker = hklm.CreateSubKey(MarkerKey)) marker.SetValue("Active", 1, RegistryValueKind.DWord);

        foreach (var path in ChromiumKeys)
        {
            using var key = hklm.CreateSubKey(path);
            WriteList(key, "URLBlocklist", policy.Blocklist);
            WriteList(key, "URLAllowlist", policy.Allowlist);
            key.SetValue("DnsOverHttpsMode", "off", RegistryValueKind.String); // không cho DoH vượt lọc
        }

        using (var ff = hklm.CreateSubKey(FirefoxKey))
        {
            using (var filter = ff.CreateSubKey("WebsiteFilter"))
            {
                WriteList(filter, "Block", policy.Blocklist.Select(ToFirefoxPattern).ToList());
                WriteList(filter, "Exceptions", policy.Allowlist.Where(d => !d.Contains("://")).Select(ToFirefoxPattern).ToList());
            }
            using var doh = ff.CreateSubKey("DNSOverHTTPS");
            doh.SetValue("Enabled", 0, RegistryValueKind.DWord);
            doh.SetValue("Locked", 1, RegistryValueKind.DWord);
        }

        if (policy.BlockInternetFirewall)
        {
            Netsh("advfirewall", "firewall", "add", "rule", "name=" + FirewallRule4, "dir=out", "action=block", "enable=yes", "profile=any", "remoteip=" + PublicIPv4);
            Netsh("advfirewall", "firewall", "add", "rule", "name=" + FirewallRule6, "dir=out", "action=block", "enable=yes", "profile=any", "remoteip=2000::/3");
        }
    }

    public void Clear()
    {
        Netsh("advfirewall", "firewall", "delete", "rule", "name=" + FirewallRule4);
        Netsh("advfirewall", "firewall", "delete", "rule", "name=" + FirewallRule6);

        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        bool ours = hklm.OpenSubKey(MarkerKey) is { } m && (m.GetValue("Active") as int? ?? 0) == 1;
        foreach (var path in ChromiumKeys)
        {
            hklm.DeleteSubKeyTree(path + @"\URLBlocklist", throwOnMissingSubKey: false);
            hklm.DeleteSubKeyTree(path + @"\URLAllowlist", throwOnMissingSubKey: false);
            if (ours) using (var key = hklm.OpenSubKey(path, writable: true)) key?.DeleteValue("DnsOverHttpsMode", throwOnMissingValue: false);
        }
        hklm.DeleteSubKeyTree(FirefoxKey + @"\WebsiteFilter", throwOnMissingSubKey: false);
        if (ours) hklm.DeleteSubKeyTree(FirefoxKey + @"\DNSOverHTTPS", throwOnMissingSubKey: false);
        hklm.DeleteSubKeyTree(MarkerKey, throwOnMissingSubKey: false);
    }

    private static string ToFirefoxPattern(string entry) => entry switch
    {
        "*" => "<all_urls>",
        _ when entry.Contains("://") => entry,
        _ => $"*://*.{entry}/*",
    };

    private static void WriteList(RegistryKey parent, string name, IReadOnlyList<string> items)
    {
        parent.DeleteSubKeyTree(name, throwOnMissingSubKey: false);
        if (items.Count == 0) return;
        using var list = parent.CreateSubKey(name);
        for (int i = 0; i < items.Count; i++) list.SetValue((i + 1).ToString(), items[i], RegistryValueKind.String);
    }

    private void Netsh(params string[] args)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string output = p.StandardOutput.ReadToEnd();
        p.WaitForExit(15_000);
        if (p.ExitCode != 0 && args.Contains("add")) log.LogWarning("netsh {Args} lỗi {Code}: {Output}", string.Join(' ', args), p.ExitCode, output.Trim());
    }
}

/// <summary>Tắt máy / khởi động lại / đăng xuất người dùng đang ngồi máy.</summary>
public sealed class Win32Power(ILogger<Win32Power> log)
{
    public object Execute(PowerArgs args)
    {
        string message = string.IsNullOrWhiteSpace(args.Message)
            ? args.Action switch
            {
                PowerActions.Restart => "Giáo viên khởi động lại máy. Hãy lưu bài ngay.",
                _ => "Giáo viên tắt máy. Hãy lưu bài ngay.",
            }
            : args.Message.Trim();

        switch (args.Action)
        {
            case PowerActions.Shutdown:
            case PowerActions.Restart:
                RunShutdown(args.Action == PowerActions.Restart ? "/r" : "/s", "/t", args.DelaySeconds.ToString(), "/c", message, "/d", "p:0:0");
                return new { action = args.Action, delaySeconds = args.DelaySeconds };
            case PowerActions.Cancel:
                RunShutdown("/a");
                return new { action = args.Action };
            case PowerActions.Logoff:
                uint session = WTSGetActiveConsoleSessionId();
                if (session == 0xFFFFFFFF) return new { action = args.Action, loggedOff = false, reason = "no-console-session" };
                bool ok = WTSLogoffSession(IntPtr.Zero, (int)session, false);
                log.LogInformation("Đăng xuất phiên {Session}: {Ok}", session, ok);
                return new { action = args.Action, loggedOff = ok, session };
            default:
                throw new ArgumentOutOfRangeException(nameof(args));
        }
    }

    private void RunShutdown(params string[] args)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string err = p.StandardError.ReadToEnd();
        p.WaitForExit(15_000);
        log.LogInformation("shutdown {Args} → {Code} {Err}", string.Join(' ', args), p.ExitCode, err.Trim());
        // 1116 = không có lệnh tắt máy nào để hủy: coi như thành công.
        if (p.ExitCode != 0 && p.ExitCode != 1116) throw new InvalidOperationException($"shutdown.exe lỗi {p.ExitCode}: {err.Trim()}");
    }

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSLogoffSession(IntPtr server, int sessionId, bool wait);
}

/// <summary>Đọc/đổi cấu hình IPv4 bằng System.Net.NetworkInformation + netsh (theo chỉ số card, tránh lỗi tên có dấu cách).</summary>
public sealed class Win32NetworkBackend(ILogger<Win32NetworkBackend> log) : INetworkBackend
{
    public NetSnapshot? Snapshot(string? mac)
    {
        string? wanted = mac?.Replace(":", "").Replace("-", "").ToUpperInvariant();
        var candidates = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up && n.Supports(System.Net.NetworkInformation.NetworkInterfaceComponent.IPv4));
        var ni = wanted is not null
            ? candidates.FirstOrDefault(n => n.GetPhysicalAddress().ToString() == wanted)
            : candidates.FirstOrDefault(n => n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork));
        if (ni is null) return null;

        var props = ni.GetIPProperties();
        var v4 = props.GetIPv4Properties();
        var unicast = props.UnicastAddresses.FirstOrDefault(u => u.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
        var gateway = props.GatewayAddresses.FirstOrDefault(g => g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{ni.Id}");
        bool dnsStatic = !string.IsNullOrWhiteSpace(key?.GetValue("NameServer") as string);
        return new NetSnapshot(ni.Name, v4.Index, v4.IsDhcpEnabled, unicast?.Address.ToString(), unicast?.PrefixLength ?? 24,
            gateway?.Address.ToString(), !dnsStatic,
            props.DnsAddresses.Where(d => d.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork).Select(d => d.ToString()).ToList());
    }

    public void Apply(NetSnapshot adapter, NetConfigArgs args)
    {
        string name = "name=" + adapter.InterfaceIndex;
        switch (args.IpMode)
        {
            case AddressModes.Dhcp:
                Netsh("interface", "ipv4", "set", "address", name, "source=dhcp");
                break;
            case AddressModes.Static:
                Netsh("interface", "ipv4", "set", "address", name, "source=static", "address=" + args.Address,
                    "mask=" + NetConfigArgs.PrefixToMask(args.PrefixLength), "gateway=" + (args.Gateway ?? "none"));
                break;
        }
        switch (args.DnsMode)
        {
            case AddressModes.Dhcp:
                Netsh("interface", "ipv4", "set", "dnsservers", name, "source=dhcp");
                break;
            case AddressModes.Static:
                var dns = args.Dns ?? [];
                Netsh("interface", "ipv4", "set", "dnsservers", name, "source=static", "address=" + dns[0], "register=primary", "validate=no");
                for (int i = 1; i < dns.Count; i++)
                    Netsh("interface", "ipv4", "add", "dnsservers", name, "address=" + dns[i], "index=" + (i + 1), "validate=no");
                break;
        }
    }

    public void Restore(NetSnapshot s)
    {
        var args = new NetConfigArgs(
            s.Dhcp ? AddressModes.Dhcp : AddressModes.Static, s.Address, s.PrefixLength, s.Gateway,
            s.DnsDhcp || s.Dns.Count == 0 ? AddressModes.Dhcp : AddressModes.Static, s.Dns.Take(4).ToList());
        Apply(s, args);
    }

    private void Netsh(params string[] args)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string output = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit(30_000);
        log.LogInformation("netsh {Args} → {Code} {Output}", string.Join(' ', args), p.ExitCode, output);
        if (p.ExitCode != 0) throw new InvalidOperationException($"netsh lỗi {p.ExitCode}: {output}");
    }
}

/// <summary>Cài gói thật: thư mục khóa ACL, WinVerifyTrust, chạy tiến trình im lặng dưới SYSTEM.</summary>
public sealed class Win32PackageBackend(InputProxyManager proxies, ILogger<Win32PackageBackend> log) : IPackageBackend
{
    public IDisposable? BeginInteractive(string holder, bool lockLocalInput) => proxies.HoldWhile(holder, lockLocalInput);

    public void CreateSecureDirectory(string path)
    {
        var security = new System.Security.AccessControl.DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in new[] { System.Security.Principal.WellKnownSidType.LocalSystemSid, System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid })
        {
            security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                new System.Security.Principal.SecurityIdentifier(sid, null),
                System.Security.AccessControl.FileSystemRights.FullControl,
                System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
                System.Security.AccessControl.PropagationFlags.None,
                System.Security.AccessControl.AccessControlType.Allow));
        }
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        new DirectoryInfo(path).Create(security);
    }

    public string? VerifySignature(string path, out string? signer)
    {
        signer = null;
        var fileInfo = new WINTRUST_FILE_INFO { cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(), pcwszFilePath = path };
        IntPtr pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        try
        {
            Marshal.StructureToPtr(fileInfo, pFile, false);
            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = 2,             // WTD_UI_NONE
                fdwRevocationChecks = 0,    // WTD_REVOKE_NONE: phòng máy có thể không ra Internet
                dwUnionChoice = 1,          // WTD_CHOICE_FILE
                pFile = pFile,
                dwProvFlags = 0x1000,       // WTD_CACHE_ONLY_URL_RETRIEVAL
            };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
            int result = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            if (result != 0)
            {
                return unchecked((uint)result) switch
                {
                    0x800B0100 => "no-signature",   // TRUST_E_NOSIGNATURE
                    0x80096010 => "bad-digest",     // TRUST_E_BAD_DIGEST
                    0x800B0109 => "untrusted-root", // CERT_E_UNTRUSTEDROOT
                    0x800B0101 => "expired",        // CERT_E_EXPIRED
                    0x800B0111 => "explicit-distrust",
                    _ => $"0x{result:X8}",
                };
            }
        }
        finally
        {
            Marshal.DestroyStructure<WINTRUST_FILE_INFO>(pFile);
            Marshal.FreeHGlobal(pFile);
        }
        try
        {
#pragma warning disable SYSLIB0057
            using var cert = new System.Security.Cryptography.X509Certificates.X509Certificate2(
                System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            signer = cert.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.SimpleName, false);
        }
        catch (System.Security.Cryptography.CryptographicException) { }
        return null;
    }

    public async Task<int> RunAsync(string fileName, string arguments, TimeSpan timeout, bool interactive, CancellationToken ct)
    {
        if (interactive)
        {
            uint session = SessionProcess.ActiveUserSession() ?? throw new InvalidOperationException("no-user-session");
            using var shown = SessionProcess.Start(session, fileName, arguments, Path.GetDirectoryName(fileName), showWindow: true);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(timeout);
            try { return await shown.WaitForExitAsync(limit.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                shown.KillTree();
                if (ct.IsCancellationRequested) throw;
                throw new TimeoutException();
            }
        }
        var psi = new ProcessStartInfo(fileName, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(fileName) ?? Environment.SystemDirectory,
        };
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Không chạy được " + fileName);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            return process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (Exception ex) { log.LogWarning("Không dừng được trình cài: {Message}", ex.Message); }
            if (ct.IsCancellationRequested) throw;
            throw new TimeoutException();
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WINTRUST_DATA data);
}
