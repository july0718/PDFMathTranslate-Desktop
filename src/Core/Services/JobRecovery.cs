using PDFMathTranslate.Core.Abstractions;
using PDFMathTranslate.Core.Domain;

namespace PDFMathTranslate.Core.Services;

public sealed record JobRecoverySummary(
    int RecoveredCompletedCount,
    int InterruptedCount,
    int QueuedCount,
    IReadOnlyList<TranslationJobSnapshot> LoadedJobs);

/// <summary>
/// Recovers persisted active/queued jobs on startup after crash or reboot (07_TRANSLATION_JOB_STATE_MACHINE.md §8).
/// - Finalizing with valid %PDF- outputs in out\ -> moves outputs and marks Completed.
/// - Starting/Running/CancelRequested/Finalizing (without valid outputs) -> Interrupted.
/// - Queued -> kept as Queued (caller starts queue paused so no unattended billing occurs).
/// </summary>
public sealed class JobRecovery
{
    private readonly IJobStore _jobStore;
    private readonly IPdfInspector _pdfInspector;
    private readonly FinalizeOutputsDelegate _finalizeOutputs;
    private readonly IClock _clock;
    private readonly string _jobsWorkRoot;
    private readonly IJobEventLog? _eventLog;

    public JobRecovery(
        IJobStore jobStore,
        IPdfInspector pdfInspector,
        FinalizeOutputsDelegate finalizeOutputs,
        IClock clock,
        string jobsWorkRoot,
        IJobEventLog? eventLog = null)
    {
        _jobStore = jobStore;
        _pdfInspector = pdfInspector;
        _finalizeOutputs = finalizeOutputs;
        _clock = clock;
        _jobsWorkRoot = jobsWorkRoot;
        _eventLog = eventLog;
    }

    public async Task<JobRecoverySummary> RunAsync(CancellationToken ct)
    {
        IReadOnlyList<TranslationJobSnapshot> all = await _jobStore.ListAsync(stateFilter: null, limit: 500, ct).ConfigureAwait(false);
        int recoveredCompleted = 0;
        int interrupted = 0;
        int queued = 0;
        var updatedList = new List<TranslationJobSnapshot>(all.Count);

        foreach (TranslationJobSnapshot job in all)
        {
            if (job.State == JobState.Queued)
            {
                queued++;
                updatedList.Add(job);
                continue;
            }

            if (!JobStateMachine.IsActiveState(job.State))
            {
                updatedList.Add(job);
                continue;
            }

            if (job.State == JobState.Finalizing)
            {
                TranslationJobSnapshot? recovered = await TryRecoverFinalizingJobAsync(job, ct).ConfigureAwait(false);
                if (recovered is not null)
                {
                    recoveredCompleted++;
                    updatedList.Add(recovered);
                    continue;
                }
            }

            if (JobStateMachine.TryTransition(job.State, JobTrigger.AppRestartDetected, out JobState next, out _))
            {
                TranslationJobSnapshot marked = job with
                {
                    State = next,
                    FinishedAt = _clock.UtcNow,
                    Error = new TranslationError(
                        ErrorCode.Interrupted,
                        "Error.Interrupted",
                        null,
                        $"이전 세션 종료로 중단됨 (이전 상태: {job.State})",
                        Retryable: true)
                };
                await _jobStore.UpsertAsync(marked, job.OptionsJson ?? "{}", ct).ConfigureAwait(false);
                _eventLog?.LogJobEvent(
                    job.Id,
                    Path.Combine(_jobsWorkRoot, job.Id),
                    "Warning",
                    $"Recovered: {job.Id} {job.State} → {marked.State}");
                interrupted++;
                updatedList.Add(marked);
            }
            else
            {
                updatedList.Add(job);
            }
        }

        return new JobRecoverySummary(recoveredCompleted, interrupted, queued, updatedList);
    }

    private async Task<TranslationJobSnapshot?> TryRecoverFinalizingJobAsync(TranslationJobSnapshot job, CancellationToken ct)
    {
        string outDir = Path.Combine(_jobsWorkRoot, job.Id, "out");
        if (!Directory.Exists(outDir)) return null;

        var validPdfs = new List<string>();
        foreach (string file in Directory.EnumerateFiles(outDir, "*.pdf"))
        {
            PdfDocumentInfo info = await _pdfInspector.InspectAsync(file, ct).ConfigureAwait(false);
            if (info.IsValidPdfHeader && info.FileSizeBytes > 0)
            {
                validPdfs.Add(file);
            }
        }

        if (validPdfs.Count == 0) return null;

        string? mono = validPdfs.FirstOrDefault(p => Path.GetFileName(p).Contains("mono", StringComparison.OrdinalIgnoreCase)) ?? validPdfs[0];
        string? dual = validPdfs.FirstOrDefault(p => Path.GetFileName(p).Contains("dual", StringComparison.OrdinalIgnoreCase));
        if (string.Equals(mono, dual, StringComparison.OrdinalIgnoreCase)) dual = null;

        var raw = new TranslationResult(mono, dual, null, null, null, 0, null, null);
        IReadOnlyList<string> moved = _finalizeOutputs(raw, job.OutputFolder, OutputConflictPolicy.Rename);
        if (moved.Count == 0) return null;

        if (!JobStateMachine.TryTransition(job.State, JobTrigger.FinalizeSucceeded, out JobState completedState, out _))
            return null;

        TranslationJobSnapshot recovered = job with
        {
            State = completedState,
            ProgressOverall = 100.0,
            ProgressStage = "복구 완료",
            FinishedAt = _clock.UtcNow,
            Result = raw with { FinalPaths = moved }
        };
        await _jobStore.UpsertAsync(recovered, job.OptionsJson ?? "{}", ct).ConfigureAwait(false);
        _eventLog?.LogJobEvent(
            job.Id,
            Path.Combine(_jobsWorkRoot, job.Id),
            "Information",
            $"Recovered: {job.Id} {job.State} → {recovered.State}");
        return recovered;
    }
}
