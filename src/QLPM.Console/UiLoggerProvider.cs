using Microsoft.Extensions.Logging;

namespace QLPM.Console;

/// <summary>Đẩy log lên ô nhật ký trong cửa sổ.</summary>
public sealed class UiLoggerProvider(Action<string> sink) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new UiLogger(sink);
    public void Dispose() { }

    private sealed class UiLogger(Action<string> sink) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            string prefix = logLevel >= LogLevel.Warning ? "⚠ " : "";
            sink($"{DateTime.Now:HH:mm:ss}  {prefix}{formatter(state, exception)}");
        }
    }
}
