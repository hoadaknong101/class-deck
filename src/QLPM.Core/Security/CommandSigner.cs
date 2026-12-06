using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QLPM.Core.Protocol;

namespace QLPM.Core.Security;

/// <summary>Ký lệnh bằng khóa riêng GV. Chỉ tồn tại ở Console.</summary>
public sealed class CommandSigner
{
    internal static readonly byte[] Context = Encoding.ASCII.GetBytes("QLPM-CMD-v1\n");
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromMinutes(2);

    private readonly ECDsa _key;
    private readonly byte[] _spki;
    private readonly TimeProvider _time;

    public CommandSigner(ECDsa privateKey, TimeProvider? time = null)
    {
        _key = privateKey;
        _spki = privateKey.ExportSubjectPublicKeyInfo();
        _time = time ?? TimeProvider.System;
        Fingerprint = Security.Fingerprint.Of(_spki);
    }

    public string Fingerprint { get; }

    public CommandBody CreateBody(string type, string roomId, string target, JsonElement? args = null, TimeSpan? lifetime = null)
    {
        var now = _time.GetUtcNow();
        return new CommandBody(
            Id: Guid.NewGuid().ToString("N"),
            Type: type,
            RoomId: roomId,
            Target: target,
            IssuedAt: now,
            ExpiresAt: now + (lifetime ?? DefaultLifetime),
            Args: args);
    }

    public SignedCommand Sign(CommandBody body)
    {
        byte[] bodyBytes = JsonSerializer.SerializeToUtf8Bytes(body, QlpmJson.Options);
        byte[] signature = _key.SignData(Concat(Context, bodyBytes), HashAlgorithmName.SHA256);
        return new SignedCommand(
            Convert.ToBase64String(bodyBytes),
            Convert.ToBase64String(_spki),
            Convert.ToBase64String(signature));
    }

    internal static byte[] Concat(byte[] a, byte[] b)
    {
        var r = new byte[a.Length + b.Length];
        a.CopyTo(r, 0);
        b.CopyTo(r, a.Length);
        return r;
    }
}
