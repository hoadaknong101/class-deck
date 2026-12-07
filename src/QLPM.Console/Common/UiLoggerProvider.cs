using Microsoft.Extensions.Logging;

namespace QLPM.Console.Common;

/// <summary>Đẩy log (từ mức Information) lên trang Nhật ký hoạt động.</summary>
public sealed class UiLoggerProvider(Action<LogEntry> sink) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new UiLogger(sink);
    public void Dispose() { }

    private sealed class UiLogger(Action<LogEntry> sink) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            sink(new LogEntry(DateTimeOffset.Now, logLevel, formatter(state, exception)));
        }
    }
}

/// <summary>Một dòng trên trang Nhật ký hoạt động.</summary>
public sealed record LogEntry(DateTimeOffset Time, LogLevel Level, string Text)
{
    public string TimeText => Time.ToLocalTime().ToString(Time.ToLocalTime().Date == DateTime.Today ? "HH:mm:ss" : "dd/MM/yyyy HH:mm:ss");
    public string LevelKey => Level >= LogLevel.Error ? "error" : Level == LogLevel.Warning ? "warn" : "info";
    public string LevelText => LevelKey switch { "error" => "Lỗi", "warn" => "Cảnh báo", _ => "Thông tin" };
}
