using System.Text.Json;
using QLPM.Core.Security;

namespace QLPM.Core.Helper;

/// <summary>Yêu cầu Agent → Helper qua named pipe. Op "ping" (không đặc quyền) hoặc "exec" (phải có lệnh ký).</summary>
public sealed class PipeRequest
{
    public const string PingOp = "ping";
    public const string ExecOp = "exec";

    public string Op { get; set; } = "";
    public SignedCommand? Command { get; set; }
    /// <summary>File cục bộ đi kèm lệnh (helper.deploy). Helper tự sao chép, băm và kiểm chữ ký; không tin Agent.</summary>
    public string? FilePath { get; set; }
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
