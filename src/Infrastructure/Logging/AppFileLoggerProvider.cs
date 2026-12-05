using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace PDFMathTranslate.Infrastructure.Logging;

/// <summary>
/// Daily rolling file logger under userdata\logs\app-YYYYMMDD.log with basic secret/path redaction.
/// </summary>
public sealed class AppFileLoggerProvider : ILoggerProvider
{
    private readonly string _logDir;
    private readonly object _gate = new();
    private readonly string _userProfile;

    private static readonly Regex BearerRegex = new(@"(?i)(Bearer\s+)[A-Za-z0-9\-._~+/]+=*", RegexOptions.Compiled);
    private static readonly Regex SkKeyRegex = new(@"\bsk-[A-Za-z0-9\-_]{12,}\b", RegexOptions.Compiled);

    public AppFileLoggerProvider(string logDir)
    {
        _logDir = logDir;
        _userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Directory.CreateDirectory(_logDir);
    }

    public ILogger CreateLogger(string categoryName) => new AppFileLogger(this, categoryName);

    internal void WriteLine(LogLevel level, string category, string message, Exception? exception)
    {
        string sanitized = Redact(message);
        string? exText = exception is null ? null : Redact(exception.ToString());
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

    private string Redact(string input)
    {
        if (string.IsNullOrEmpty(input)) return input;
        string result = BearerRegex.Replace(input, "$1[REDACTED]");
        result = SkKeyRegex.Replace(result, "[REDACTED]");
        if (!string.IsNullOrEmpty(_userProfile))
        {
            result = result.Replace(_userProfile, "<USER>", StringComparison.OrdinalIgnoreCase);
        }
        return result;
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
