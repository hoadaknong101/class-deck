using System.Text.Json;
using QLPM.Core.Security;

namespace QLPM.Core.Helper;

/// <summary>Yêu cầu Agent → Helper qua named pipe. Op "ping" (không đặc quyền) hoặc "exec" (phải có lệnh ký).</summary>
public sealed class PipeRequest
{
    public const string PingOp = "ping";
    public const string ExecOp = "exec";
    /// <summary>Ký thách thức xác thực máy bằng khóa máy (Agent không đọc được khóa).</summary>
    public const string AuthOp = "auth";
    /// <summary>Ghi nhận lệnh ký đã nhận làm nhân chứng nhật ký GV (Helper verify lại chữ ký).</summary>
    public const string WitnessOp = "witness";
    /// <summary>Hỏi mốc nhật ký GV lớn nhất đã ghi nhận cho vân tay <see cref="TeacherFingerprint"/>.</summary>
    public const string WitnessGetOp = "witness-get";

    public string Op { get; set; } = "";
    public SignedCommand? Command { get; set; }
    /// <summary>File cục bộ đi kèm lệnh (helper.deploy). Helper tự sao chép, băm và kiểm chữ ký; không tin Agent.</summary>
    public string? FilePath { get; set; }
    public MachineAuthRequest? Auth { get; set; }
    public string? TeacherFingerprint { get; set; }
}

public sealed class PipeResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public JsonElement? Data { get; set; }

    public static PipeResponse Success(object? data = null) =>
        new() { Ok = true, Data = data is null ? null : JsonSerializer.SerializeToElement(data, Protocol.QlpmJson.Options) };

    public static PipeResponse Fail(string error) => new() { Ok = false, Error = error };
}
