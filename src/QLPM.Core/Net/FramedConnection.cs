using System.Text.Json;
using QLPM.Core.Protocol;

namespace QLPM.Core.Net;

/// <summary>Gửi/nhận <see cref="Message"/> trên một stream (thường là SslStream). Ghi được tuần tự hóa.</summary>
public sealed class FramedConnection
{
    private readonly Stream _stream;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public FramedConnection(Stream stream) => _stream = stream;

    public Task SendAsync(Message message, CancellationToken ct) => SendSerializedAsync(Serialize(message), ct);

    /// <summary>Mã hóa một lần để gửi cùng thông điệp cho nhiều máy (chiếu màn hình) mà không tuần tự hóa lại từng máy.</summary>
    public static byte[] Serialize(Message message) => JsonSerializer.SerializeToUtf8Bytes(message, QlpmJson.Options);

    /// <summary>Gửi thông điệp đã mã hóa bằng <see cref="Serialize"/>.</summary>
    public async Task SendSerializedAsync(byte[] bytes, CancellationToken ct)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        // Hủy giữa lúc ghi làm gói TLS dở dang và hỏng cả kết nối (GV dừng chiếu là máy đang nhận chậm bị ngắt): gói đã bắt đầu ghi thì
        // ghi cho xong, người gọi chỉ thôi chờ. Đầu kia treo thì đóng kết nối sẽ kết thúc lượt ghi.
        await WriteAndReleaseAsync(bytes).WaitAsync(ct).ConfigureAwait(false);
    }

    private async Task WriteAndReleaseAsync(byte[] bytes)
    {
        try
        {
            await FrameIO.WriteAsync(_stream, bytes, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Nhận một thông điệp; null khi đầu kia đóng. Ném <see cref="InvalidDataException"/> nếu hỏng.</summary>
    public async Task<Message?> ReceiveAsync(CancellationToken ct)
    {
        byte[]? frame = await FrameIO.ReadAsync(_stream, ct).ConfigureAwait(false);
        if (frame is null) return null;
        try
        {
            return JsonSerializer.Deserialize<Message>(frame, QlpmJson.Options)
                   ?? throw new InvalidDataException("Thông điệp rỗng.");
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            throw new InvalidDataException("Thông điệp không đúng định dạng.", ex);
        }
    }
}
