using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFMathTranslate.App.Services;
using PDFMathTranslate.Core.Abstractions;
using PDFMathTranslate.Core.Domain;
using PDFMathTranslate.Core.Services;
using PDFMathTranslate.Core.Validation;

namespace PDFMathTranslate.App.ViewModels;

public sealed record DocumentItemViewModel(
    string FullPath,
    string FileName,
    long FileSizeBytes,
    int? PageCount,
    string? WarningMessage)
{
    public string PageCountDisplay => PageCount.HasValue ? $"{PageCount.Value:N0}p" : "알 수 없음";
    public string FileSizeDisplay => FileSizeBytes >= 1024 * 1024
        ? $"{FileSizeBytes / (1024.0 * 1024.0):F1} MB"
        : $"{Math.Max(1, FileSizeBytes / 1024.0):F0} KB";
}

public sealed record LanguageChoice(string Code, string DisplayName);
public sealed record ProviderChoice(string EngineType, string DisplayName, bool RequiresApiKey, string? SecretFieldName);

public delegate IReadOnlyList<string> MoveOutputsDelegate(TranslationResult result, string outputFolder, OutputConflictPolicy policy);

/// <summary>
/// Phase 3 single-job TranslateViewModel (05_UI_UX_DESIGN.md §3.1).
/// Displays progress strictly as stage name + percentage (never "page n"),
/// exposes no pause/resume UI, and hides deprecated watermark/table_model options (F-03/F-04).
/// </summary>
public sealed partial class TranslateViewModel : ObservableObject
{
    private readonly DocumentService _documentService;
    private readonly SettingsService _settingsService;
    private readonly ISecretStore _secretStore;
    private readonly ITranslationBackend? _backend;
    private readonly MoveOutputsDelegate _moveOutputs;
    private readonly ShellViewModel _shellViewModel;
    private readonly string _jobsWorkRoot;
    private readonly TranslationQueueService? _queueService;
    private ITranslationSession? _activeSession;

    public ObservableCollection<DocumentItemViewModel> Documents { get; } = new();
    public ObservableCollection<string> LastOutputPaths { get; } = new();

    public IReadOnlyList<LanguageChoice> Languages { get; } = new[]
    {
        new LanguageChoice("en", "영어 (en)"),
        new LanguageChoice("ko", "한국어 (ko)"),
        new LanguageChoice("ja", "일본어 (ja)"),
        new LanguageChoice("zh", "중국어 간체 (zh)"),
        new LanguageChoice("zh-TW", "중국어 번체 (zh-TW)"),
        new LanguageChoice("de", "독일어 (de)"),
        new LanguageChoice("fr", "프랑스어 (fr)"),
        new LanguageChoice("es", "스페인어 (es)")
    };

    public IReadOnlyList<ProviderChoice> Providers { get; } = new[]
    {
        new ProviderChoice("SiliconFlowFree", "SiliconFlow Free (무료)", false, null),
        new ProviderChoice("OpenAI", "OpenAI", true, "openai_api_key"),
        new ProviderChoice("DeepL", "DeepL", true, "deepl_auth_key"),
        new ProviderChoice("Gemini", "Google Gemini", true, "gemini_api_key")
    };

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartTranslationCommand))]
    private string _langIn = "en";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartTranslationCommand))]
    private string _langOut = "ko";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsApiKeyRequired))]
    [NotifyCanExecuteChangedFor(nameof(StartTranslationCommand))]
    private ProviderChoice _selectedProvider;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartTranslationCommand))]
    private string _apiKeyInput = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartTranslationCommand))]
    private bool _hasSavedApiKey;

    [ObservableProperty]
    private string _savedApiKeyMask = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartTranslationCommand))]
    private bool _outputMono = true;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartTranslationCommand))]
    private bool _outputDual = true;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartTranslationCommand))]
    private string _pages = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartTranslationCommand))]
    private string _outputFolder = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartTranslationCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelTranslationCommand))]
    private bool _isTranslating;

    [ObservableProperty]
    private double _progressOverall;

    [ObservableProperty]
    private string _progressStageDisplay = string.Empty;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private bool _hasError;

    public bool IsEngineAvailable => _backend is not null;
    public bool IsApiKeyRequired => SelectedProvider.RequiresApiKey;

    public TranslateViewModel(
        DocumentService documentService,
        SettingsService settingsService,
        ISecretStore secretStore,
        ITranslationBackend? backend,
        MoveOutputsDelegate moveOutputs,
        ShellViewModel shellViewModel,
        string jobsWorkRoot,
        TranslationQueueService? queueService = null)
    {
        _documentService = documentService;
        _settingsService = settingsService;
        _secretStore = secretStore;
        _backend = backend;
        _moveOutputs = moveOutputs;
        _shellViewModel = shellViewModel;
        _jobsWorkRoot = jobsWorkRoot;
        _queueService = queueService;

        _selectedProvider = Providers[0];
        _outputFolder = settingsService.Current.Translation.OutputFolder;
        _langIn = settingsService.Current.Translation.DefaultLangIn;
        _langOut = settingsService.Current.Translation.DefaultLangOut;

        if (!IsEngineAvailable)
        {
            ErrorMessage = "번역 엔진이 설치되어 있지 않습니다. 엔진을 설치하거나 개발용 엔진 경로(PMT_ENGINE_ROOT)를 설정해 주세요.";
            HasError = true;
        }

        Documents.CollectionChanged += (_, _) => StartTranslationCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedProviderChanged(ProviderChoice value)
    {
        _ = RefreshSavedKeyStatusAsync(CancellationToken.None);
    }

    public async Task RefreshSavedKeyStatusAsync(CancellationToken ct)
    {
        if (!SelectedProvider.RequiresApiKey || string.IsNullOrEmpty(SelectedProvider.SecretFieldName))
        {
            HasSavedApiKey = false;
            SavedApiKeyMask = string.Empty;
            return;
        }

        string secretKey = BuildSecretKey(SelectedProvider.EngineType, SelectedProvider.SecretFieldName);
        string? existing = await _secretStore.GetAsync(secretKey, ct).ConfigureAwait(false);
        HasSavedApiKey = !string.IsNullOrEmpty(existing);
        SavedApiKeyMask = HasSavedApiKey
            ? (existing!.Length <= 4 ? "••••••••" : "••••••••" + existing[^4..])
            : string.Empty;
        StartTranslationCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    public async Task SaveApiKeyAsync()
    {
        if (!SelectedProvider.RequiresApiKey || string.IsNullOrEmpty(SelectedProvider.SecretFieldName)) return;
        if (string.IsNullOrWhiteSpace(ApiKeyInput)) return;

        string secretKey = BuildSecretKey(SelectedProvider.EngineType, SelectedProvider.SecretFieldName);
        await _secretStore.SetAsync(secretKey, ApiKeyInput.Trim(), CancellationToken.None);
        ApiKeyInput = string.Empty;
        await RefreshSavedKeyStatusAsync(CancellationToken.None);
        StatusMessage = "API 키를 안전하게 저장했습니다 (DPAPI).";
    }

    public async Task AddFilesAsync(IEnumerable<string> paths, CancellationToken ct = default)
    {
        ClearError();
        foreach (string raw in paths)
        {
            DocumentValidationResult res = await _documentService.InspectAndValidateAsync(raw, ct);
            if (!res.IsAccepted || res.Info is null)
            {
                SetError($"추가할 수 없는 파일입니다 ({Path.GetFileName(raw)}): {res.ErrorMessageKey}");
                continue;
            }
            if (Documents.Any(d => string.Equals(d.FullPath, res.NormalizedPath, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            string? warningText = res.WarningMessageKey switch
            {
                "Warning.PdfLikelyEncrypted" => "암호로 보호된 PDF일 수 있습니다",
                "Warning.PdfPageCountUnknown" => "페이지 수를 확인할 수 없음 (번역은 가능)",
                "Warning.LargePdfSplitRecommended" => "대용량 문서(300p 초과)",
                _ => null
            };

            Documents.Add(new DocumentItemViewModel(
                res.NormalizedPath,
                Path.GetFileName(res.NormalizedPath),
                res.Info.FileSizeBytes,
                res.Info.PageCount,
                warningText));
        }
        StartTranslationCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void RemoveDocument(DocumentItemViewModel? item)
    {
        if (item is not null)
        {
            Documents.Remove(item);
        }
    }

    [RelayCommand]
    private void ClearDocuments()
    {
        Documents.Clear();
    }

    [RelayCommand]
    private void SwapLanguages()
    {
        (LangIn, LangOut) = (LangOut, LangIn);
    }

    public bool CanStartTranslation()
    {
        if (!IsEngineAvailable || IsTranslating || Documents.Count == 0) return false;
        if (string.IsNullOrWhiteSpace(OutputFolder)) return false;
        if (SelectedProvider.RequiresApiKey && !HasSavedApiKey && string.IsNullOrWhiteSpace(ApiKeyInput)) return false;

        TranslationOptions opts = BuildCurrentOptions();
        IReadOnlyList<ValidationIssue> issues = TranslationOptionsValidator.Validate(opts, Documents[0].PageCount);
        return !issues.Any(i => !i.IsWarning);
    }

    [RelayCommand(CanExecute = nameof(CanStartTranslation))]
    private async Task StartTranslationAsync()
    {
        if (_backend is null || Documents.Count == 0) return;

        ClearError();
        LastOutputPaths.Clear();

        // Save newly entered API key into DPAPI store before launching bridge, then clear UI box
        var secrets = new Dictionary<string, string>(StringComparer.Ordinal);
        if (SelectedProvider.RequiresApiKey && !string.IsNullOrEmpty(SelectedProvider.SecretFieldName))
        {
            string secretKey = BuildSecretKey(SelectedProvider.EngineType, SelectedProvider.SecretFieldName);
            if (!string.IsNullOrWhiteSpace(ApiKeyInput))
            {
                await _secretStore.SetAsync(secretKey, ApiKeyInput.Trim(), CancellationToken.None);
                ApiKeyInput = string.Empty;
                await RefreshSavedKeyStatusAsync(CancellationToken.None);
            }
            string? resolved = await _secretStore.GetAsync(secretKey, CancellationToken.None);
            if (string.IsNullOrWhiteSpace(resolved))
            {
                SetError("API 키가 필요합니다.");
                return;
            }
            secrets[SelectedProvider.SecretFieldName] = resolved;
        }

        DocumentItemViewModel targetDoc = Documents[0];
        TranslationOptions options = BuildCurrentOptions();
        IReadOnlyList<ValidationIssue> issues = TranslationOptionsValidator.Validate(options, targetDoc.PageCount);
        ValidationIssue? blocking = issues.FirstOrDefault(i => !i.IsWarning);
        if (blocking is not null)
        {
            SetError($"옵션 오류: {blocking.Field} ({blocking.MessageKey})");
            return;
        }

        await _settingsService.UpdateAsync(s => s with
        {
            Translation = s.Translation with
            {
                DefaultLangIn = LangIn,
                DefaultLangOut = LangOut,
                OutputFolder = OutputFolder
            }
        }, CancellationToken.None);

        // Phase 4: when TranslationQueueService is wired, enqueue all added documents into the persistent queue
        if (_queueService is not null)
        {
            var secretRefs = new Dictionary<string, string>(StringComparer.Ordinal);
            if (SelectedProvider.RequiresApiKey && !string.IsNullOrEmpty(SelectedProvider.SecretFieldName))
            {
                secretRefs[SelectedProvider.SecretFieldName] = BuildSecretKey(SelectedProvider.EngineType, SelectedProvider.SecretFieldName);
            }

            var providerCfg = new TranslationProviderConfig(
                SettingsService.DefaultSiliconFlowProfileId,
                SelectedProvider.EngineType,
                new Dictionary<string, JsonElement>(),
                secretRefs);

            int enqueued = 0;
            foreach (DocumentItemViewModel doc in Documents.ToList())
            {
                await _queueService.EnqueueAsync(new EnqueueJobCommand(
                    InputPath: doc.FullPath,
                    InputSize: doc.FileSizeBytes,
                    InputModifiedUtc: File.Exists(doc.FullPath) ? new DateTimeOffset(File.GetLastWriteTimeUtc(doc.FullPath), TimeSpan.Zero) : null,
                    InputPageCount: doc.PageCount,
                    OutputFolder: OutputFolder,
                    Options: options,
                    Provider: providerCfg,
                    ProviderDisplayName: SelectedProvider.DisplayName), CancellationToken.None);
                enqueued++;
            }

            StatusMessage = $"{enqueued}개 작업을 대기열에 추가했습니다. [작업 대기열]에서 진행 상태를 확인하세요.";
            _shellViewModel.UpdateActiveJobSummary($"대기열에 {enqueued}개 작업 추가됨");
            return;
        }

        string jobId = $"{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        string jobOutDir = Path.Combine(_jobsWorkRoot, jobId, "out");
        Directory.CreateDirectory(jobOutDir);

        var request = new TranslationRequest(
            JobId: jobId,
            InputPath: targetDoc.FullPath,
            WorkDir: jobOutDir,
            Options: options,
            Provider: new TranslationProviderConfig(
                SettingsService.DefaultSiliconFlowProfileId,
                SelectedProvider.EngineType,
                new Dictionary<string, JsonElement>()),
            Secrets: secrets);

        IsTranslating = true;
        ProgressOverall = 0;
        ProgressStageDisplay = StageNameLocalizer.Localize(null);
        StatusMessage = $"번역 시작: {targetDoc.FileName}";
        _shellViewModel.UpdateActiveJobSummary($"번역 중: {targetDoc.FileName} 0% ({ProgressStageDisplay})");

        try
        {
            await using ITranslationSession session = await _backend.StartTranslationAsync(request, CancellationToken.None);
            _activeSession = session;

            TranslationResult? finalResult = null;
            bool cancelled = false;

            await foreach (BackendEvent ev in session.ReadEventsAsync(CancellationToken.None))
            {
                switch (ev)
                {
                    case ProgressEvent p:
                        // Monotonic overall display + stage name only (never "page n")
                        double nextOverall = Math.Clamp(Math.Max(ProgressOverall, p.Progress.Overall), 0.0, 100.0);
                        ProgressOverall = nextOverall;
                        ProgressStageDisplay = StageNameLocalizer.Localize(p.Progress.Stage);
                        _shellViewModel.UpdateActiveJobSummary(
                            $"번역 중: {targetDoc.FileName} {ProgressOverall:F0}% ({ProgressStageDisplay})");
                        break;

                    case ResultEvent r:
                        finalResult = r.Result;
                        break;

                    case CancelledEvent:
                        cancelled = true;
                        break;

                    case ErrorEvent err:
                        SetError($"번역 실패 ({err.Error.Code}): {err.Error.Detail}");
                        break;
                }
            }

            await session.WaitForExitAsync(CancellationToken.None);

            if (finalResult is not null)
            {
                IReadOnlyList<string> moved = _moveOutputs(
                    finalResult,
                    OutputFolder,
                    _settingsService.Current.Translation.ConflictPolicy);
                foreach (string p in moved) LastOutputPaths.Add(p);
                ProgressOverall = 100.0;
                ProgressStageDisplay = "완료";
                StatusMessage = moved.Count > 0
                    ? $"번역 완료 ({moved.Count}개 파일 저장됨): {OutputFolder}"
                    : "번역이 완료되었지만 결과 파일이 없습니다.";
                _shellViewModel.UpdateActiveJobSummary($"완료: {targetDoc.FileName}");
            }
            else if (cancelled)
            {
                ProgressStageDisplay = "취소됨";
                StatusMessage = "번역을 취소했습니다.";
                _shellViewModel.UpdateActiveJobSummary(string.Empty);
            }
        }
        catch (Exception ex)
        {
            SetError($"번역 실행 오류: {ex.Message}");
        }
        finally
        {
            _activeSession = null;
            IsTranslating = false;
        }
    }

    [RelayCommand(CanExecute = nameof(IsTranslating))]
    private async Task CancelTranslationAsync()
    {
        ITranslationSession? session = _activeSession;
        if (session is null) return;
        StatusMessage = "취소 요청 중...";
        await session.RequestCancelAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
    }

    private TranslationOptions BuildCurrentOptions()
    {
        PageRangeParseResult parsedPages = PageRangeParser.Parse(Pages, Documents.Count > 0 ? Documents[0].PageCount : null);
        return new TranslationOptions
        {
            LangIn = LangIn,
            LangOut = LangOut,
            Pages = parsedPages.IsValid ? parsedPages.Normalized : Pages,
            OutputMono = OutputMono,
            OutputDual = OutputDual,
            Qps = 4
        };
    }

    private static string BuildSecretKey(string engineType, string fieldName)
        => $"provider/{engineType.ToLowerInvariant()}/{fieldName}";

    private void ClearError()
    {
        HasError = false;
        ErrorMessage = string.Empty;
    }

    private void SetError(string message)
    {
        ErrorMessage = message;
        HasError = true;
    }
}
