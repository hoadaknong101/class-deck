using System.Buffers.Binary;

namespace QLPM.Core.Protocol;

/// <summary>
/// Khung (frame) = 4 byte độ dài big-endian + payload UTF-8 JSON.
/// Độ dài 0 hoặc vượt <see cref="MaxFrameBytes"/> bị coi là dữ liệu hỏng và đóng kết nối.
/// </summary>
public static class FrameIO
{
    public const int MaxFrameBytes = 4 * 1024 * 1024;

    public static async Task WriteAsync(Stream stream, ReadOnlyMemory<byte> payload, CancellationToken ct, int maxFrameBytes = MaxFrameBytes)
    {
        if (payload.Length == 0 || payload.Length > maxFrameBytes)
            throw new InvalidDataException($"Kích thước frame không hợp lệ: {payload.Length} byte.");

        var buffer = new byte[4 + payload.Length];
        BinaryPrimitives.WriteInt32BigEndian(buffer, payload.Length);
        payload.CopyTo(buffer.AsMemory(4));
        await stream.WriteAsync(buffer, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Đọc một frame. Trả về null nếu đầu kia đóng gọn gàng ở ranh giới frame.</summary>
    public static async Task<byte[]?> ReadAsync(Stream stream, CancellationToken ct, int maxFrameBytes = MaxFrameBytes)
    {
        var header = new byte[4];
        int got = await stream.ReadAtLeastAsync(header, 4, throwOnEndOfStream: false, ct).ConfigureAwait(false);
        if (got == 0) return null;
        if (got < 4) throw new EndOfStreamException("Kết nối đóng giữa chừng phần đầu frame.");

        int length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length <= 0 || length > maxFrameBytes)
            throw new InvalidDataException($"Độ dài frame không hợp lệ: {length}.");

        var payload = new byte[length];
        await stream.ReadExactlyAsync(payload, ct).ConfigureAwait(false);
        return payload;
    }
}
