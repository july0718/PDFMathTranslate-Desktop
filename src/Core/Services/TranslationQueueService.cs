using PDFMathTranslate.Core.Domain;

namespace PDFMathTranslate.Core.Services;

/// <summary>
/// Application service facade for managing the translation queue.
/// </summary>
public sealed class TranslationQueueService
{
    private readonly JobCoordinator _coordinator;

    public bool IsPaused => _coordinator.IsPaused;
    public event Action<TranslationJobSnapshot>? JobChanged;

    public TranslationQueueService(JobCoordinator coordinator)
    {
        _coordinator = coordinator;
        _coordinator.JobChanged += snap => JobChanged?.Invoke(snap);
    }

    public Task<TranslationJobSnapshot> EnqueueAsync(EnqueueJobCommand command, CancellationToken ct)
        => _coordinator.EnqueueAsync(command, ct);

    public IReadOnlyList<TranslationJobSnapshot> GetSnapshots() => _coordinator.GetSnapshots();
    public string GetEtaDisplay(string jobId) => _coordinator.GetEtaDisplay(jobId);
    public void PauseQueue() => _coordinator.PauseQueue();
    public void ResumeQueue() => _coordinator.ResumeQueue();
    public bool MoveToTop(string jobId) => _coordinator.MoveToTop(jobId);
    public Task<bool> CancelAsync(string jobId, CancellationToken ct) => _coordinator.CancelAsync(jobId, ct);
    public Task<bool> RetryAsync(string jobId, CancellationToken ct) => _coordinator.RetryAsync(jobId, ct);
    public int ClearCompleted() => _coordinator.ClearTerminalFromMemory();
}
