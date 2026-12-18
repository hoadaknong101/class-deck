using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging;
using QLPM.Core.Config;
using QLPM.Core.Security;

namespace QLPM.Core.Discovery;

/// <summary>Kết quả một lần thử ghép đôi.</summary>
public sealed record PairingResult(string Status, TeacherAnnouncement? Teacher, IReadOnlyList<TeacherAnnouncement> Seen)
{
    public const string Paired = "paired";
    /// <summary>Không có máy GV nào của phòng trả lời (máy GV tắt / Console chưa mở phòng).</summary>
    public const string NotFound = "not-found";
    /// <summary>Nhiều máy GV khác khóa cùng nhận tên phòng này: không ghép, chờ GV đổi tên phòng hoặc cài bằng student.json.</summary>
    public const string Ambiguous = "ambiguous";
    /// <summary>Chỉ thấy ở một trong hai lần hỏi: chưa chắc chắn, thử lại sau.</summary>
    public const string Unstable = "unstable";
    /// <summary>Máy trả lời không chứng minh được nó giữ khóa đã xưng (kết nối TLS ra khóa khác hoặc không kết nối được).</summary>
    public const string ProofFailed = "proof-failed";

    public bool Ok => Status == Paired;
}

/// <summary>
/// Ghép đôi lần đầu khi máy HS được cài chỉ với tên phòng (không có student.json, không có vân tay GV): tin máy GV đầu
/// tiên (trust on first use), với các điều kiện để giảm rủi ro:
/// <list type="bullet">
/// <item>chỉ chạy khi student.json CHƯA có vân tay GV; ghép xong chỉ đổi được bằng lệnh đổi khóa đã ký (helper.trust.rotate);</item>
/// <item>chạy trong Helper (SYSTEM), học sinh không sửa được student.json đã ghép;</item>
/// <item>hai lần hỏi cách nhau, cả hai lần đều đúng MỘT vân tay trả lời cho tên phòng; nhiều vân tay (trùng tên phòng,
///   hoặc có máy giả mạo) thì từ chối;</item>
/// <item>bỏ mọi trả lời từ chính máy này (học sinh tự chạy Console giả trên máy mình);</item>
/// <item>kết nối TLS tới máy đó và khóa công khai của nó phải đúng vân tay đã xưng;</item>
/// <item>máy HS mới vẫn phải được GV bấm Duyệt máy trên Console mới vào được phòng.</item>
/// </list>
/// </summary>
public sealed class TeacherPairing
{
    public TimeSpan RoundTimeout { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan PauseBetweenRounds { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>Địa chỉ của chính máy này (bỏ qua khi ghép). Null = đọc card mạng thật (<see cref="DiscoveryPlan.OwnAddresses"/>).</summary>
    public ISet<IPAddress>? OwnAddresses { get; init; }
    /// <summary>Đích gửi gói hỏi (test). Null = IP gợi ý + broadcast, rồi quét dải lân cận nếu không ai trả lời.</summary>
    public IReadOnlyList<IPEndPoint>? Targets { get; init; }
    public IPAddress? BindAddress { get; init; }
    /// <summary>Kiểm tra máy GV giữ đúng khóa. Null = kết nối TLS thật (<see cref="ProveKeyAsync"/>).</summary>
    public Func<TeacherAnnouncement, CancellationToken, Task<bool>>? ProveKey { get; init; }
    /// <summary>Chỉ cho test (Console chạy trên loopback). Thật thì Console trên chính máy HS không bao giờ được ghép.</summary>
    internal bool AllowLoopback { get; init; }

    public async Task<PairingResult> TryPairAsync(StudentConfig config, ILogger log, CancellationToken ct)
    {
        var own = OwnAddresses ?? DiscoveryPlan.OwnAddresses();
        var first = await RoundAsync(config, own, log, ct, sweepIfEmpty: true).ConfigureAwait(false);
        if (first.Count == 0) return new(PairingResult.NotFound, null, first);
        var fps = first.Select(a => a.Fingerprint).Distinct().ToList();
        if (fps.Count > 1) return Ambiguous(first, config, log);

        await Task.Delay(PauseBetweenRounds, ct).ConfigureAwait(false);
        // Lần hai hỏi lại đúng các địa chỉ đã trả lời, cộng broadcast: máy giả mạo trả lời chậm vẫn bị thấy.
        var second = await RoundAsync(config, own, log, ct, sweepIfEmpty: false,
            extra: first.Select(a => new IPEndPoint(a.Address, config.DiscoveryPort))).ConfigureAwait(false);
        var all = first.Concat(second).ToList();
        if (all.Select(a => a.Fingerprint).Distinct().Count() > 1) return Ambiguous(all, config, log);
        if (second.Count == 0) return new(PairingResult.Unstable, null, all);

        var teacher = second[0];
        bool proven;
        try { proven = await (ProveKey ?? ProveKeyAsync)(teacher, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException or System.Security.Authentication.AuthenticationException)
        {
            log.LogInformation("Ghép đôi: không kết nối TLS được tới {Address}:{Port}: {Message}", teacher.Address, teacher.Port, ex.Message);
            proven = false;
        }
        if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
        if (!proven) return new(PairingResult.ProofFailed, teacher, all);
        return new(PairingResult.Paired, teacher, all);
    }

    private static PairingResult Ambiguous(List<TeacherAnnouncement> seen, StudentConfig config, ILogger log)
    {
        log.LogWarning("Ghép đôi: có {Count} máy khác khóa cùng nhận là GV phòng {Room} ({List}). Không tự ghép: đổi tên phòng " +
                       "cho khác nhau, hoặc cài máy HS bằng student.json xuất từ đúng máy GV.",
            seen.Select(a => a.Fingerprint).Distinct().Count(), config.RoomId,
            string.Join(", ", seen.Select(a => $"{a.Name} {a.Address} [{a.ShortCode}]").Distinct()));
        return new(PairingResult.Ambiguous, null, seen);
    }

    private async Task<List<TeacherAnnouncement>> RoundAsync(StudentConfig config, ISet<IPAddress> own, ILogger log, CancellationToken ct,
        bool sweepIfEmpty, IEnumerable<IPEndPoint>? extra = null)
    {
        var targets = (Targets ?? DiscoveryPlan.QuickTargets(config, null)).Concat(extra ?? []).Distinct().ToList();
        var seen = Filter(await TeacherDiscovery.CollectAsync(config.RoomId, config.DiscoveryPort, RoundTimeout, log, ct, targets, BindAddress)
            .ConfigureAwait(false), own, log);
        if (seen.Count == 0 && sweepIfEmpty && Targets is null && DiscoveryPlan.SweepTargets(config) is { Count: > 0 } sweep)
            seen = Filter(await TeacherDiscovery.CollectAsync(config.RoomId, config.DiscoveryPort, RoundTimeout, log, ct, sweep, BindAddress)
                .ConfigureAwait(false), own, log);
        return seen;
    }

    private List<TeacherAnnouncement> Filter(IReadOnlyList<TeacherAnnouncement> list, ISet<IPAddress> own, ILogger log)
    {
        var result = new List<TeacherAnnouncement>();
        foreach (var a in list)
        {
            if (own.Contains(a.Address) || (IPAddress.IsLoopback(a.Address) && !AllowLoopback))
            {
                log.LogWarning("Ghép đôi: bỏ qua Console chạy trên chính máy này ({Address}, phòng {Room}).", a.Address, a.Room);
                continue;
            }
            result.Add(a);
        }
        return result;
    }

    /// <summary>Kết nối TLS tới Console: khóa công khai trong chứng chỉ phải đúng vân tay máy đó đã xưng.</summary>
    public static async Task<bool> ProveKeyAsync(TeacherAnnouncement teacher, CancellationToken ct)
    {
        using var tcp = new TcpClient(teacher.Address.AddressFamily) { NoDelay = true };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(5));
        await tcp.ConnectAsync(teacher.EndPoint, cts.Token).ConfigureAwait(false);
        string? actual = null;
        await using var ssl = new SslStream(tcp.GetStream(), false, (_, cert, _, _) =>
        {
            if (cert is null) return false;
            using var c2 = X509CertificateLoader.LoadCertificate(cert.GetRawCertData());
            actual = Fingerprint.Of(c2);
            return Fingerprint.Matches(actual, teacher.Fingerprint);
        });
        try
        {
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "qlpm-teacher",
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            }, cts.Token).ConfigureAwait(false);
        }
        catch (System.Security.Authentication.AuthenticationException)
        {
            return false; // khóa không khớp: callback trả false
        }
        return Fingerprint.Matches(actual, teacher.Fingerprint);
    }

    /// <summary>Ghi kết quả ghép vào cấu hình: vân tay GV, IP máy GV (gợi ý để lần sau hỏi thẳng). Trả mã lỗi hoặc null.</summary>
    public static string? Apply(StudentConfig config, string expectedRoom, TeacherAnnouncement teacher)
    {
        if (config.IsPaired) return "already-paired";
        if (!string.Equals(config.RoomId, expectedRoom, StringComparison.OrdinalIgnoreCase)) return "room-changed";
        if (!string.Equals(config.RoomId, teacher.Room, StringComparison.OrdinalIgnoreCase)) return "room-mismatch";
        config.TeacherFingerprint = Fingerprint.Normalize(teacher.Fingerprint);
        var hints = new List<string> { teacher.Address.ToString() };
        foreach (var h in config.TeacherHints ?? [])
            if (!hints.Contains(h, StringComparer.OrdinalIgnoreCase) && hints.Count < DiscoveryPlan.MaxHints) hints.Add(h);
        config.TeacherHints = hints;
        return null;
    }
}
