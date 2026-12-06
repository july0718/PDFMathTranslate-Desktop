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

public sealed partial class SelectableGlossaryItem : ObservableObject
{
    public Guid Id { get; }
    public string Name { get; }
    public string Path { get; }
    public bool Exists { get; }
    internal bool LastEnabledByDefault { get; }

    [ObservableProperty]
    private bool _isSelected;

    public string DisplayLabel => Exists ? Name : $"{Name} (파일 없음)";

    public SelectableGlossaryItem(Guid id, string name, string path, bool isSelected, bool exists, bool enabledByDefault)
    {
        Id = id;
        Name = name;
        Path = path;
        _isSelected = isSelected;
        Exists = exists;
        LastEnabledByDefault = enabledByDefault;
    }
}

public delegate IReadOnlyList<string> MoveOutputsDelegate(TranslationResult result, string outputFolder, OutputConflictPolicy policy);

/// <summary>
/// Translate page ViewModel (05_UI_UX_DESIGN.md §3.1).
/// Selects translation service strictly from saved SettingsService.Current.Providers profiles
/// (API keys are managed only in Settings), displays managed glossaries synced from
/// SettingsService.Current.Glossaries, shows progress strictly as stage name + percentage
/// (never "page n"), exposes no pause/resume UI, and hides deprecated watermark/table_model (F-03/F-04).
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
    private readonly IUiRefreshTimer? _refreshTimer;
    private readonly SynchronizationContext? _uiSyncContext;
    private ITranslationSession? _activeSession;
    private string? _activeQueueJobId;
    private int _queueProgressDirty;
    private Guid? _selectedProfileId;
    private bool _isSyncingSettings;

    public event Action<string, string, bool>? NotificationRequested;

    public ObservableCollection<DocumentItemViewModel> Documents { get; } = new();
    public ObservableCollection<string> LastOutputPaths { get; } = new();
    public ObservableCollection<SelectableGlossaryItem> ManagedGlossaries { get; } = new();
    public ObservableCollection<string> AttachedGlossaryPaths { get; } = new();
    public ObservableCollection<ProviderProfile> SavedProfiles { get; } = new();

    public bool HasManagedGlossaries => ManagedGlossaries.Count > 0;
    public bool HasNoManagedGlossaries => ManagedGlossaries.Count == 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartTranslationCommand))]
    private ProviderProfile? _selectedSavedProfile;

    partial void OnSelectedSavedProfileChanged(ProviderProfile? value)
    {
        if (!_isSyncingSettings && value is not null)
        {
            _selectedProfileId = value.Id;
        }
    }

    // Advanced options (06_FEATURE_MAPPING.md A-items; watermark_output_mode F-03 & table_model F-04 excluded)
    [ObservableProperty] private bool _autoExtractGlossary = true;
    [ObservableProperty] private bool _saveAutoExtractedGlossary;
    [ObservableProperty] private bool _onlyIncludeTranslatedPage;
    [ObservableProperty] private bool _dualTranslateFirst;
    [ObservableProperty] private bool _useAlternatingPagesDual;
    [ObservableProperty] private string _customSystemPrompt = string.Empty;
    [ObservableProperty] private int? _minTextLength = 5;
    [ObservableProperty] private string _rpcDoclayout = string.Empty;
    [ObservableProperty] private string _primaryFontFamily = string.Empty;
    [ObservableProperty] private bool _skipClean;
    [ObservableProperty] private bool _disableRichTextTranslate;
    [ObservableProperty] private bool _enhanceCompatibility;
    [ObservableProperty] private bool _splitShortLines;
    [ObservableProperty] private double _shortLineSplitFactor = 0.8;
    [ObservableProperty] private bool _translateTableText = true;
    [ObservableProperty] private bool _skipScannedDetection;
    [ObservableProperty] private bool _ocrWorkaround;
    [ObservableProperty] private bool _autoEnableOcrWorkaround;
    [ObservableProperty] private int? _maxPagesPerPart;
    [ObservableProperty] private string _formularFontPattern = string.Empty;
    [ObservableProperty] private string _formularCharPattern = string.Empty;
    [ObservableProperty] private bool _ignoreCache;
    [ObservableProperty] private bool _mergeAlternatingLineNumbers = true;
    [ObservableProperty] private bool _removeNonFormulaLines = true;
    [ObservableProperty] private double _nonFormulaLineIouThreshold = 0.9;
    [ObservableProperty] private double _figureTableProtectionThreshold = 0.9;
    [ObservableProperty] private bool _skipFormulaOffsetCalculation;
    [ObservableProperty] private int _qps = 4;
    [ObservableProperty] private int? _poolMaxWorkers;

    partial void OnEnhanceCompatibilityChanged(bool value)
    {
        // Upstream pdf2zh_next/gui.py linked checkbox behavior: enabling enhance_compatibility forces skip_clean & disable_rich_text_translate.
        if (value)
        {
            SkipClean = true;
            DisableRichTextTranslate = true;
        }
    }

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

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartTranslationCommand))]
    private string _langIn = "en";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartTranslationCommand))]
    private string _langOut = "ko";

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
    [NotifyCanExecuteChangedFor(nameof(StartTranslationCommand))]
    private bool _isEnqueueing;

    [ObservableProperty]
    private bool _isNotificationOpen;

    [ObservableProperty]
    private string _notificationTitle = string.Empty;

    [ObservableProperty]
    private string _notificationMessage = string.Empty;

    [ObservableProperty]
    private bool _isNotificationWarning;

    public bool HasQueueService => _queueService is not null;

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

    public TranslateViewModel(
        DocumentService documentService,
        SettingsService settingsService,
        ISecretStore secretStore,
        ITranslationBackend? backend,
        MoveOutputsDelegate moveOutputs,
        ShellViewModel shellViewModel,
        string jobsWorkRoot,
        TranslationQueueService? queueService = null,
        IUiRefreshTimer? refreshTimer = null)
    {
        _documentService = documentService;
        _settingsService = settingsService;
        _secretStore = secretStore;
        _backend = backend;
        _moveOutputs = moveOutputs;
        _shellViewModel = shellViewModel;
        _jobsWorkRoot = jobsWorkRoot;
        _queueService = queueService;
        _refreshTimer = refreshTimer;
        _uiSyncContext = SynchronizationContext.Current;

        _outputFolder = settingsService.Current.Translation.OutputFolder;
        _langIn = settingsService.Current.Translation.DefaultLangIn;
        _langOut = settingsService.Current.Translation.DefaultLangOut;
        SyncFromSettings();
        _settingsService.SettingsChanged += _ => PostToUi(SyncFromSettings);

        if (!IsEngineAvailable)
        {
            ErrorMessage = "번역 엔진이 설치되어 있지 않습니다. 엔진을 설치하거나 개발용 엔진 경로(PMT_ENGINE_ROOT)를 설정해 주세요.";
            HasError = true;
        }

        Documents.CollectionChanged += (_, _) => StartTranslationCommand.NotifyCanExecuteChanged();

        if (_queueService is not null)
        {
            _queueService.JobChanged += OnQueueJobChanged;
            if (_refreshTimer is not null)
            {
                _refreshTimer.Tick += OnRefreshTick;
                _refreshTimer.Start();
            }
            RefreshQueueProgressNow();
        }
    }

    private void PostToUi(Action action)
    {
        if (_uiSyncContext is null || ReferenceEquals(SynchronizationContext.Current, _uiSyncContext))
        {
            action();
        }
        else
        {
            _uiSyncContext.Post(_ => action(), null);
        }
    }

    public void SyncOutputFolderFromSettings()
    {
        OutputFolder = _settingsService.Current.Translation.OutputFolder;
    }

    public void SyncFromSettings()
    {
        AppSettings cur = _settingsService.Current;

        // Preserve user's explicit selection if that profile still exists; otherwise use DefaultProviderProfileId.
        Guid? targetProfileId = (_selectedProfileId.HasValue && cur.Providers.Any(p => p.Id == _selectedProfileId.Value))
            ? _selectedProfileId.Value
            : (cur.Translation.DefaultProviderProfileId is Guid defId && cur.Providers.Any(p => p.Id == defId)
                ? defId
                : cur.Providers.FirstOrDefault()?.Id);

        _isSyncingSettings = true;
        try
        {
            // Sync SavedProfiles IN PLACE (no Clear()) so WPF ComboBox never loses/jumps its selection
            // when a new profile is added or imported in Settings.
            var incomingIds = new HashSet<Guid>(cur.Providers.Select(p => p.Id));
            for (int i = SavedProfiles.Count - 1; i >= 0; i--)
            {
                if (!incomingIds.Contains(SavedProfiles[i].Id))
                {
                    SavedProfiles.RemoveAt(i);
                }
            }

            for (int i = 0; i < cur.Providers.Count; i++)
            {
                ProviderProfile incoming = cur.Providers[i];
                if (i < SavedProfiles.Count && SavedProfiles[i].Id == incoming.Id)
                {
                    if (!ReferenceEquals(SavedProfiles[i], incoming))
                    {
                        SavedProfiles[i] = incoming;
                    }
                }
                else
                {
                    int existingIdx = -1;
                    for (int j = i + 1; j < SavedProfiles.Count; j++)
                    {
                        if (SavedProfiles[j].Id == incoming.Id)
                        {
                            existingIdx = j;
                            break;
                        }
                    }
                    if (existingIdx >= 0)
                    {
                        SavedProfiles.Move(existingIdx, i);
                        if (!ReferenceEquals(SavedProfiles[i], incoming))
                        {
                            SavedProfiles[i] = incoming;
                        }
                    }
                    else
                    {
                        SavedProfiles.Insert(i, incoming);
                    }
                }
            }

            ProviderProfile? target = targetProfileId.HasValue
                ? SavedProfiles.FirstOrDefault(p => p.Id == targetProfileId.Value)
                : SavedProfiles.FirstOrDefault();
            SelectedSavedProfile = target;
            _selectedProfileId = target?.Id;
            // Ensure WPF ComboBox re-syncs even if reference equality matched the old backing value
            OnPropertyChanged(nameof(SelectedSavedProfile));

            // Sync ManagedGlossaries IN PLACE so concurrent readers never observe an empty mid-Clear list,
            // preserving user's manual checkbox state unless EnabledByDefault changed in Settings/GlossaryPage.
            var desiredList = new List<(GlossaryInfo Info, string NormPath)>();
            var desiredPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (GlossaryInfo info in cur.Glossaries)
            {
                if (string.IsNullOrWhiteSpace(info.Path)) continue;
                string norm = NormalizePathSafe(info.Path);
                if (desiredPaths.Add(norm))
                {
                    desiredList.Add((info, norm));
                }
            }

            for (int i = ManagedGlossaries.Count - 1; i >= 0; i--)
            {
                if (!desiredPaths.Contains(NormalizePathSafe(ManagedGlossaries[i].Path)))
                {
                    ManagedGlossaries.RemoveAt(i);
                }
            }

            for (int i = 0; i < desiredList.Count; i++)
            {
                var (info, norm) = desiredList[i];
                string displayName = string.IsNullOrWhiteSpace(info.Name) ? Path.GetFileNameWithoutExtension(norm) : info.Name;
                bool exists = File.Exists(norm);

                int existingIdx = -1;
                for (int j = 0; j < ManagedGlossaries.Count; j++)
                {
                    if (string.Equals(NormalizePathSafe(ManagedGlossaries[j].Path), norm, StringComparison.OrdinalIgnoreCase))
                    {
                        existingIdx = j;
                        break;
                    }
                }

                if (existingIdx >= 0)
                {
                    SelectableGlossaryItem existing = ManagedGlossaries[existingIdx];
                    bool keepSelected = existing.LastEnabledByDefault == info.EnabledByDefault
                        ? existing.IsSelected
                        : info.EnabledByDefault;

                    if (existingIdx != i)
                    {
                        ManagedGlossaries.Move(existingIdx, i);
                    }

                    if (existing.Name != displayName ||
                        existing.Exists != exists ||
                        existing.LastEnabledByDefault != info.EnabledByDefault)
                    {
                        ManagedGlossaries[i] = new SelectableGlossaryItem(
                            info.Id, displayName, norm, keepSelected, exists, info.EnabledByDefault);
                    }
                }
                else
                {
                    ManagedGlossaries.Insert(i, new SelectableGlossaryItem(
                        info.Id, displayName, norm, info.EnabledByDefault, exists, info.EnabledByDefault));
                }
            }

            OnPropertyChanged(nameof(HasManagedGlossaries));
            OnPropertyChanged(nameof(HasNoManagedGlossaries));
        }
        finally
        {
            _isSyncingSettings = false;
        }
    }

    public void AttachGlossary(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;
        string full = NormalizePathSafe(filePath);
        if (!AttachedGlossaryPaths.Any(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase)))
        {
            AttachedGlossaryPaths.Add(full);
        }
    }

    [RelayCommand]
    private void RemoveAttachedGlossary(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path)) AttachedGlossaryPaths.Remove(path);
    }

    private void OnQueueJobChanged(TranslationJobSnapshot _)
    {
        if (_refreshTimer is not null)
        {
            Interlocked.Exchange(ref _queueProgressDirty, 1);
        }
        else
        {
            PostToUi(RefreshQueueProgressNow);
        }
    }

    private void OnRefreshTick(object? sender, EventArgs e)
    {
        if (Interlocked.Exchange(ref _queueProgressDirty, 0) == 1)
        {
            RefreshQueueProgressNow();
        }
    }

    public void RefreshQueueProgressNow()
    {
        if (_queueService is null) return;
        IReadOnlyList<TranslationJobSnapshot> jobs = _queueService.GetSnapshots();
        TranslationJobSnapshot? active = jobs.FirstOrDefault(j => JobStateMachine.IsActiveState(j.State));
        if (active is not null)
        {
            _activeQueueJobId = active.Id;
            IsTranslating = true;
            ProgressStageDisplay = $"{Path.GetFileName(active.InputPath)} — {StageNameLocalizer.Localize(active.ProgressStage)}";
            ProgressOverall = Math.Clamp(active.ProgressOverall ?? 0.0, 0.0, 100.0);
            return;
        }

        _activeQueueJobId = null;
        IsTranslating = false;

        int queuedCount = jobs.Count(j => j.State == JobState.Queued);
        if (queuedCount > 0)
        {
            ProgressStageDisplay = $"대기 중 ({queuedCount}개)";
            ProgressOverall = 0.0;
            return;
        }

        TranslationJobSnapshot? latestCompleted = jobs
            .Where(j => j.State == JobState.Completed)
            .OrderByDescending(j => j.FinishedAt)
            .FirstOrDefault();
        if (latestCompleted is not null)
        {
            ProgressStageDisplay = $"{Path.GetFileName(latestCompleted.InputPath)} — 완료";
            ProgressOverall = 100.0;
            if (latestCompleted.Result?.FinalPaths is { Count: > 0 } paths)
            {
                LastOutputPaths.Clear();
                foreach (string p in paths) LastOutputPaths.Add(p);
            }
        }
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
        if (!IsEngineAvailable || IsEnqueueing || Documents.Count == 0) return false;
        if (_queueService is null && IsTranslating) return false;
        if (string.IsNullOrWhiteSpace(OutputFolder)) return false;
        if (SelectedSavedProfile is null) return false;

        TranslationOptions opts = BuildCurrentOptions();
        IReadOnlyList<ValidationIssue> issues = TranslationOptionsValidator.Validate(opts, Documents[0].PageCount);
        return !issues.Any(i => !i.IsWarning);
    }

    [RelayCommand(CanExecute = nameof(CanStartTranslation))]
    private async Task StartTranslationAsync()
    {
        if (_backend is null || Documents.Count == 0 || SelectedSavedProfile is null) return;

        ClearError();
        LastOutputPaths.Clear();

        ProviderProfile profile = SelectedSavedProfile;
        DocumentItemViewModel targetDoc = Documents[0];
        TranslationOptions options = BuildCurrentOptions();
        IReadOnlyList<ValidationIssue> issues = TranslationOptionsValidator.Validate(options, targetDoc.PageCount);
        ValidationIssue? blocking = issues.FirstOrDefault(i => !i.IsWarning);
        if (blocking is not null)
        {
            SetError($"옵션 오류: {blocking.Field} ({blocking.MessageKey})");
            return;
        }

        // Validate attached glossaries exist before starting or enqueuing
        string? glossaryErr = GlossaryService.ValidateAttachedPathsExist(options.GlossaryPaths);
        if (!string.IsNullOrEmpty(glossaryErr))
        {
            SetError(glossaryErr);
            return;
        }

        await _settingsService.UpdateAsync(s => s with
        {
            Translation = s.Translation with
            {
                DefaultLangIn = LangIn,
                DefaultLangOut = LangOut,
                DefaultProviderProfileId = profile.Id,
                OutputFolder = OutputFolder
            }
        }, CancellationToken.None);

        var providerCfg = new TranslationProviderConfig(
            profile.Id,
            profile.EngineType,
            new Dictionary<string, JsonElement>(profile.Fields, StringComparer.Ordinal),
            new Dictionary<string, string>(profile.SecretRefs, StringComparer.Ordinal),
            QpsOverride: profile.Qps,
            PoolMaxWorkersOverride: profile.PoolMaxWorkers);

        // Phase 4+: when TranslationQueueService is wired, enqueue all non-duplicate documents into the persistent queue
        if (_queueService is not null)
        {
            IsEnqueueing = true;
            try
            {
                // Resolve optional dedicated term-extraction provider snapshot from settings (if configured)
                TranslationProviderConfig? termProviderCfg = null;
                if (_settingsService.Current.Translation.TermProviderProfileId is Guid termId)
                {
                    ProviderProfile? termProf = _settingsService.Current.Providers.FirstOrDefault(p => p.Id == termId);
                    if (termProf is not null)
                    {
                        termProviderCfg = new TranslationProviderConfig(
                            termProf.Id,
                            termProf.EngineType,
                            new Dictionary<string, JsonElement>(termProf.Fields, StringComparer.Ordinal),
                            new Dictionary<string, string>(termProf.SecretRefs, StringComparer.Ordinal),
                            QpsOverride: _settingsService.Current.Translation.TermQps,
                            PoolMaxWorkersOverride: _settingsService.Current.Translation.TermPoolMaxWorkers);
                    }
                }

                var activeOrQueuedPaths = new HashSet<string>(
                    _queueService.GetSnapshots()
                        .Where(j => j.State == JobState.Queued || JobStateMachine.IsActiveState(j.State))
                        .Select(j => NormalizePathSafe(j.InputPath)),
                    StringComparer.OrdinalIgnoreCase);

                int enqueued = 0;
                var skippedDuplicates = new List<string>();
                foreach (DocumentItemViewModel doc in Documents.ToList())
                {
                    string normPath = NormalizePathSafe(doc.FullPath);
                    if (!activeOrQueuedPaths.Add(normPath))
                    {
                        skippedDuplicates.Add(doc.FileName);
                        continue;
                    }

                    await _queueService.EnqueueAsync(new EnqueueJobCommand(
                        InputPath: doc.FullPath,
                        InputSize: doc.FileSizeBytes,
                        InputModifiedUtc: File.Exists(doc.FullPath) ? new DateTimeOffset(File.GetLastWriteTimeUtc(doc.FullPath), TimeSpan.Zero) : null,
                        InputPageCount: doc.PageCount,
                        OutputFolder: OutputFolder,
                        Options: options,
                        Provider: providerCfg,
                        ProviderDisplayName: profile.DisplayName,
                        TermProvider: termProviderCfg), CancellationToken.None);
                    enqueued++;
                }

                if (enqueued > 0)
                {
                    Documents.Clear();
                }

                if (enqueued > 0 && skippedDuplicates.Count == 0)
                {
                    string msg = $"{enqueued}개 문서를 대기열에 추가함";
                    ShowNotification("대기열 추가", msg, isWarning: false);
                    StatusMessage = $"{msg}. [작업 대기열]에서 진행 상태를 확인하세요.";
                    _shellViewModel.UpdateActiveJobSummary(msg);
                }
                else if (enqueued > 0 && skippedDuplicates.Count > 0)
                {
                    string msg = $"{enqueued}개 문서를 대기열에 추가함 (이미 대기·실행 중인 {skippedDuplicates.Count}개 건너뜀: {string.Join(", ", skippedDuplicates)})";
                    ShowNotification("일부 중복 건너뜀", msg, isWarning: true);
                    StatusMessage = msg;
                    _shellViewModel.UpdateActiveJobSummary($"{enqueued}개 문서를 대기열에 추가함");
                }
                else if (skippedDuplicates.Count > 0)
                {
                    string msg = $"이미 대기 중이거나 실행 중인 문서입니다: {string.Join(", ", skippedDuplicates)}";
                    ShowNotification("중복 작업 건너뜀", msg, isWarning: true);
                    StatusMessage = msg;
                }

                RefreshQueueProgressNow();
                return;
            }
            finally
            {
                IsEnqueueing = false;
            }
        }

        // Standalone fallback (used in unit tests without TranslationQueueService)
        var secrets = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var kv in profile.SecretRefs)
        {
            string? val = await _secretStore.GetAsync(kv.Value, CancellationToken.None);
            if (!string.IsNullOrEmpty(val))
            {
                secrets[kv.Key] = val;
            }
        }

        string jobId = $"{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        string jobOutDir = Path.Combine(_jobsWorkRoot, jobId, "out");
        Directory.CreateDirectory(jobOutDir);

        var request = new TranslationRequest(
            JobId: jobId,
            InputPath: targetDoc.FullPath,
            WorkDir: jobOutDir,
            Options: options,
            Provider: providerCfg,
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
        if (_queueService is not null && !string.IsNullOrEmpty(_activeQueueJobId))
        {
            StatusMessage = "취소 요청 중...";
            await _queueService.CancelAsync(_activeQueueJobId, CancellationToken.None);
            return;
        }

        ITranslationSession? session = _activeSession;
        if (session is null) return;
        StatusMessage = "취소 요청 중...";
        await session.RequestCancelAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
    }

    private void ShowNotification(string title, string message, bool isWarning)
    {
        NotificationTitle = title;
        NotificationMessage = message;
        IsNotificationWarning = isWarning;
        IsNotificationOpen = true;
        NotificationRequested?.Invoke(title, message, isWarning);
    }

    private static string NormalizePathSafe(string path)
    {
        try { return Path.GetFullPath(path); }
        catch { return path; }
    }

    public TranslationOptions BuildCurrentOptions()
    {
        PageRangeParseResult parsedPages = PageRangeParser.Parse(Pages, Documents.Count > 0 ? Documents[0].PageCount : null);

        var combinedGlossaries = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (SelectableGlossaryItem g in ManagedGlossaries)
        {
            if (g.IsSelected && !string.IsNullOrWhiteSpace(g.Path) && seen.Add(g.Path))
            {
                combinedGlossaries.Add(g.Path);
            }
        }
        foreach (string p in AttachedGlossaryPaths)
        {
            if (!string.IsNullOrWhiteSpace(p) && seen.Add(p))
            {
                combinedGlossaries.Add(p);
            }
        }

        return new TranslationOptions
        {
            LangIn = LangIn,
            LangOut = LangOut,
            Pages = parsedPages.IsValid ? parsedPages.Normalized : Pages,
            OutputMono = OutputMono,
            OutputDual = OutputDual,
            DualTranslateFirst = DualTranslateFirst,
            UseAlternatingPagesDual = UseAlternatingPagesDual,
            Qps = Math.Max(1, Qps),
            PoolMaxWorkers = PoolMaxWorkers,
            IgnoreCache = IgnoreCache,
            CustomSystemPrompt = string.IsNullOrWhiteSpace(CustomSystemPrompt) ? null : CustomSystemPrompt.Trim(),
            GlossaryPaths = combinedGlossaries,
            AutoExtractGlossary = AutoExtractGlossary,
            SaveAutoExtractedGlossary = SaveAutoExtractedGlossary,
            MinTextLength = MinTextLength,
            PrimaryFontFamily = string.IsNullOrWhiteSpace(PrimaryFontFamily) ? null : PrimaryFontFamily.Trim(),
            OnlyIncludeTranslatedPage = OnlyIncludeTranslatedPage,
            MaxPagesPerPart = MaxPagesPerPart,
            TranslateTableText = TranslateTableText,
            SkipScannedDetection = SkipScannedDetection ? true : null,
            OcrWorkaround = OcrWorkaround ? true : null,
            AutoEnableOcrWorkaround = AutoEnableOcrWorkaround ? true : null,
            EnhanceCompatibility = EnhanceCompatibility,
            SkipClean = SkipClean,
            DisableRichTextTranslate = DisableRichTextTranslate,
            SplitShortLines = SplitShortLines,
            ShortLineSplitFactor = SplitShortLines ? ShortLineSplitFactor : null,
            FormularFontPattern = string.IsNullOrWhiteSpace(FormularFontPattern) ? null : FormularFontPattern.Trim(),
            FormularCharPattern = string.IsNullOrWhiteSpace(FormularCharPattern) ? null : FormularCharPattern.Trim(),
            MergeAlternatingLineNumbers = MergeAlternatingLineNumbers,
            RemoveNonFormulaLines = RemoveNonFormulaLines,
            NonFormulaLineIouThreshold = NonFormulaLineIouThreshold,
            FigureTableProtectionThreshold = FigureTableProtectionThreshold,
            SkipFormulaOffsetCalculation = SkipFormulaOffsetCalculation,
            RpcDoclayout = string.IsNullOrWhiteSpace(RpcDoclayout) ? null : RpcDoclayout.Trim()
        };
    }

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
