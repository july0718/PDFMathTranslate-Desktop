namespace PDFMathTranslate.Core.Domain;

/// <summary>
/// Translation job lifecycle states (07_TRANSLATION_JOB_STATE_MACHINE.md §1).
/// </summary>
public enum JobState
{
    Queued,
    Starting,
    Running,
    Finalizing,
    Completed,
    CancelRequested,
    Cancelled,
    Failed,
    Interrupted
}
