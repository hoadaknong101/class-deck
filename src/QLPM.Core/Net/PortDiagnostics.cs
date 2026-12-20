using System.ComponentModel;
using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace QLPM.Core.Net;

/// <summary>Chương trình đang giữ một cổng (đọc từ bảng TCP/UDP của Windows).</summary>
public sealed record PortOwner(int ProcessId, string ProcessName, string? Path);

/// <summary>
/// Console không mở được cổng. Thông điệp nói rõ cổng nào, ai đang giữ (nếu đọc được) và cách đổi cổng.
/// QLPM KHÔNG cướp cổng của chương trình khác (không SO_REUSEADDR, không tắt chương trình kia).
/// </summary>
public sealed class PortUnavailableException : Exception
{
    public PortUnavailableException(ProtocolType protocol, int port, string message, SocketException inner)
        : base(message, inner)
    {
        Protocol = protocol;
        Port = port;
    }

    public ProtocolType Protocol { get; }
    public int Port { get; }
    public SocketError Error => ((SocketException)InnerException!).SocketErrorCode;
}

/// <summary>Tìm chương trình đang chiếm cổng và các dải cổng Windows giữ riêng (Hyper-V, WSL, Docker).</summary>
public static class PortDiagnostics
{
    private const int AfInet = 2;
    private const int TcpTableOwnerPidListener = 3;
    private const int UdpTableOwnerPid = 1;

    /// <summary>Các tiến trình đang nghe TCP hoặc giữ UDP ở cổng này (IPv4). Rỗng nếu không có hay không đọc được.</summary>
    public static IReadOnlyList<PortOwner> FindOwners(ProtocolType protocol, int port)
    {
        if (!OperatingSystem.IsWindows() || port is < 1 or > 65535) return [];
        try
        {
            var pids = protocol == ProtocolType.Udp ? UdpPids(port) : TcpListenerPids(port);
            return pids.Distinct().Select(Describe).ToList();
        }
        catch (Exception ex) when (ex is Win32Exception or DllNotFoundException or EntryPointNotFoundException)
        {
            return [];
        }
    }

    /// <summary>Cổng nằm trong dải Windows giữ riêng (<c>netsh int ipv4 show excludedportrange</c>): không ai mở được.</summary>
    public static (int Start, int End)? FindExcludedRange(ProtocolType protocol, int port)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var psi = new ProcessStartInfo("netsh",
                $"int ipv4 show excludedportrange protocol={(protocol == ProtocolType.Udp ? "udp" : "tcp")}")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(3000);
            return ParseExcludedRanges(output).Cast<(int, int)?>().FirstOrDefault(r => r!.Value.Item1 <= port && port <= r.Value.Item2);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    /// <summary>Đọc bảng của netsh: mỗi dòng "  50000   50059   [*]".</summary>
    internal static IEnumerable<(int Start, int End)> ParseExcludedRanges(string netshOutput)
    {
        foreach (var line in netshOutput.Split('\n'))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length >= 2 && int.TryParse(parts[0], out var start) && int.TryParse(parts[1], out var end) && start <= end)
                yield return (start, end);
        }
    }

    /// <summary>Thông điệp tiếng Việt cho GV: cổng nào, vì sao, làm gì.</summary>
    public static string Explain(ProtocolType protocol, int port, SocketException ex, string settingName, IReadOnlyList<PortOwner>? owners = null,
        (int Start, int End)? excluded = null)
    {
        var kind = protocol == ProtocolType.Udp ? "UDP" : "TCP";
        var fix = $"Đổi \"{settingName}\" trong {Config.TeacherSettings.DefaultPath} sang cổng khác, xuất lại cấu hình máy học sinh và mở tường lửa cho cổng mới.";
        owners ??= [];
        var others = owners.Where(o => o.ProcessId != Environment.ProcessId).ToList();
        if (others.Count > 0)
        {
            var who = string.Join(", ", others.Select(o => $"{o.ProcessName} (PID {o.ProcessId})"));
            var self = others.Any(o => o.ProcessName.StartsWith("QLPM.Console", StringComparison.OrdinalIgnoreCase));
            return self
                ? $"Cổng {kind} {port} đang được một QLPM Console khác dùng: {who}. Đóng Console kia rồi thử lại."
                : $"Cổng {kind} {port} đang bị chương trình khác dùng: {who}. QLPM không chiếm cổng của chương trình khác. " +
                  $"Tắt chương trình đó, hoặc {char.ToLowerInvariant(fix[0])}{fix[1..]}";
        }
        if (excluded is { } r)
            return $"Cổng {kind} {port} nằm trong dải {r.Start}–{r.End} mà Windows giữ riêng (thường do Hyper-V, WSL hoặc Docker). {fix}";
        if (ex.SocketErrorCode == SocketError.AccessDenied)
            return $"Windows không cho mở cổng {kind} {port} (bị chặn hoặc bị chương trình khác giữ độc quyền). {fix}";
        return $"Không mở được cổng {kind} {port}: {ex.Message}. {fix}";
    }

    /// <summary>Gom chẩn đoán cho một lỗi mở cổng (chỉ chạy khi đã lỗi, nên gọi netsh cũng không sao).</summary>
    public static PortUnavailableException Diagnose(ProtocolType protocol, int port, SocketException ex, string settingName)
    {
        var owners = FindOwners(protocol, port);
        var excluded = owners.Count == 0 ? FindExcludedRange(protocol, port) : null;
        return new PortUnavailableException(protocol, port, Explain(protocol, port, ex, settingName, owners, excluded), ex);
    }

    private static PortOwner Describe(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            string? path = null;
            try { path = p.MainModule?.FileName; } catch (Exception e) when (e is Win32Exception or InvalidOperationException) { }
            return new PortOwner(pid, p.ProcessName, path);
        }
        catch (ArgumentException)
        {
            return new PortOwner(pid, pid == 4 ? "System" : "?", null);
        }
    }

    private static List<int> TcpListenerPids(int port)
    {
        var table = ReadTable((IntPtr buf, ref int size) => GetExtendedTcpTable(buf, ref size, false, AfInet, TcpTableOwnerPidListener, 0));
        // MIB_TCPROW_OWNER_PID: state, localAddr, localPort, remoteAddr, remotePort, owningPid (6 × DWORD)
        return Rows(table, 24, row => (Port(row, 8), BitConverter.ToInt32(row, 20)), port);
    }

    private static List<int> UdpPids(int port)
    {
        var table = ReadTable((IntPtr buf, ref int size) => GetExtendedUdpTable(buf, ref size, false, AfInet, UdpTableOwnerPid, 0));
        // MIB_UDPROW_OWNER_PID: localAddr, localPort, owningPid (3 × DWORD)
        return Rows(table, 12, row => (Port(row, 4), BitConverter.ToInt32(row, 8)), port);
    }

    private static int Port(byte[] row, int offset) => (row[offset] << 8) | row[offset + 1]; // thứ tự byte mạng

    private static List<int> Rows(byte[] table, int rowBytes, Func<byte[], (int Port, int Pid)> read, int port)
    {
        var result = new List<int>();
        if (table.Length < 4) return result;
        var count = BitConverter.ToInt32(table, 0);
        var row = new byte[rowBytes];
        for (var i = 0; i < count && 4 + (i + 1) * rowBytes <= table.Length; i++)
        {
            Buffer.BlockCopy(table, 4 + i * rowBytes, row, 0, rowBytes);
            var (p, pid) = read(row);
            if (p == port) result.Add(pid);
        }
        return result;
    }

    private delegate uint TableReader(IntPtr buffer, ref int size);

    private static byte[] ReadTable(TableReader reader)
    {
        const uint ErrorInsufficientBuffer = 122;
        var size = 0;
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var buffer = size > 0 ? Marshal.AllocHGlobal(size) : IntPtr.Zero;
            try
            {
                var rc = reader(buffer, ref size);
                if (rc == 0 && buffer != IntPtr.Zero)
                {
                    var bytes = new byte[size];
                    Marshal.Copy(buffer, bytes, 0, size);
                    return bytes;
                }
                if (rc != ErrorInsufficientBuffer && rc != 0) throw new Win32Exception((int)rc);
            }
            finally
            {
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            }
        }
        return [];
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int af, int tableClass, uint reserved);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool sort, int af, int tableClass, uint reserved);
}
