using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using QLPM.Core;
using QLPM.Core.Config;
using QLPM.Core.Discovery;

namespace QLPM.Agent;

/// <summary>
/// QLPM.Agent.exe --probe [--out file] [--timeout giây]: dò máy GV một lần rồi thoát. Trình cài gọi lệnh này
/// để báo "đã thấy máy GV" ngay sau khi cài. Chạy bằng chính exe của Agent nên đi qua đúng luật firewall của Agent.
/// Mã thoát: 0 thấy GV và cổng TLS mở, 1 không thấy / không kết nối được, 2 cấu hình lỗi.
/// Dòng kết quả: "ok ip:cổng", "notfound", "tcpfail ip:cổng lỗi" hoặc "config lỗi".
/// </summary>
internal static class Probe
{
    public static int Run(string[] args)
    {
        string? outFile = Arg(args, "--out");
        int seconds = int.TryParse(Arg(args, "--timeout"), out int s) ? Math.Clamp(s, 1, 30) : 4;
        string configPath = Arg(args, "--config") ?? QlpmPaths.StudentConfigPath;

        (int code, string line) = RunCore(configPath, TimeSpan.FromSeconds(seconds));
        try
        {
            if (outFile is not null) File.WriteAllText(outFile, line);
            else Console.WriteLine(line);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return code;
    }

    private static (int, string) RunCore(string configPath, TimeSpan timeout)
    {
        StudentConfig config;
        try
        {
            config = StudentConfig.Load(configPath);
            var errors = config.Validate();
            if (errors.Count > 0) return (2, "config " + string.Join("; ", errors));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
        {
            return (2, "config " + ex.Message);
        }

        if (!config.IsPaired)
        {
            // Cài chỉ với tên phòng: Helper vừa khởi động sẽ tự ghép đôi. Chờ file được ghi vân tay; quá giờ thì tự dò
            // (không ghi gì) để báo lý do: chưa thấy máy GV, hay nhiều máy GV trùng tên phòng.
            var until = DateTime.UtcNow + TimeSpan.FromSeconds(12);
            while (DateTime.UtcNow < until)
            {
                Thread.Sleep(1000);
                try
                {
                    var disk = StudentConfig.Load(configPath);
                    if (disk.IsPaired && disk.Validate().Count == 0) { config = disk; break; }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException) { }
            }
            if (!config.IsPaired)
            {
                var r = new TeacherPairing { ProveKey = (_, _) => Task.FromResult(true) }
                    .TryPairAsync(config, NullLogger.Instance, CancellationToken.None).GetAwaiter().GetResult();
                return r.Status switch
                {
                    PairingResult.Ambiguous => (1, "ambiguous " + string.Join(", ",
                        r.Seen.Select(a => $"{a.Name}@{a.Address}[{a.ShortCode}]").Distinct())),
                    PairingResult.NotFound => (1, "notfound"),
                    _ => (1, $"unpaired {r.Status} {r.Teacher?.Address}"),
                };
            }
        }

        IPEndPoint? endpoint;
        try
        {
            if (!string.IsNullOrWhiteSpace(config.TeacherHost))
            {
                var ip = IPAddress.TryParse(config.TeacherHost, out var parsed)
                    ? parsed
                    : Dns.GetHostAddresses(config.TeacherHost, AddressFamily.InterNetwork).FirstOrDefault();
                endpoint = ip is null ? null : new IPEndPoint(ip, config.TeacherPort);
            }
            else
            {
                endpoint = TeacherDiscovery.FindAsync(config.RoomId, config.TrustedTeacherFingerprints(), config.DiscoveryPort,
                    timeout, NullLogger.Instance, CancellationToken.None, DiscoveryPlan.QuickTargets(config, null)).GetAwaiter().GetResult();
                if (endpoint is null && DiscoveryPlan.SweepTargets(config) is { Count: > 0 } sweep)
                    endpoint = TeacherDiscovery.FindAsync(config.RoomId, config.TrustedTeacherFingerprints(), config.DiscoveryPort,
                        timeout, NullLogger.Instance, CancellationToken.None, sweep).GetAwaiter().GetResult();
            }
        }
        catch (SocketException) { endpoint = null; }
        if (endpoint is null) return (1, "notfound");

        try
        {
            using var tcp = new TcpClient();
            using var cts = new CancellationTokenSource(timeout);
            tcp.ConnectAsync(endpoint, cts.Token).AsTask().GetAwaiter().GetResult();
            return (0, $"ok {endpoint}");
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            return (1, $"tcpfail {endpoint} {ex.Message}");
        }
    }

    private static string? Arg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
