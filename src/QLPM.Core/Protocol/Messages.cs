using System.Text.Json;
using System.Text.Json.Serialization;
using QLPM.Core.Security;

namespace QLPM.Core.Protocol;

/// <summary>Thông điệp trên kênh TLS Console↔Agent. Trường "t" là kiểu.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "t")]
[JsonDerivedType(typeof(HelloMessage), "hello")]
[JsonDerivedType(typeof(WelcomeMessage), "welcome")]
[JsonDerivedType(typeof(HeartbeatMessage), "hb")]
[JsonDerivedType(typeof(CommandMessage), "cmd")]
[JsonDerivedType(typeof(CommandResultMessage), "result")]
[JsonDerivedType(typeof(ByeMessage), "bye")]
public abstract record Message;

/// <summary>Agent → Console, thông điệp đầu tiên sau khi bắt tay TLS.</summary>
public sealed record HelloMessage(
    int ProtocolVersion,
    string RoomId,
    string MachineName,
    string UserName,
    string AgentVersion,
    string OsVersion) : Message;

/// <summary>Console → Agent, chấp nhận phiên.</summary>
public sealed record WelcomeMessage(int ProtocolVersion, string TeacherName, int HeartbeatSeconds) : Message;

/// <summary>Hai chiều. Agent gửi kèm trạng thái Helper.</summary>
public sealed record HeartbeatMessage(long Seq, DateTimeOffset SentAt, string? HelperStatus = null) : Message;

/// <summary>Console → Agent: lệnh đã ký bằng khóa riêng GV.</summary>
public sealed record CommandMessage(SignedCommand Command) : Message;

/// <summary>Agent → Console: kết quả thực thi lệnh.</summary>
public sealed record CommandResultMessage(string CommandId, bool Ok, string? Error = null, JsonElement? Data = null) : Message;

/// <summary>Đóng phiên có lý do.</summary>
public sealed record ByeMessage(string Reason) : Message;

public static class HelperStatuses
{
    public const string Ok = "ok";
    public const string Unreachable = "unreachable";
}
