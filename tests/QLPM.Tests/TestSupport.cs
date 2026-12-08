using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace QLPM.Tests;

internal sealed class TempDir : IDisposable
{
    public TempDir() => Directory.CreateDirectory(Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "qlpm-test-" + Guid.NewGuid().ToString("N")));
    public string Path { get; }
    public string File(string name) => System.IO.Path.Combine(Path, name);
    public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } }
}

/// <summary>Đồng hồ giả để test hết hạn/lệch giờ.</summary>
internal sealed class FakeTime(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

internal static class SharedFile
{
    /// <summary>Đọc file đang được ghi (nhật ký GV): File.ReadAllText không cho chia sẻ ghi nên có lúc lỗi "đang dùng".</summary>
    public static string ReadAllText(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs);
        return reader.ReadToEnd();
    }

    /// <summary>Xóa file, thử lại vài lần nếu luồng khác còn đang ghi nốt.</summary>
    public static void Delete(string path)
    {
        for (int i = 0; ; i++)
        {
            try { File.Delete(path); return; }
            catch (IOException) when (i < 50) { Thread.Sleep(20); }
        }
    }
}

internal static class Log
{
    public static ILogger Null => NullLogger.Instance;
}

internal static class Wait
{
    public static async Task UntilAsync(Func<bool> condition, TimeSpan timeout, string what)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(50);
        }
        Assert.Fail("Hết thời gian chờ: " + what);
    }
}
