using System.Buffers.Binary;
using QLPM.Core.Net;
using QLPM.Core.Protocol;

namespace QLPM.Tests;

public class FrameIOTests
{
    [Fact]
    public async Task RoundTrip_Messages()
    {
        var ms = new MemoryStream();
        var conn = new FramedConnection(ms);
        await conn.SendAsync(new HelloMessage(1, "P1", "PC01", "u", "0.1.0", "win"), default);
        await conn.SendAsync(new HeartbeatMessage(7, DateTimeOffset.UtcNow, HelperStatuses.Ok), default);
        ms.Position = 0;

        var hello = Assert.IsType<HelloMessage>(await conn.ReceiveAsync(default));
        Assert.Equal("PC01", hello.MachineName);
        var hb = Assert.IsType<HeartbeatMessage>(await conn.ReceiveAsync(default));
        Assert.Equal(7, hb.Seq);
        Assert.Equal(HelperStatuses.Ok, hb.HelperStatus);
        Assert.Null(await conn.ReceiveAsync(default)); // EOF gọn ở ranh giới frame
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(FrameIO.MaxFrameBytes + 1)]
    public async Task Rejects_Bad_Length(int length)
    {
        var header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, length);
        await Assert.ThrowsAsync<InvalidDataException>(() => FrameIO.ReadAsync(new MemoryStream(header), default));
    }

    [Fact]
    public async Task Truncated_Frame_Throws()
    {
        var header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, 10);
        var data = header.Concat(new byte[3]).ToArray();
        await Assert.ThrowsAsync<EndOfStreamException>(() => FrameIO.ReadAsync(new MemoryStream(data), default));
    }

    [Fact]
    public async Task Unknown_Message_Type_Is_InvalidData()
    {
        var ms = new MemoryStream();
        await FrameIO.WriteAsync(ms, "{\"t\":\"evil\"}"u8.ToArray(), default);
        ms.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => new FramedConnection(ms).ReceiveAsync(default));
    }
}
