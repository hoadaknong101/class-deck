namespace QLPM.Core.Teacher;

/// <summary>Ảnh chụp trạng thái một máy HS, để UI hiển thị.</summary>
public sealed record StudentInfo(
    string SessionId,
    string MachineName,
    string UserName,
    string RemoteAddress,
    string AgentVersion,
    string OsVersion,
    DateTimeOffset ConnectedAt,
    DateTimeOffset LastSeen,
    long HeartbeatSeq,
    string? HelperStatus,
    bool Online,
    bool HandRaised = false,
    IReadOnlyList<string>? MacAddresses = null,
    /// <summary>Kết quả xác thực khóa máy, một trong <see cref="MachineAuthStatus"/>.</summary>
    string AuthStatus = MachineAuthStatus.Pending,
    /// <summary>Vân tay khóa máy đã chứng minh trong phiên này (chỉ khi <see cref="AuthStatus"/> = verified).</summary>
    string? MachineKey = null,
    /// <summary>Khả năng Agent báo trong hello (<see cref="Protocol.AgentCaps"/>).</summary>
    IReadOnlyList<string>? Caps = null)
{
    public bool Supports(string cap) => Caps?.Contains(cap) == true;
}

public static class MachineAuthStatus
{
    /// <summary>Chưa nhận trả lời thách thức.</summary>
    public const string Pending = "pending";
    /// <summary>Chữ ký khóa máy đúng.</summary>
    public const string Verified = "verified";
    /// <summary>Có trả lời nhưng chữ ký sai: coi như máy giả mạo.</summary>
    public const string Failed = "failed";
    /// <summary>Agent cũ, không hiểu thách thức.</summary>
    public const string Unsupported = "unsupported";
    /// <summary>Agent mới nhưng không ký được (Helper không chạy, chưa có khóa…). Lý do sau dấu ':'.</summary>
    public const string UnavailablePrefix = "unavailable:";

    public static string Describe(string? status) => status switch
    {
        Verified => "Đã xác thực khóa máy",
        Failed => "Chữ ký khóa máy SAI",
        Unsupported => "Agent cũ, không xác thực được",
        Pending or null => "Đang xác thực…",
        var s when s.StartsWith(UnavailablePrefix, StringComparison.Ordinal) => "Không xác thực được (" + s[UnavailablePrefix.Length..] + ")",
        var s => s,
    };
}
