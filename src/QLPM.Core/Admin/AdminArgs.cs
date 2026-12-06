using System.Globalization;

namespace QLPM.Core.Admin;

public static class PowerActions
{
    public const string Shutdown = "shutdown", Restart = "restart", Logoff = "logoff", Cancel = "cancel";
    public static readonly IReadOnlySet<string> All = new HashSet<string> { Shutdown, Restart, Logoff, Cancel };
}

/// <summary>Tham số helper.power. DelaySeconds: thời gian báo trước để học sinh lưu bài (0–600s).</summary>
public sealed record PowerArgs(string Action, int DelaySeconds = 30, string? Message = null)
{
    public const int MaxMessageLength = 200;

    public string? Validate()
    {
        if (!PowerActions.All.Contains(Action ?? "")) return "bad-action";
        if (DelaySeconds is < 0 or > 600) return "bad-delay";
        if ((Message?.Length ?? 0) > MaxMessageLength) return "message-too-long";
        return null;
    }
}

public static class WebModes
{
    /// <summary>Gỡ mọi chính sách QLPM.</summary>
    public const string Off = "off";
    /// <summary>Chặn Internet: firewall chặn mọi địa chỉ ngoài mạng nội bộ + trình duyệt chặn mọi URL.</summary>
    public const string BlockAll = "block-all";
    /// <summary>Chặn các tên miền trong danh sách (trình duyệt).</summary>
    public const string Blocklist = "blocklist";
    /// <summary>Chỉ cho phép các tên miền trong danh sách (trình duyệt), còn lại chặn.</summary>
    public const string Allowlist = "allowlist";
    public static readonly IReadOnlySet<string> All = new HashSet<string> { Off, BlockAll, Blocklist, Allowlist };
}

/// <summary>
/// Tham số helper.web.policy. Chính sách có thời hạn thuê (<see cref="LeaseSeconds"/>): Console gửi lại định kỳ
/// để gia hạn; hết hạn mà không được gia hạn (GV tắt Console, rớt mạng) thì Helper tự gỡ — failsafe.
/// </summary>
public sealed record WebPolicyArgs(string Mode, IReadOnlyList<string>? Domains = null, int LeaseSeconds = 180)
{
    public const int MaxDomains = 500;

    public string? Validate()
    {
        if (!WebModes.All.Contains(Mode ?? "")) return "bad-mode";
        if (LeaseSeconds is < 30 or > 24 * 3600) return "bad-lease";
        var domains = Domains ?? [];
        if (domains.Count > MaxDomains) return "too-many-domains";
        if ((Mode == WebModes.Blocklist || Mode == WebModes.Allowlist) && domains.Count == 0) return "no-domains";
        foreach (var d in domains)
            if (DomainRules.Normalize(d) is null) return "bad-domain:" + d;
        return null;
    }

    public IReadOnlyList<string> NormalizedDomains =>
        (Domains ?? []).Select(DomainRules.Normalize).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}

public static class DomainRules
{
    private static readonly IdnMapping Idn = new();

    /// <summary>
    /// Chuẩn hóa một mục danh sách về dạng tên miền (vd. "https://www.YouTube.com/abc" → "www.youtube.com").
    /// Chỉ nhận tên miền thật: chữ, số, '-', '.', có ít nhất một dấu chấm; null nếu không hợp lệ.
    /// </summary>
    public static string? Normalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        string s = input.Trim();
        if (s.Contains("://", StringComparison.Ordinal))
        {
            if (!Uri.TryCreate(s, UriKind.Absolute, out var uri)) return null;
            s = uri.Host;
        }
        s = s.Split('/')[0].TrimEnd('.');
        if (s.StartsWith("*.", StringComparison.Ordinal)) s = s[2..];
        try { s = Idn.GetAscii(s).ToLowerInvariant(); }
        catch (ArgumentException) { return null; }
        if (s.Length is < 3 or > 253 || !s.Contains('.')) return null;
        foreach (var label in s.Split('.'))
        {
            if (label.Length is 0 or > 63 || label.StartsWith('-') || label.EndsWith('-')) return null;
            if (!label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) return null;
        }
        return s;
    }
}

/// <summary>Kết quả tính chính sách trình duyệt (Chrome/Edge dùng chung định dạng URLBlocklist/URLAllowlist).</summary>
public sealed record BrowserPolicy(IReadOnlyList<string> Blocklist, IReadOnlyList<string> Allowlist, bool BlockInternetFirewall)
{
    public static readonly BrowserPolicy None = new([], [], false);

    /// <summary>
    /// Chuyển chế độ thành chính sách cụ thể. Tên miền "example.com" trong cú pháp URLBlocklist của Chromium
    /// khớp cả tên miền con. Luôn cho phép trang nội bộ của trình duyệt (chrome://, edge://) trong chế độ chặn hết.
    /// </summary>
    public static BrowserPolicy From(WebPolicyArgs args) => args.Mode switch
    {
        WebModes.BlockAll => new(["*"], ["chrome://*", "edge://*"], true),
        WebModes.Blocklist => new(args.NormalizedDomains, [], false),
        WebModes.Allowlist => new(["*"], [.. args.NormalizedDomains, "chrome://*", "edge://*"], false),
        _ => None,
    };
}
