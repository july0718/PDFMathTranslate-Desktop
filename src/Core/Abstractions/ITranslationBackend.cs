using PDFMathTranslate.Core.Domain;

namespace PDFMathTranslate.Core.Abstractions;

/// <summary>
/// Backend abstraction for engine translation execution (08_INTERFACE_SPECIFICATION.md A.1).
/// </summary>
public interface ITranslationBackend
{
    EngineDescriptor Engine { get; }
    Task<BackendCapabilities> GetCapabilitiesAsync(bool refresh, CancellationToken ct);
    Task<EngineHealthStatus> CheckHealthAsync(CancellationToken ct);
    Task<ProviderSchema> DescribeProvidersAsync(CancellationToken ct);
    Task<LegacyConfigImport> ImportLegacyConfigAsync(string tomlPath, CancellationToken ct);
    Task<LegacyConfigImport> ImportLegacyConfigAsync(string tomlPath, bool includeSecrets, CancellationToken ct)
        => ImportLegacyConfigAsync(tomlPath, ct);
    Task<ITranslationSession> StartTranslationAsync(TranslationRequest request, CancellationToken ct);
}

public interface ITranslationSession : IAsyncDisposable
{
    string JobId { get; }
    IAsyncEnumerable<BackendEvent> ReadEventsAsync(CancellationToken ct);
    Task RequestCancelAsync(TimeSpan grace, CancellationToken ct);
    Task<int> WaitForExitAsync(CancellationToken ct);
}
