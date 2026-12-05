using PDFMathTranslate.Core.Abstractions;
using PDFMathTranslate.Core.Domain;

namespace PDFMathTranslate.Core.Services;

public sealed class HistoryService
{
    private readonly IJobStore _jobStore;

    public HistoryService(IJobStore jobStore)
    {
        _jobStore = jobStore;
    }

    public async Task<IReadOnlyList<TranslationJobSnapshot>> SearchAsync(string? query, int limit, CancellationToken ct)
    {
        IReadOnlyList<TranslationJobSnapshot> all = await _jobStore.ListAsync(stateFilter: null, limit: Math.Max(limit, 200), ct).ConfigureAwait(false);
        IEnumerable<TranslationJobSnapshot> terminal = all.Where(j => JobStateMachine.IsTerminalState(j.State));

        if (!string.IsNullOrWhiteSpace(query))
        {
            string q = query.Trim();
            terminal = terminal.Where(j =>
                j.InputPath.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                j.ProviderDisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                j.State.ToString().Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        return terminal
            .OrderByDescending(j => j.FinishedAt ?? j.EnqueuedAt)
            .Take(limit)
            .ToList();
    }

    public Task DeleteRecordAsync(string jobId, CancellationToken ct)
        => _jobStore.DeleteAsync(jobId, ct);
}
