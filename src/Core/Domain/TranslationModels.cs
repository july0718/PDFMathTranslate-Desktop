using System.Text.Json;
using System.Text.Json.Serialization;

namespace PDFMathTranslate.Core.Domain;

public sealed record EngineDescriptor(
    string Tag,
    string EngineDir,
    string ExePath,
    string PythonPath);

public enum WatermarkMode
{
    Watermarked,
    NoWatermark,
    Both
}

public sealed record TranslationOptions
{
    public string LangIn { get; init; } = "en";
    public string LangOut { get; init; } = "ko";
    public string? Pages { get; init; }
    public bool OutputMono { get; init; } = true;
    public bool OutputDual { get; init; } = true;
    public bool DualTranslateFirst { get; init; }
    public bool UseAlternatingPagesDual { get; init; }
    public WatermarkMode WatermarkMode { get; init; } = WatermarkMode.Watermarked;
    public int Qps { get; init; } = 4;
    public int? PoolMaxWorkers { get; init; }
    public bool IgnoreCache { get; init; }
    public string? CustomSystemPrompt { get; init; }
    public IReadOnlyList<string> GlossaryPaths { get; init; } = Array.Empty<string>();
    public bool AutoExtractGlossary { get; init; } = true;
    public bool SaveAutoExtractedGlossary { get; init; }
    public int? MinTextLength { get; init; }
    public string? PrimaryFontFamily { get; init; }
    public bool OnlyIncludeTranslatedPage { get; init; }
    public int? MaxPagesPerPart { get; init; }
    public bool TranslateTableText { get; init; }
    public bool? SkipScannedDetection { get; init; }
    public bool? OcrWorkaround { get; init; }
    public bool? AutoEnableOcrWorkaround { get; init; }
    public bool EnhanceCompatibility { get; init; }
    public bool SkipClean { get; init; }
    public bool DisableRichTextTranslate { get; init; }
    public bool SplitShortLines { get; init; }
    public double? ShortLineSplitFactor { get; init; }
    public string? FormularFontPattern { get; init; }
    public string? FormularCharPattern { get; init; }
    public bool MergeAlternatingLineNumbers { get; init; } = true;
    public bool RemoveNonFormulaLines { get; init; } = true;
    public double? NonFormulaLineIouThreshold { get; init; }
    public double? FigureTableProtectionThreshold { get; init; }
    public bool SkipFormulaOffsetCalculation { get; init; }
    public string? RpcDoclayout { get; init; }
    public IReadOnlyDictionary<string, JsonElement> Extra { get; init; } = new Dictionary<string, JsonElement>();
}

public sealed record TranslationProviderConfig(
    Guid ProfileId,
    string EngineType,
    IReadOnlyDictionary<string, JsonElement> Fields,
    IReadOnlyDictionary<string, string>? SecretRefs = null,
    int? QpsOverride = null,
    int? PoolMaxWorkersOverride = null);

public sealed record TranslationRequest(
    string JobId,
    string InputPath,
    string WorkDir,
    TranslationOptions Options,
    TranslationProviderConfig Provider,
    TranslationProviderConfig? TermProvider = null,
    [property: JsonIgnore] IReadOnlyDictionary<string, string>? Secrets = null);

public sealed record TranslationProgress(
    string Stage,
    int? StageIndex,
    int? StageCount,
    int StageCurrent,
    int StageTotal,
    double Overall,
    int PartIndex,
    int TotalParts,
    DateTimeOffset Timestamp);

public sealed record TokenUsageDetail(
    long Total,
    long Prompt,
    long Completion,
    long CacheHitPrompt);

public sealed record TokenUsage(
    TokenUsageDetail? Main,
    TokenUsageDetail? Term);

public sealed record TranslationResult(
    string? MonoPath,
    string? DualPath,
    string? NoWatermarkMonoPath,
    string? NoWatermarkDualPath,
    string? AutoGlossaryPath,
    double TotalSeconds,
    long? PeakMemoryBytes,
    TokenUsage? TokenUsage,
    IReadOnlyList<string>? FinalPaths = null);

public sealed record TranslationError(
    ErrorCode Code,
    string MessageKey,
    string? EngineErrorType,
    string Detail,
    bool Retryable,
    SuggestedAction SuggestedAction = SuggestedAction.None);

public sealed record LanguageInfo(string Code, string Name);

public sealed record OptionFieldSchema(
    string Section,
    string Name,
    string Type,
    JsonElement? DefaultValue,
    string? Description);

public sealed record BackendCapabilities(
    int ProtocolVersion,
    string BridgeVersion,
    string EngineVersion,
    string BabeldocVersion,
    string Adapter,
    bool SupportsCancel,
    bool SupportsStructuredProgress,
    bool SupportsTokenUsage,
    bool SupportsGlossary,
    bool SupportsAutoGlossary,
    bool SupportsWatermarkBoth,
    bool SupportsPartSplit,
    bool SupportsTableTranslation,
    bool SupportsPauseResume = false,
    IReadOnlyList<LanguageInfo>? Languages = null,
    IReadOnlyList<OptionFieldSchema>? OptionFields = null,
    IReadOnlyList<string>? Warnings = null);

public enum EngineHealthLevel
{
    Healthy,
    Degraded,
    Incompatible,
    NotInstalled,
    Broken
}

public sealed record HealthProblem(string Code, string Detail);

public sealed record EngineHealthStatus(
    EngineHealthLevel Status,
    string? EngineTag,
    string? PythonPath,
    DateTimeOffset CheckedAt,
    long DurationMs,
    IReadOnlyList<HealthProblem> Problems);

public sealed record ProviderFieldSchema(
    string Name,
    string Type,
    bool Required,
    bool IsSecret,
    JsonElement? DefaultValue,
    string? Description);

public sealed record ProviderEntrySchema(
    string EngineType,
    string DisplayName,
    IReadOnlyList<ProviderFieldSchema> Fields);

public sealed record ProviderSchema(
    string EngineVersion,
    IReadOnlyList<ProviderEntrySchema> Providers);

public sealed record LegacyConfigImport(
    string SourcePath,
    string? LangIn,
    string? LangOut,
    int? Qps,
    string? SelectedService,
    IReadOnlyDictionary<string, JsonElement> NonSecretFields,
    IReadOnlyList<string> SecretFieldNames,
    [property: JsonIgnore] IReadOnlyDictionary<string, string>? ConsentedSecrets = null);

public enum BackendLogLevel
{
    Debug,
    Information,
    Warning,
    Error
}

public abstract record BackendEvent;
public sealed record ProgressEvent(TranslationProgress Progress) : BackendEvent;
public sealed record LogEvent(BackendLogLevel Level, string Message) : BackendEvent;
public sealed record ResultEvent(TranslationResult Result) : BackendEvent;
public sealed record ErrorEvent(TranslationError Error) : BackendEvent;
public sealed record CancelledEvent : BackendEvent;
public sealed record ExitedEvent(int ExitCode, bool KilledByHost) : BackendEvent;
