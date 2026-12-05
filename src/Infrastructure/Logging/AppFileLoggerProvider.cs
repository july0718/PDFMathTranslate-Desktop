using System.Text;
using Microsoft.Extensions.Logging;

namespace PDFMathTranslate.Infrastructure.Logging;

/// <summary>
/// Daily rolling file logger under userdata\logs\app-YYYYMMDD.log with basic secret/path redaction.
/// </summary>
public sealed class AppFileLoggerProvider : ILoggerProvider
{
    private readonly string _logDir;
    private readonly object _gate = new();
    private readonly LogRedactor _redactor;

    public AppFileLoggerProvider(string logDir, LogRedactor? redactor = null)
    {
        _logDir = logDir;
        _redactor = redactor ?? new LogRedactor();
        Directory.CreateDirectory(_logDir);
    }

    public ILogger CreateLogger(string categoryName) => new AppFileLogger(this, categoryName);

    internal void WriteLine(LogLevel level, string category, string message, Exception? exception)
    {
        string sanitized = _redactor.Redact(message);
        string? exText = exception is null ? null : _redactor.Redact(exception.ToString());
        string timestamp = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz");
        string line = exText is null
            ? $"[{timestamp}] [{level}] [{category}] {sanitized}{Environment.NewLine}"
            : $"[{timestamp}] [{level}] [{category}] {sanitized}{Environment.NewLine}{exText}{Environment.NewLine}";

        string path = Path.Combine(_logDir, $"app-{DateTime.Now:yyyyMMdd}.log");
        lock (_gate)
        {
            try
            {
                File.AppendAllText(path, line, new UTF8Encoding(false));
            }
            catch
            {
                // Logging must never crash the desktop application.
            }
        }
    }

    public void Dispose()
    {
    }

    private sealed class AppFileLogger : ILogger
    {
        private readonly AppFileLoggerProvider _provider;
        private readonly string _category;

        public AppFileLogger(AppFileLoggerProvider provider, string category)
        {
            _provider = provider;
            _category = category;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            _provider.WriteLine(logLevel, _category, formatter(state, exception), exception);
        }
    }
}
