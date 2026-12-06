using System.Text.Json;
using System.Text.Json.Serialization;

namespace PDFMathTranslate.Core.Domain;

public enum OutputNamingPolicy
{
    EngineDefault,
    Subfolder
}

public enum OutputConflictPolicy
{
    Rename,
    Overwrite,
    Skip
}

public sealed record UiSettings
{
    public string Language { get; init; } = "ko";
    public string Theme { get; init; } = "System";
    public bool MinimizeToTray { get; init; } = true;
    public bool NotifyOnComplete { get; init; } = true;
}

public sealed record TranslationDefaults
{
    public string DefaultLangIn { get; init; } = "en";
    public string DefaultLangOut { get; init; } = "ko";
    public Guid? DefaultProviderProfileId { get; init; }
    public Guid? TermProviderProfileId { get; init; }
    public int? TermQps { get; init; }
    public int? TermPoolMaxWorkers { get; init; }
    public TranslationOptions DefaultOptions { get; init; } = new();
    public string OutputFolder { get; init; } = string.Empty;
    public OutputNamingPolicy OutputNaming { get; init; } = OutputNamingPolicy.EngineDefault;
    public OutputConflictPolicy ConflictPolicy { get; init; } = OutputConflictPolicy.Rename;
    public int MaxConcurrentJobs { get; init; } = 1;
    public bool AutoStartQueue { get; init; } = true;
}

public sealed record ProviderProfile(
    Guid Id,
    string DisplayName,
    string EngineType,
    IReadOnlyDictionary<string, JsonElement> Fields,
    IReadOnlyDictionary<string, string> SecretRefs,
    int? Qps = null,
    int? PoolMaxWorkers = null);

public sealed record GlossaryInfo(
    Guid Id,
    string Name,
    string Path,
    bool EnabledByDefault);

public sealed record LoggingSettings
{
    public string Level { get; init; } = "Information";
    public int KeepDays { get; init; } = 14;
}

public sealed record AdvancedSettings
{
    public int LegacyWebUiPort { get; init; } = 7860;
    public bool LegacyWebUiConsentAccepted { get; init; }
    public bool KeepJobWorkDirOnFailure { get; init; }
    public int BridgeStartTimeoutSec { get; init; } = 60;
}

public sealed record AppSettings
{
    public int SchemaVersion { get; init; } = 1;
    public UiSettings Ui { get; init; } = new();
    public TranslationDefaults Translation { get; init; } = new();
    public IReadOnlyList<ProviderProfile> Providers { get; init; } = Array.Empty<ProviderProfile>();
    public IReadOnlyList<GlossaryInfo> Glossaries { get; init; } = Array.Empty<GlossaryInfo>();
    public LoggingSettings Logging { get; init; } = new();
    public AdvancedSettings Advanced { get; init; } = new();

    [JsonExtensionData]
    public IDictionary<string, JsonElement>? ExtensionData { get; init; }
}

public sealed record TranslationJobSnapshot(
    string Id,
    int Attempt,
    string? ParentId,
    JobState State,
    int Priority,
    string InputPath,
    long? InputSize,
    DateTimeOffset? InputModifiedUtc,
    int? InputPageCount,
    string OutputFolder,
    string EngineTag,
    Guid? ProviderProfileId,
    string ProviderEngineType,
    string ProviderDisplayName,
    DateTimeOffset EnqueuedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    double? ProgressOverall,
    string? ProgressStage,
    TranslationError? Error,
    TranslationResult? Result,
    string? OptionsJson = null);

/// <summary>
/// Persisted job execution payload stored in jobs.options_json.
/// Stores only secret key references (SecretRefs), never plaintext secret values.
/// </summary>
public sealed record PersistedJobPayload(
    TranslationOptions Options,
    IReadOnlyDictionary<string, JsonElement>? ProviderFields = null,
    IReadOnlyDictionary<string, string>? ProviderSecretRefs = null,
    TranslationProviderConfig? TermProvider = null);
