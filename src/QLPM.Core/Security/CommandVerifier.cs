using System.Security.Cryptography;
using System.Text.Json;
using QLPM.Core.Protocol;

namespace QLPM.Core.Security;

public sealed record VerifyResult(bool Ok, CommandBody? Body, string? Error, string? CommandId)
{
    /// <summary>Vân tay khóa đã ký lệnh (một trong các vân tay được pin). Chỉ có khi Ok.</summary>
    public string? SignerFingerprint { get; init; }

    public static VerifyResult Success(CommandBody body, string? signer = null) => new(true, body, null, body.Id) { SignerFingerprint = signer };
    public static VerifyResult Fail(string error, string? commandId = null) => new(false, null, error, commandId);
}

/// <summary>
/// Kiểm tra lệnh ký ở Agent và (độc lập) ở Helper:
/// khóa ký khớp vân tay đã pin → chữ ký đúng → đúng phòng, đúng máy → còn hạn → chưa từng thấy Id.
/// </summary>
public sealed class CommandVerifier
{
    public static readonly TimeSpan MaxClockSkew = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromMinutes(10);
    /// <summary>
    /// Thân lệnh lớn nhất: quiz.start kèm ảnh (<see cref="Classroom.QuizKinds.MaxTotalImageChars"/>) và phần chữ. Mã base64 rồi vẫn lọt một gói
    /// (<see cref="FrameIO.MaxFrameBytes"/>).
    /// </summary>
    private const int MaxBodyBytes = 2_900_000;

    private readonly string[] _pinned;
    private readonly string _roomId;
    private readonly string _machineName;
    private readonly ReplayCache _replay;
    private readonly TimeProvider _time;

    public CommandVerifier(string pinnedFingerprint, string roomId, string machineName, ReplayCache replay, TimeProvider? time = null)
        : this([pinnedFingerprint], roomId, machineName, replay, time) { }

    /// <summary>Nhiều vân tay: lúc đang đổi khóa GV, máy HS tin cả khóa hiện tại lẫn khóa mới đã được khóa cũ giới thiệu.</summary>
    public CommandVerifier(IEnumerable<string> pinnedFingerprints, string roomId, string machineName, ReplayCache replay, TimeProvider? time = null)
    {
        _pinned = pinnedFingerprints.Where(Fingerprint.IsValid).ToArray();
        _roomId = roomId;
        _machineName = machineName;
        _replay = replay;
        _time = time ?? TimeProvider.System;
    }

    public VerifyResult Verify(SignedCommand? command)
    {
        if (command is null) return VerifyResult.Fail("malformed");
        if (_pinned.Length == 0) return VerifyResult.Fail("not-configured");

        byte[] bodyBytes, spki, signature;
        try
        {
            bodyBytes = Convert.FromBase64String(command.Body ?? "");
            spki = Convert.FromBase64String(command.SignerKey ?? "");
            signature = Convert.FromBase64String(command.Signature ?? "");
        }
        catch (FormatException)
        {
            return VerifyResult.Fail("malformed");
        }

        if (bodyBytes.Length is 0 or > MaxBodyBytes) return VerifyResult.Fail("malformed");
        string? unverifiedId = TryReadId(bodyBytes); // chỉ để đối chiếu phản hồi, KHÔNG tin

        string signer = Fingerprint.Of(spki);
        if (!_pinned.Any(p => Fingerprint.Matches(signer, p)))
            return VerifyResult.Fail("untrusted-signer", unverifiedId);

        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(spki, out _);
            if (!key.VerifyData(CommandSigner.Concat(CommandSigner.Context, bodyBytes), signature, HashAlgorithmName.SHA256))
                return VerifyResult.Fail("bad-signature", unverifiedId);
        }
        catch (CryptographicException)
        {
            return VerifyResult.Fail("bad-signature", unverifiedId);
        }

        CommandBody? body;
        try
        {
            body = JsonSerializer.Deserialize<CommandBody>(bodyBytes, QlpmJson.Options);
        }
        catch (JsonException)
        {
            return VerifyResult.Fail("malformed", unverifiedId);
        }
        if (body is null || string.IsNullOrWhiteSpace(body.Id) || string.IsNullOrWhiteSpace(body.Type))
            return VerifyResult.Fail("malformed", unverifiedId);

        if (!string.Equals(body.RoomId, _roomId, StringComparison.OrdinalIgnoreCase))
            return VerifyResult.Fail("wrong-room", body.Id);
        if (body.Target != CommandTypes.AllTargets &&
            !string.Equals(body.Target, _machineName, StringComparison.OrdinalIgnoreCase))
            return VerifyResult.Fail("wrong-target", body.Id);

        var now = _time.GetUtcNow();
        if (body.ExpiresAt <= body.IssuedAt || body.ExpiresAt - body.IssuedAt > MaxLifetime)
            return VerifyResult.Fail("bad-lifetime", body.Id);
        if (body.IssuedAt - MaxClockSkew > now)
            return VerifyResult.Fail("not-yet-valid", body.Id);
        if (body.ExpiresAt + MaxClockSkew < now)
            return VerifyResult.Fail("expired", body.Id);

        if (!_replay.TryRegister(body.Id, body.ExpiresAt + MaxClockSkew, now))
            return VerifyResult.Fail("replay", body.Id);

        return VerifyResult.Success(body, signer);
    }

    private static string? TryReadId(byte[] bodyBytes)
    {
        try
        {
            using var doc = JsonDocument.Parse(bodyBytes);
            return doc.RootElement.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
                ? id.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
