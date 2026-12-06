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
    IReadOnlyList<string>? MacAddresses = null);
