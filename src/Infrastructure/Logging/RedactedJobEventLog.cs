using System.Text;
using Microsoft.Extensions.Logging;
using PDFMathTranslate.Core.Abstractions;

namespace PDFMathTranslate.Infrastructure.Logging;

/// <summary>
/// Logs redacted job lifecycle events to both the application logger (daily app-*.log)
/// and the per-job log file (userdata\jobs\<jobId>\job.log).
/// </summary>
public sealed class RedactedJobEventLog : IJobEventLog
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly ILogger<RedactedJobEventLog> _logger;
    private readonly LogRedactor _redactor;
    private readonly object _fileGate = new();

    public RedactedJobEventLog(ILogger<RedactedJobEventLog> logger, LogRedactor redactor)
    {
        _logger = logger;
        _redactor = redactor;
    }

    public void LogJobEvent(string jobId, string jobRootDir, string level, string message)
    {
        string safe = _redactor.Redact(message);
        LogLevel logLevel = level.Equals("Error", StringComparison.OrdinalIgnoreCase)
            ? LogLevel.Error
            : (level.Equals("Warning", StringComparison.OrdinalIgnoreCase) ? LogLevel.Warning : LogLevel.Information);

        _logger.Log(logLevel, "[Job:{JobId}] {Message}", jobId, safe);

        try
        {
            Directory.CreateDirectory(jobRootDir);
            string jobLogPath = Path.Combine(jobRootDir, "job.log");
            string line = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz}] [{level}] {safe}{Environment.NewLine}";
            lock (_fileGate)
            {
                using var fs = new FileStream(jobLogPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                using var sw = new StreamWriter(fs, Utf8NoBom);
                sw.Write(line);
            }
        }
        catch
        {
            // Logging must never fail job execution.
        }
    }
}
