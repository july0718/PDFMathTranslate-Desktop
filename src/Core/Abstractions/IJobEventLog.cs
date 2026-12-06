namespace PDFMathTranslate.Core.Abstractions;

/// <summary>
/// Writes redacted job lifecycle events (start, stage change, completion, cancellation, error, output paths)
/// to both the application log and the per-job log file.
/// </summary>
public interface IJobEventLog
{
    void LogJobEvent(string jobId, string jobRootDir, string level, string message);
}

public sealed class NullJobEventLog : IJobEventLog
{
    public static readonly NullJobEventLog Instance = new();
    public void LogJobEvent(string jobId, string jobRootDir, string level, string message) { }
}
