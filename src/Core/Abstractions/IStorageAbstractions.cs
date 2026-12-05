using PDFMathTranslate.Core.Domain;

namespace PDFMathTranslate.Core.Abstractions;

public interface IJobStore
{
    Task InitializeAsync(CancellationToken ct);
    Task UpsertAsync(TranslationJobSnapshot job, string optionsJson, CancellationToken ct);
    Task<TranslationJobSnapshot?> GetByIdAsync(string jobId, CancellationToken ct);
    Task<IReadOnlyList<TranslationJobSnapshot>> ListAsync(JobState? stateFilter, int limit, CancellationToken ct);
    Task DeleteAsync(string jobId, CancellationToken ct);
}

public interface ISettingsStore
{
    Task<AppSettings> LoadAsync(CancellationToken ct);
    Task SaveAsync(AppSettings settings, CancellationToken ct);
}

public interface ISecretStore
{
    Task<string?> GetAsync(string key, CancellationToken ct);
    Task SetAsync(string key, string value, CancellationToken ct);
    Task DeleteAsync(string key, CancellationToken ct);
    Task<IReadOnlyList<string>> ListKeysAsync(CancellationToken ct);
}
