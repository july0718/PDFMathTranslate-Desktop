namespace PDFMathTranslate.Core.Domain;

public enum JobTrigger
{
    SlotAcquired,
    FirstProgress,
    ResultArrived,
    FinalizeSucceeded,
    FinalizeFailed,
    ErrorOccurred,
    Cancel,
    CancelledConfirmed,
    AppRestartDetected,
    Retry
}

/// <summary>
/// Pure state machine for TranslationJob transitions (07_TRANSLATION_JOB_STATE_MACHINE.md §2).
/// Disallowed transitions return false and leave state unchanged.
/// </summary>
public static class JobStateMachine
{
    public static bool TryTransition(
        JobState from,
        JobTrigger trigger,
        out JobState to,
        out bool completedBeforeCancel)
    {
        completedBeforeCancel = false;
        JobState? next = (from, trigger) switch
        {
            (JobState.Queued, JobTrigger.SlotAcquired) => JobState.Starting,
            (JobState.Queued, JobTrigger.Cancel) => JobState.Cancelled,

            (JobState.Starting, JobTrigger.FirstProgress) => JobState.Running,
            (JobState.Starting, JobTrigger.ErrorOccurred) => JobState.Failed,
            (JobState.Starting, JobTrigger.Cancel) => JobState.CancelRequested,
            (JobState.Starting, JobTrigger.AppRestartDetected) => JobState.Interrupted,

            (JobState.Running, JobTrigger.ResultArrived) => JobState.Finalizing,
            (JobState.Running, JobTrigger.ErrorOccurred) => JobState.Failed,
            (JobState.Running, JobTrigger.Cancel) => JobState.CancelRequested,
            (JobState.Running, JobTrigger.AppRestartDetected) => JobState.Interrupted,

            (JobState.CancelRequested, JobTrigger.CancelledConfirmed) => JobState.Cancelled,
            (JobState.CancelRequested, JobTrigger.ResultArrived) => JobState.Finalizing,
            (JobState.CancelRequested, JobTrigger.AppRestartDetected) => JobState.Interrupted,

            (JobState.Finalizing, JobTrigger.FinalizeSucceeded) => JobState.Completed,
            (JobState.Finalizing, JobTrigger.FinalizeFailed) => JobState.Failed,
            (JobState.Finalizing, JobTrigger.AppRestartDetected) => JobState.Interrupted,

            (JobState.Failed, JobTrigger.Retry) => JobState.Queued,
            (JobState.Cancelled, JobTrigger.Retry) => JobState.Queued,
            (JobState.Interrupted, JobTrigger.Retry) => JobState.Queued,

            _ => null
        };

        if (next is null)
        {
            to = from;
            return false;
        }

        completedBeforeCancel = from == JobState.CancelRequested && trigger == JobTrigger.ResultArrived;
        to = next.Value;
        return true;
    }

    public static bool IsActiveState(JobState state) => state is
        JobState.Starting or
        JobState.Running or
        JobState.CancelRequested or
        JobState.Finalizing;

    public static bool IsTerminalState(JobState state) => state is
        JobState.Completed or
        JobState.Cancelled or
        JobState.Failed or
        JobState.Interrupted;
}
