using QLPM.Core.Admin;
using QLPM.Core.Classroom;
using QLPM.Core.Net;
using QLPM.Core.Protocol;
using Xunit;

namespace QLPM.Tests;

/// <summary>File dữ liệu hỏng không được làm mất dữ liệu cũ, và hủy một lượt gửi không được làm hỏng kết nối.</summary>
public sealed class DataFileSafetyTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Broken_Class_File_Is_Kept_Before_Being_Overwritten()
    {
        string path = _dir.File("classes.json");
        File.WriteAllText(path, "{ \"classes\": [ {");
        var book = new ClassBook(path);
        Assert.Empty(book.Classes);
        Assert.Null(book.SaveClass(new SchoolClass { Name = "7A1", Grade = "7", SchoolYear = "2026-2027" }));
        string copy = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!, "classes.json.hong-*"));
        Assert.Equal("{ \"classes\": [ {", File.ReadAllText(copy));
        Assert.Single(new ClassBook(path).Classes);
    }

    [Fact]
    public void Class_Dropped_On_Load_Is_Kept_In_A_Copy()
    {
        string path = _dir.File("classes.json");
        RoomFiles.Save(path, new { grades = (string[]?)null, classes = new[] { new { id = "a", name = "7A1", grade = "7", schoolYear = "sai", students = Array.Empty<object>() } } });
        Assert.Empty(new ClassBook(path).Classes);
        Assert.Contains("7A1", File.ReadAllText(Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!, "classes.json.hong-*"))));
    }

    [Fact]
    public async Task Cancelled_Send_Does_Not_Leave_Half_A_Frame()
    {
        // Luồng ghi chậm: hủy giữa lúc ghi thì gói vẫn phải ra đủ và gói sau vẫn đúng ranh giới
        var stream = new SlowStream();
        var connection = new FramedConnection(stream);
        using var cts = new CancellationTokenSource();
        var first = connection.SendSerializedAsync(new byte[1000], cts.Token);
        await stream.Started.Task;
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        var second = connection.SendSerializedAsync([1, 2, 3], CancellationToken.None);
        stream.Release.SetResult();
        await second;
        stream.Inner.Position = 0;
        Assert.Equal(1000, (await FrameIO.ReadAsync(stream.Inner, default))!.Length);
        Assert.Equal([1, 2, 3], await FrameIO.ReadAsync(stream.Inner, default));
    }

    private sealed class SlowStream : Stream
    {
        public MemoryStream Inner { get; } = new();
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            int half = buffer.Length / 2;
            Inner.Write(buffer.Span[..half]);
            Started.TrySetResult();
            await Release.Task.WaitAsync(ct);
            Inner.Write(buffer.Span[half..]);
        }

        public override Task FlushAsync(CancellationToken ct) => Task.CompletedTask;
        public override void Flush() { }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => Inner.Length;
        public override long Position { get => Inner.Position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
