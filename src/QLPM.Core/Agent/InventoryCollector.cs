using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using QLPM.Core.Admin;

namespace QLPM.Core.Agent;

/// <summary>
/// Đọc cấu hình máy (registry, Win32, NetworkInterface — không cần WMI hay quyền quản trị) và kiểm tra mạng:
/// ping cổng mạng, phân giải tên miền, kết nối TCP 443 ra Internet. Mọi bước có giới hạn thời gian.
/// </summary>
public static class InventoryCollector
{
    public static async Task<InventoryReport> CollectAsync(string machine, string? user, CancellationToken ct)
    {
        var nics = ReadNics();
        var net = await CheckNetworkAsync(nics.FirstOrDefault(n => n.Gateway is not null)?.Gateway, ct).ConfigureAwait(false);
        return new InventoryReport(
            machine, user, ReadOs(), ReadCpu(), Environment.ProcessorCount, ReadRam(), ReadDisks(), ReadGpu(), ReadScreen(), nics,
            Environment.TickCount64 / 1000,
            Reg(@"HARDWARE\DESCRIPTION\System\BIOS", "SystemManufacturer"),
            Reg(@"HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName"),
            net, DateTimeOffset.UtcNow, ReadTemperatures());
    }

    private static IReadOnlyList<ThermalReading>? ReadTemperatures()
    {
        var t = ThermalReader.Read();
        return t.Count == 0 ? null : t;
    }

    private static string? Reg(string key, string name)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(key);
            return k?.GetValue(name)?.ToString()?.Trim() is { Length: > 0 } v ? v : null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    private static string ReadOs()
    {
        const string key = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        string product = Reg(key, "ProductName") ?? "Windows";
        string? build = Reg(key, "CurrentBuild");
        // Windows 11 vẫn ghi "Windows 10" trong ProductName: nhận theo số build
        if (int.TryParse(build, out int b) && b >= 22000) product = product.Replace("Windows 10", "Windows 11");
        string? display = Reg(key, "DisplayVersion");
        return $"{product}{(display is null ? "" : " " + display)} (build {build ?? Environment.OSVersion.Version.Build.ToString()})";
    }

    private static string ReadCpu() =>
        Reg(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString") ?? RuntimeInformation.ProcessArchitecture.ToString();

    private static string? ReadGpu()
    {
        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (cls is null) return null;
            var names = new List<string>();
            foreach (string sub in cls.GetSubKeyNames().Where(n => n.Length == 4 && n.All(char.IsDigit)))
            {
                using var k = cls.OpenSubKey(sub);
                if (k?.GetValue("DriverDesc") is string desc && !desc.Contains("Basic Display", StringComparison.OrdinalIgnoreCase)
                    && !desc.Contains("Remote", StringComparison.OrdinalIgnoreCase) && !names.Contains(desc))
                    names.Add(desc);
            }
            return names.Count == 0 ? null : string.Join(" + ", names);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    private static long ReadRam()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref status) ? (long)status.TotalPhys : 0;
    }

    private static List<DiskInfo> ReadDisks()
    {
        var list = new List<DiskInfo>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                list.Add(new DiskInfo(d.Name, d.TotalSize, d.AvailableFreeSpace, string.IsNullOrWhiteSpace(d.VolumeLabel) ? null : d.VolumeLabel));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return list;
    }

    private static string? ReadScreen()
    {
        int w = GetSystemMetrics(0), h = GetSystemMetrics(1), monitors = GetSystemMetrics(80);
        if (w <= 0 || h <= 0) return null;
        return monitors > 1 ? $"{w}×{h} (+{monitors - 1} màn hình)" : $"{w}×{h}";
    }

    private static List<NicInfo> ReadNics()
    {
        var list = new List<NicInfo>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            IPInterfaceProperties props;
            try { props = nic.GetIPProperties(); }
            catch (NetworkInformationException) { continue; }
            var ips = props.UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address))
                .Select(a => a.Address.ToString()).ToList();
            if (ips.Count == 0) continue;
            string? gateway = props.GatewayAddresses.Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any))?.ToString();
            string mac = string.Join("-", nic.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("X2")));
            var dns = props.DnsAddresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork).Select(a => a.ToString()).ToList();
            list.Add(new NicInfo(nic.Name, mac, ips, gateway, nic.Speed > 0 ? nic.Speed / 1_000_000 : 0,
                nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211, dns));
        }
        // card có cổng mạng lên trước
        return list.OrderBy(n => n.Gateway is null).ToList();
    }

    private static async Task<NetCheck> CheckNetworkAsync(string? gateway, CancellationToken ct)
    {
        const string probeName = "www.google.com";
        var gatewayTask = gateway is null ? Task.FromResult<int?>(null) : PingAsync(gateway);
        var dnsTask = TimeAsync(async () => { await Dns.GetHostAddressesAsync(probeName, AddressFamily.InterNetwork, ct).ConfigureAwait(false); }, 3000, ct);
        // Ra Internet: TCP 443 tới DNS công cộng (không phụ thuộc DNS nội bộ)
        var internetTask = TimeAsync(async () =>
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(new IPEndPoint(IPAddress.Parse("1.1.1.1"), 443), ct).ConfigureAwait(false);
        }, 3000, ct);
        await Task.WhenAll(gatewayTask, dnsTask, internetTask).ConfigureAwait(false);
        return new NetCheck(gatewayTask.Result, dnsTask.Result, internetTask.Result, probeName);
    }

    private static async Task<int?> PingAsync(string host)
    {
        try
        {
            using var ping = new Ping();
            int? best = null;
            for (int i = 0; i < 3; i++)
            {
                var reply = await ping.SendPingAsync(host, 1000).ConfigureAwait(false);
                if (reply.Status == IPStatus.Success) best = Math.Min(best ?? int.MaxValue, (int)reply.RoundtripTime);
            }
            return best;
        }
        catch (Exception ex) when (ex is PingException or SocketException or InvalidOperationException) { return null; }
    }

    private static async Task<int?> TimeAsync(Func<Task> action, int timeoutMs, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            await action().WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), ct).ConfigureAwait(false);
            return (int)watch.ElapsedMilliseconds;
        }
        catch (Exception ex) when (ex is SocketException or TimeoutException or OperationCanceledException or IOException) { return null; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
