using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFMathTranslate.App.Services;
using PDFMathTranslate.Core.Abstractions;
using PDFMathTranslate.Core.Domain;
using PDFMathTranslate.Core.Services;
using PDFMathTranslate.Infrastructure.Backend;

namespace PDFMathTranslate.App.ViewModels;

public sealed partial class DynamicProviderFieldViewModel : ObservableObject
{
    public string Name { get; }
    public string Type { get; }
    public bool Required { get; }
    public bool IsSecret { get; }
    public string? Description { get; }

    [ObservableProperty] private string _value = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMaskedSaved))]
    private string _maskedSavedDisplay = string.Empty;

    public bool IsNonSecret => !IsSecret;
    public bool HasMaskedSaved => !string.IsNullOrEmpty(MaskedSavedDisplay);

    public DynamicProviderFieldViewModel(ProviderFieldSchema schema)
    {
        Name = schema.Name;
        Type = schema.Type;
        Required = schema.Required;
        IsSecret = schema.IsSecret;
        Description = schema.Description;
        if (!schema.IsSecret && schema.DefaultValue is JsonElement def && def.ValueKind != JsonValueKind.Null)
        {
            _value = def.ValueKind == JsonValueKind.String ? (def.GetString() ?? string.Empty) : def.GetRawText();
        }
    }
}

public sealed partial class SelectableSecretImportItem : ObservableObject
{
    public string FieldName { get; }

    [ObservableProperty]
    private bool _isSelected;

    public SelectableSecretImportItem(string fieldName, bool isSelected = false)
    {
        FieldName = fieldName;
        _isSelected = isSelected;
    }
}

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly SettingsService _settingsService;
    private readonly ProviderCatalogService _catalogService;
    private readonly ITranslationBackend? _backend;
    private readonly LocalizationService _localization;
    private readonly TranslateViewModel _translateViewModel;
    private readonly ShellContext _shellContext;
    private bool _suppressSelectionReload;
    private bool _suppressSchemaReset;
    private string? _lastPreviewExpandedPath;

    public ObservableCollection<ProviderEntrySchema> AvailableProviders { get; } = new();
    public ObservableCollection<DynamicProviderFieldViewModel> DynamicFields { get; } = new();
    public ObservableCollection<ProviderProfile> SavedProfiles { get; } = new();
    public ObservableCollection<SelectableSecretImportItem> ImportedSecrets { get; } = new();

    public bool HasImportedSecrets => ImportedSecrets.Count > 0;
    public bool IsEditingExistingProfile => EditingProfileId.HasValue;
    public string ProviderFormHeading => EditingProfileId.HasValue
        ? "선택한 서비스 프로필 편집 (엔진 describe 기반)"
        : "새 서비스 프로필 추가 (엔진 describe 기반)";

    public IReadOnlyList<string> UiLanguages { get; } = new[] { "ko", "en" };
    public IReadOnlyList<RateLimitMode> RateLimitModes { get; } = new[]
    {
        RateLimitMode.Rpm,
        RateLimitMode.ConcurrentThreads,
        RateLimitMode.Custom
    };
    public IReadOnlyList<OutputConflictPolicy> ConflictPolicies { get; } = new[]
    {
        OutputConflictPolicy.Rename,
        OutputConflictPolicy.Overwrite,
        OutputConflictPolicy.Skip
    };

    // General settings
    [ObservableProperty] private string _uiLanguage = "ko";
    [ObservableProperty] private string _defaultOutputFolder = string.Empty;
    [ObservableProperty] private OutputConflictPolicy _conflictPolicy = OutputConflictPolicy.Rename;
    [ObservableProperty] private int _maxConcurrentJobs = 1;

    // Provider dynamic form
    [ObservableProperty] private ProviderProfile? _selectedSavedProfile;
    [ObservableProperty] private ProviderEntrySchema? _selectedSchemaProvider;
    [ObservableProperty] private string _profileDisplayName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditingExistingProfile))]
    [NotifyPropertyChangedFor(nameof(ProviderFormHeading))]
    private Guid? _editingProfileId;

    [ObservableProperty] private bool _showExternalCommandWarning;
    [ObservableProperty] private ProviderProfile? _selectedTermProfile;
    [ObservableProperty] private int? _termQps;
    [ObservableProperty] private int? _termPoolMaxWorkers;

    // Rate limit calculator
    [ObservableProperty] private RateLimitMode _selectedRateLimitMode = RateLimitMode.Rpm;
    [ObservableProperty] private int _rpmInput = 240;
    [ObservableProperty] private int _concurrentThreadsInput = 4;
    [ObservableProperty] private int _customQpsInput = 4;
    [ObservableProperty] private int _customPoolMaxWorkersInput = 40;
    [ObservableProperty] private int _calculatedQps = 4;
    [ObservableProperty] private int _calculatedPoolMaxWorkers = 40;

    // Legacy config.v3.toml read-only import (bridge --mode import-config ONLY, zero C# TOML parser)
    [ObservableProperty] private string _legacyConfigPath = string.Empty;
    [ObservableProperty] private string _importPreviewSummary = string.Empty;
    [ObservableProperty] private bool _hasImportPreview;
    [ObservableProperty] private string _importPlaintextNotice = string.Empty;

    // Offline assets status
    [ObservableProperty] private string _offlineAssetsStatus = string.Empty;

    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private bool _hasError;

    // App update & rollback maintenance
    [ObservableProperty] private string _currentAppVersionDisplay = string.Empty;
    [ObservableProperty] private string _previousBackupVersion = string.Empty;
    [ObservableProperty] private string _rollbackSummary = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RollbackToPreviousVersionCommand))]
    private bool _hasPreviousBackup;

    private string? _previousBackupDir;
    private LegacyConfigImport? _lastPreview;

    public SettingsViewModel(
        SettingsService settingsService,
        ProviderCatalogService catalogService,
        ITranslationBackend? backend,
        LocalizationService localization,
        TranslateViewModel translateViewModel,
        ShellContext shellContext,
        bool autoDetectLegacyConfig = true)
    {
        _settingsService = settingsService;
        _catalogService = catalogService;
        _backend = backend;
        _localization = localization;
        _translateViewModel = translateViewModel;
        _shellContext = shellContext;

        LoadFromCurrentSettings();
        RecalculateRateLimit();
        DetectOfflineAssets();
        RefreshRollbackState();

        if (autoDetectLegacyConfig && string.IsNullOrWhiteSpace(LegacyConfigPath))
        {
            string defaultLegacy = GetDefaultLegacyConfigPath();
            if (File.Exists(defaultLegacy))
            {
                LegacyConfigPath = defaultLegacy;
            }
        }
    }

    public static string GetDefaultLegacyConfigPath()
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "pdf2zh", "config.v3.toml");

    public static string ExpandConfigPath(string? rawPath)
        => string.IsNullOrWhiteSpace(rawPath) ? string.Empty : Environment.ExpandEnvironmentVariables(rawPath.Trim());

    partial void OnSelectedSavedProfileChanged(ProviderProfile? value)
    {
        if (_suppressSelectionReload) return;
        if (value is not null)
        {
            _ = LoadProfileIntoFormAsync(value);
        }
    }

    partial void OnSelectedSchemaProviderChanged(ProviderEntrySchema? value)
    {
        ShowExternalCommandWarning = ProviderCatalogService.RequiresExternalCommandWarning(value?.EngineType);
        if (_suppressSchemaReset) return;

        DynamicFields.Clear();
        if (value is null) return;

        if (EditingProfileId is null)
        {
            ProfileDisplayName = value.DisplayName;
        }
        foreach (ProviderFieldSchema field in value.Fields)
        {
            DynamicFields.Add(new DynamicProviderFieldViewModel(field));
        }
    }

    [RelayCommand]
    public void StartNewProfile()
    {
        ClearError();
        _suppressSelectionReload = true;
        try
        {
            SelectedSavedProfile = null;
        }
        finally
        {
            _suppressSelectionReload = false;
        }

        EditingProfileId = null;
        DynamicFields.Clear();
        if (SelectedSchemaProvider is not null)
        {
            ProfileDisplayName = SelectedSchemaProvider.DisplayName;
            foreach (ProviderFieldSchema field in SelectedSchemaProvider.Fields)
            {
                DynamicFields.Add(new DynamicProviderFieldViewModel(field));
            }
        }
        else
        {
            ProfileDisplayName = string.Empty;
        }
    }

    public async Task LoadProfileIntoFormAsync(ProviderProfile? profile)
    {
        if (profile is null) return;

        ProviderEntrySchema? schema = AvailableProviders.FirstOrDefault(p =>
            string.Equals(p.EngineType, profile.EngineType, StringComparison.OrdinalIgnoreCase));

        EditingProfileId = profile.Id;
        ProfileDisplayName = profile.DisplayName;

        if (schema is null)
        {
            return;
        }

        _suppressSchemaReset = true;
        try
        {
            SelectedSchemaProvider = schema;
        }
        finally
        {
            _suppressSchemaReset = false;
        }

        DynamicFields.Clear();
        foreach (ProviderFieldSchema field in schema.Fields)
        {
            var vm = new DynamicProviderFieldViewModel(field);
            if (!field.IsSecret && profile.Fields.TryGetValue(field.Name, out JsonElement savedVal) && savedVal.ValueKind != JsonValueKind.Null)
            {
                vm.Value = savedVal.ValueKind == JsonValueKind.String
                    ? (savedVal.GetString() ?? string.Empty)
                    : savedVal.GetRawText();
            }
            else if (field.IsSecret)
            {
                vm.Value = string.Empty;
                vm.MaskedSavedDisplay = await _catalogService.GetMaskedSecretDisplayAsync(profile, field.Name);
            }
            DynamicFields.Add(vm);
        }
    }

    partial void OnSelectedRateLimitModeChanged(RateLimitMode value) => RecalculateRateLimit();
    partial void OnRpmInputChanged(int value) => RecalculateRateLimit();
    partial void OnConcurrentThreadsInputChanged(int value) => RecalculateRateLimit();
    partial void OnCustomQpsInputChanged(int value) => RecalculateRateLimit();
    partial void OnCustomPoolMaxWorkersInputChanged(int value) => RecalculateRateLimit();

    public void RecalculateRateLimit()
    {
        RateLimitCalculation calc = RateLimitCalculator.Calculate(
            SelectedRateLimitMode, RpmInput, ConcurrentThreadsInput, CustomQpsInput, CustomPoolMaxWorkersInput);
        CalculatedQps = calc.Qps;
        CalculatedPoolMaxWorkers = calc.PoolMaxWorkers;
    }

    public void LoadFromCurrentSettings()
    {
        AppSettings cur = _settingsService.Current;
        UiLanguage = cur.Ui.Language;
        DefaultOutputFolder = cur.Translation.OutputFolder;
        ConflictPolicy = cur.Translation.ConflictPolicy;
        MaxConcurrentJobs = cur.Translation.MaxConcurrentJobs;
        TermQps = cur.Translation.TermQps;
        TermPoolMaxWorkers = cur.Translation.TermPoolMaxWorkers;

        Guid? keepSelectedId = EditingProfileId ?? SelectedSavedProfile?.Id;

        _suppressSelectionReload = true;
        try
        {
            SavedProfiles.Clear();
            foreach (ProviderProfile p in cur.Providers) SavedProfiles.Add(p);

            if (keepSelectedId.HasValue)
            {
                SelectedSavedProfile = SavedProfiles.FirstOrDefault(p => p.Id == keepSelectedId.Value);
            }
            else
            {
                SelectedSavedProfile = null;
            }
        }
        finally
        {
            _suppressSelectionReload = false;
        }

        SelectedTermProfile = cur.Translation.TermProviderProfileId is Guid tid
            ? SavedProfiles.FirstOrDefault(p => p.Id == tid)
            : null;
    }

    [RelayCommand]
    public async Task LoadProviderCatalogAsync()
    {
        ClearError();
        try
        {
            ProviderSchema schema = await _catalogService.GetSchemaAsync(forceRefresh: false);
            _suppressSchemaReset = true;
            try
            {
                AvailableProviders.Clear();
                foreach (ProviderEntrySchema p in schema.Providers)
                {
                    AvailableProviders.Add(p);
                }
            }
            finally
            {
                _suppressSchemaReset = false;
            }

            // If a saved profile is currently selected (or the default profile matches the loaded schema),
            // load it into the form so its DPAPI-backed masked secret display is restored immediately.
            ProviderProfile? targetProfile = SelectedSavedProfile;
            if (targetProfile is null && _settingsService.Current.Translation.DefaultProviderProfileId is Guid defId)
            {
                ProviderProfile? defProf = SavedProfiles.FirstOrDefault(p => p.Id == defId);
                if (defProf is not null && AvailableProviders.Any(a =>
                    string.Equals(a.EngineType, defProf.EngineType, StringComparison.OrdinalIgnoreCase)))
                {
                    targetProfile = defProf;
                }
            }

            if (targetProfile is not null && AvailableProviders.Any(a =>
                string.Equals(a.EngineType, targetProfile.EngineType, StringComparison.OrdinalIgnoreCase)))
            {
                _suppressSelectionReload = true;
                try
                {
                    SelectedSavedProfile = targetProfile;
                }
                finally
                {
                    _suppressSelectionReload = false;
                }
                await LoadProfileIntoFormAsync(targetProfile);
            }
            else if (AvailableProviders.Count > 0)
            {
                SelectedSchemaProvider = AvailableProviders[0];
            }

            StatusMessage = $"엔진 스키마 로드 완료: {AvailableProviders.Count}개 번역 서비스";
        }
        catch (Exception ex)
        {
            SetError($"번역 서비스 목록 로드 실패: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task SaveGeneralSettingsAsync()
    {
        ClearError();
        await _settingsService.UpdateAsync(s => s with
        {
            Ui = s.Ui with { Language = UiLanguage },
            Translation = s.Translation with
            {
                OutputFolder = DefaultOutputFolder.Trim(),
                ConflictPolicy = ConflictPolicy,
                MaxConcurrentJobs = Math.Clamp(MaxConcurrentJobs, 1, 2)
            }
        }, CancellationToken.None);

        _localization.SetLanguage(UiLanguage);
        _translateViewModel.SyncOutputFolderFromSettings();
        StatusMessage = $"일반 설정을 저장했습니다 (언어: {UiLanguage}).";
    }

    [RelayCommand]
    public async Task ApplyRateLimitAsync()
    {
        RecalculateRateLimit();
        _translateViewModel.Qps = CalculatedQps;
        _translateViewModel.PoolMaxWorkers = CalculatedPoolMaxWorkers;
        await _settingsService.UpdateAsync(s => s with
        {
            Translation = s.Translation with
            {
                DefaultOptions = s.Translation.DefaultOptions with
                {
                    Qps = CalculatedQps,
                    PoolMaxWorkers = CalculatedPoolMaxWorkers
                }
            }
        }, CancellationToken.None);
        StatusMessage = $"요청 제한 적용됨: QPS={CalculatedQps}, pool_max_workers={CalculatedPoolMaxWorkers}";
    }

    [RelayCommand]
    public async Task SaveProviderProfileAsync()
    {
        ClearError();
        if (SelectedSchemaProvider is null)
        {
            SetError("번역 서비스를 선택해 주세요.");
            return;
        }

        var nonSecrets = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var newSecrets = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (DynamicProviderFieldViewModel f in DynamicFields)
        {
            if (f.IsSecret)
            {
                if (!string.IsNullOrWhiteSpace(f.Value))
                {
                    newSecrets[f.Name] = f.Value.Trim();
                }
                else if (f.Required && !f.HasMaskedSaved)
                {
                    SetError($"필수 비밀 필드가 비어 있습니다: {f.Name}");
                    return;
                }
            }
            else if (!string.IsNullOrWhiteSpace(f.Value))
            {
                nonSecrets[f.Name] = ParseTypedJsonElement(f.Type, f.Value.Trim());
            }
        }

        ProviderProfile saved = await _catalogService.SaveProfileAsync(
            EditingProfileId,
            ProfileDisplayName,
            SelectedSchemaProvider.EngineType,
            nonSecrets,
            newSecrets);

        // Keep EditingProfileId & SelectedSavedProfile bound to the saved profile so the user sees
        // the DPAPI-masked values immediately without DynamicFields being wiped.
        EditingProfileId = saved.Id;
        LoadFromCurrentSettings();

        foreach (DynamicProviderFieldViewModel f in DynamicFields.Where(x => x.IsSecret))
        {
            f.Value = string.Empty;
            f.MaskedSavedDisplay = await _catalogService.GetMaskedSecretDisplayAsync(saved, f.Name);
        }

        StatusMessage = $"번역 서비스 프로필 '{saved.DisplayName}'을(를) 저장했습니다 (비밀값 DPAPI 암호화).";
    }

    [RelayCommand]
    public async Task DeleteProfileAsync(ProviderProfile? profile)
    {
        if (profile is null) return;
        ClearError();
        bool deleted = await _catalogService.DeleteProfileAsync(profile.Id);
        if (!deleted)
        {
            SetError("기본 SiliconFlow Free 프로필은 삭제할 수 없습니다.");
            return;
        }
        if (EditingProfileId == profile.Id)
        {
            EditingProfileId = null;
        }
        LoadFromCurrentSettings();
        StatusMessage = $"프로필 '{profile.DisplayName}'을(를) 삭제했습니다.";
    }

    [RelayCommand]
    public async Task SaveTermProviderSettingsAsync()
    {
        await _settingsService.UpdateAsync(s => s with
        {
            Translation = s.Translation with
            {
                TermProviderProfileId = SelectedTermProfile?.Id,
                TermQps = TermQps,
                TermPoolMaxWorkers = TermPoolMaxWorkers
            }
        }, CancellationToken.None);
        StatusMessage = SelectedTermProfile is not null
            ? $"용어 추출 전용 서비스 저장: {SelectedTermProfile.DisplayName}"
            : "용어 추출 전용 서비스 지정 해제 (주 번역 서비스 사용)";
    }

    [RelayCommand]
    public async Task PreviewLegacyConfigImportAsync()
    {
        ClearError();
        HasImportPreview = false;
        ImportPlaintextNotice = string.Empty;
        ImportedSecrets.Clear();
        OnPropertyChanged(nameof(HasImportedSecrets));
        _lastPreviewExpandedPath = null;

        if (_backend is null)
        {
            SetError("엔진이 없어 config.v3.toml을 읽을 수 없습니다.");
            return;
        }

        string expandedPath = ExpandConfigPath(LegacyConfigPath);
        if (string.IsNullOrWhiteSpace(expandedPath) || !File.Exists(expandedPath))
        {
            SetError($"설정 파일을 찾을 수 없습니다: {expandedPath}");
            return;
        }

        try
        {
            // Step 1: Read non-secret fields + secret existence ONLY (includeSecrets = false)
            LegacyConfigImport preview = await _backend.ImportLegacyConfigAsync(expandedPath, CancellationToken.None);
            _lastPreview = preview;
            _lastPreviewExpandedPath = expandedPath;
            foreach (string sk in preview.SecretFieldNames)
            {
                ImportedSecrets.Add(new SelectableSecretImportItem(sk, isSelected: false));
            }
            OnPropertyChanged(nameof(HasImportedSecrets));

            ImportPreviewSummary =
                $"서비스: {preview.SelectedService ?? "(없음)"} | 언어: {preview.LangIn ?? "-"} → {preview.LangOut ?? "-"} | QPS: {preview.Qps?.ToString() ?? "-"} | " +
                $"일반 필드 {preview.NonSecretFields.Count}개, 비밀 필드 {preview.SecretFieldNames.Count}개 감지됨 (원본 파일 미수정)";
            HasImportPreview = true;
            StatusMessage = "미리보기 완료. 가져올 비밀 키를 선택한 뒤 [가져오기 실행]을 눌러주세요.";
        }
        catch (Exception ex)
        {
            SetError($"설정 파일 미리보기 실패: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task ExecuteLegacyConfigImportAsync()
    {
        ClearError();
        string expandedPath = _lastPreviewExpandedPath ?? ExpandConfigPath(LegacyConfigPath);
        if (_backend is null || _lastPreview is null || string.IsNullOrWhiteSpace(expandedPath))
        {
            SetError("먼저 [미리보기]를 실행해 주세요.");
            return;
        }

        try
        {
            var selectedSecretFields = ImportedSecrets
                .Where(item => item.IsSelected)
                .Select(item => item.FieldName)
                .ToHashSet(StringComparer.Ordinal);
            bool anySecretSelected = selectedSecretFields.Count > 0;

            LegacyConfigImport imported = _lastPreview;
            Dictionary<string, string>? filteredSecrets = null;
            if (anySecretSelected)
            {
                imported = await _backend.ImportLegacyConfigAsync(expandedPath, includeSecrets: true, CancellationToken.None);
                if (imported.ConsentedSecrets is not null)
                {
                    filteredSecrets = imported.ConsentedSecrets
                        .Where(kv => selectedSecretFields.Contains(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                        .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
                }
            }

            if (!string.IsNullOrWhiteSpace(imported.SelectedService))
            {
                string canonicalEngineType = AvailableProviders
                    .FirstOrDefault(p => string.Equals(p.EngineType, imported.SelectedService, StringComparison.OrdinalIgnoreCase))
                    ?.EngineType ?? imported.SelectedService.Trim();
                string importedDisplayName = $"{canonicalEngineType} (가져옴)";

                // Reuse existing "(가져옴)" profile for the same service on re-import instead of duplicating.
                ProviderProfile? existingImported = _settingsService.Current.Providers.FirstOrDefault(p =>
                    string.Equals(p.EngineType, canonicalEngineType, StringComparison.OrdinalIgnoreCase) &&
                    (string.Equals(p.DisplayName, importedDisplayName, StringComparison.OrdinalIgnoreCase) ||
                     p.DisplayName.EndsWith(" (가져옴)", StringComparison.Ordinal)));

                await _catalogService.SaveProfileAsync(
                    existingProfileId: existingImported?.Id,
                    displayName: importedDisplayName,
                    engineType: canonicalEngineType,
                    nonSecretFields: imported.NonSecretFields,
                    newSecrets: filteredSecrets);
            }

            await _settingsService.UpdateAsync(s => s with
            {
                Translation = s.Translation with
                {
                    DefaultLangIn = string.IsNullOrWhiteSpace(imported.LangIn) ? s.Translation.DefaultLangIn : imported.LangIn,
                    DefaultLangOut = string.IsNullOrWhiteSpace(imported.LangOut) ? s.Translation.DefaultLangOut : imported.LangOut,
                    DefaultOptions = imported.Qps.HasValue
                        ? s.Translation.DefaultOptions with { Qps = imported.Qps.Value }
                        : s.Translation.DefaultOptions
                }
            }, CancellationToken.None);

            // Discard in-memory references immediately
            _lastPreview = null;
            _lastPreviewExpandedPath = null;
            ImportedSecrets.Clear();
            OnPropertyChanged(nameof(HasImportedSecrets));
            HasImportPreview = false;
            LoadFromCurrentSettings();

            ImportPlaintextNotice = "원본 config.v3.toml 파일은 수정하지 않았으며, 원본 파일에 API 키가 평문으로 남아 있을 수 있습니다. 필요 시 직접 정리하세요.";
            StatusMessage = filteredSecrets is { Count: > 0 }
                ? $"기존 설정 가져오기를 완료했습니다 (선택한 비밀 키 {filteredSecrets.Count}개 DPAPI 저장, 원본 파일 무변경)."
                : "기존 설정 가져오기를 완료했습니다 (비밀 키 미포함, 원본 파일 무변경).";
        }
        catch (Exception ex)
        {
            SetError($"설정 가져오기 실패: {ex.Message}");
        }
    }

    private void DetectOfflineAssets()
    {
        string? engDir = _shellContext.Engine?.EngineDir;
        if (string.IsNullOrEmpty(engDir) || !Directory.Exists(engDir))
        {
            OfflineAssetsStatus = "엔진 미감지";
            return;
        }
        bool hasZip = Directory.EnumerateFiles(engDir, "offline_assets_*.zip").Any();
        OfflineAssetsStatus = hasZip
            ? "오프라인 에셋(offline_assets_*.zip) 감지됨 — 엔진 기동 시 브리지가 자동 복원(warmup)합니다."
            : "표준 온라인/캐시 모드 (오프라인 에셋 ZIP 없음)";
    }

    private static JsonElement ParseTypedJsonElement(string typeName, string raw)
    {
        if (typeName.Equals("bool", StringComparison.OrdinalIgnoreCase) && bool.TryParse(raw, out bool b))
            return JsonDocument.Parse(b ? "true" : "false").RootElement.Clone();
        if (typeName.Equals("int", StringComparison.OrdinalIgnoreCase) && long.TryParse(raw, out long l))
            return JsonDocument.Parse(l.ToString()).RootElement.Clone();
        if (typeName.Equals("float", StringComparison.OrdinalIgnoreCase) && double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d))
            return JsonDocument.Parse(d.ToString(System.Globalization.CultureInfo.InvariantCulture)).RootElement.Clone();
        return JsonDocument.Parse(JsonSerializer.Serialize(raw)).RootElement.Clone();
    }

    public void RefreshRollbackState()
    {
        CurrentAppVersionDisplay = "v" + _shellContext.AppVersion;
        try
        {
            var em = new EngineManager(_shellContext.InstallRoot);
            var mgr = new AppUpdateManager(_shellContext.InstallRoot, _shellContext.AppVersion, em.DesktopRepo);
            _previousBackupDir = mgr.GetPreviousBackupDir(out string prevVer);
            PreviousBackupVersion = prevVer ?? string.Empty;
            HasPreviousBackup = !string.IsNullOrEmpty(_previousBackupDir) && Directory.Exists(_previousBackupDir);
            RollbackSummary = HasPreviousBackup
                ? $"복구 가능한 이전 버전 백업이 감지되었습니다: {PreviousBackupVersion} ({_previousBackupDir})"
                : "복구 가능한 이전 버전 백업이 없습니다.";
        }
        catch
        {
            _previousBackupDir = null;
            PreviousBackupVersion = string.Empty;
            HasPreviousBackup = false;
            RollbackSummary = "이전 버전 백업 상태를 확인할 수 없습니다.";
        }
    }

    [RelayCommand(CanExecute = nameof(HasPreviousBackup))]
    private void RollbackToPreviousVersion()
    {
        ClearError();
        RefreshRollbackState();
        if (!HasPreviousBackup || string.IsNullOrEmpty(_previousBackupDir))
        {
            SetError("복구할 이전 버전 백업 폴더를 찾을 수 없습니다.");
            return;
        }

        if (!ActivityRegistry.EnsureIdle(_shellContext.InstallRoot, _shellContext.UserDataRoot, out string? busyReason))
        {
            SetError($"번역 작업이 진행 중이어서 이전 버전으로 복구할 수 없습니다: {busyReason}");
            return;
        }

        var answer = MessageBox.Show(
            $"이전 버전({PreviousBackupVersion})으로 복구하시겠습니까?\n\n현재 앱이 종료되고 복구가 완료되면 {PreviousBackupVersion} 버전이 자동으로 실행됩니다. (엔진·번역 결과물·사용자 설정은 보존됩니다.)",
            "이전 버전 복구",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            var em = new EngineManager(_shellContext.InstallRoot);
            var mgr = new AppUpdateManager(_shellContext.InstallRoot, _shellContext.AppVersion, em.DesktopRepo);
            mgr.LaunchUpdaterForRollback(_previousBackupDir, PreviousBackupVersion, Environment.ProcessId);
            Application.Current?.Shutdown(0);
        }
        catch (Exception ex)
        {
            SetError($"이전 버전 복구 실행 실패: {ex.Message}");
        }
    }

    [RelayCommand]
    private void OpenMaintenanceManager()
    {
        ClearError();
        try
        {
            string updaterExe = Path.Combine(_shellContext.InstallRoot, "PDFMathTranslate-Updater.exe");
            if (!File.Exists(updaterExe))
            {
                SetError($"유지보수 실행기를 찾을 수 없습니다: {updaterExe}");
                return;
            }
            Process.Start(new ProcessStartInfo(updaterExe, $"--maintenance --install-root \"{_shellContext.InstallRoot}\"")
            {
                UseShellExecute = false,
                WorkingDirectory = _shellContext.InstallRoot
            });
            StatusMessage = "유지보수 관리자를 열었습니다.";
        }
        catch (Exception ex)
        {
            SetError($"유지보수 관리자 실행 실패: {ex.Message}");
        }
    }

    private void ClearError() { HasError = false; ErrorMessage = string.Empty; }
    private void SetError(string msg) { ErrorMessage = msg; HasError = true; }
}
