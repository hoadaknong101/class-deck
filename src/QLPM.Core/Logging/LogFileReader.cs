using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace QLPM.Core.Logging;

/// <summary>Một dòng nhật ký đã đọc lại từ file của <see cref="FileLoggerProvider"/>.</summary>
public sealed record LogFileEntry(DateTimeOffset Time, LogLevel Level, string Category, string Text);

/// <summary>Đọc lại nhật ký các lần chạy trước (để xem và lọc theo thời gian trong Console).</summary>
public static partial class LogFileReader
{
    [GeneratedRegex(@"^(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3} [+-]\d\d:\d\d) \[(\w{4})\] ([^:]+): (.*)$")]
    private static partial Regex LinePattern();

    public static LogFileEntry? ParseLine(string line)
    {
        var m = LinePattern().Match(line);
        if (!m.Success) return null; // dòng tiếp theo của exception, hoặc dòng hỏng
        if (!DateTimeOffset.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var time)) return null;
        var level = m.Groups[2].Value switch
        {
            "TRAC" => LogLevel.Trace,
            "DEBU" => LogLevel.Debug,
            "INFO" => LogLevel.Information,
            "WARN" => LogLevel.Warning,
            "ERRO" => LogLevel.Error,
            "CRIT" => LogLevel.Critical,
            _ => LogLevel.None,
        };
        return level == LogLevel.None ? null : new LogFileEntry(time, level, m.Groups[3].Value, m.Groups[4].Value);
    }

    /// <summary>Tối đa <paramref name="max"/> dòng gần nhất từ mức <paramref name="minLevel"/>, cũ trước mới sau (đọc cả file xoay vòng .1).</summary>
    public static IReadOnlyList<LogFileEntry> ReadRecent(string path, int max, LogLevel minLevel = LogLevel.Information)
    {
        var result = new Queue<LogFileEntry>();
        foreach (var file in new[] { path + ".1", path })
        {
            if (!File.Exists(file)) continue;
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                while (reader.ReadLine() is { } line)
                {
                    if (ParseLine(line) is not { } entry || entry.Level < minLevel) continue;
                    result.Enqueue(entry);
                    if (result.Count > max) result.Dequeue();
                }
            }
            catch (IOException)
            {
                // file đang bị khóa: bỏ qua lịch sử, không ảnh hưởng nhật ký mới
            }
        }
        return result.ToList();
    }
}
