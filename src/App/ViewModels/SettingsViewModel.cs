using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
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
    [ObservableProperty] private string _maskedSavedDisplay = string.Empty;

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

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly SettingsService _settingsService;
    private readonly ProviderCatalogService _catalogService;
    private readonly ITranslationBackend? _backend;
    private readonly LocalizationService _localization;
    private readonly TranslateViewModel _translateViewModel;
    private readonly ShellContext _shellContext;

    public ObservableCollection<ProviderEntrySchema> AvailableProviders { get; } = new();
    public ObservableCollection<DynamicProviderFieldViewModel> DynamicFields { get; } = new();
    public ObservableCollection<ProviderProfile> SavedProfiles { get; } = new();
    public ObservableCollection<string> ImportedSecretNames { get; } = new();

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
    [ObservableProperty] private ProviderEntrySchema? _selectedSchemaProvider;
    [ObservableProperty] private string _profileDisplayName = string.Empty;
    [ObservableProperty] private Guid? _editingProfileId;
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
    [ObservableProperty] private bool _consentImportSecrets;
    [ObservableProperty] private bool _hasImportPreview;
    [ObservableProperty] private string _importPlaintextNotice = string.Empty;

    // Offline assets status
    [ObservableProperty] private string _offlineAssetsStatus = string.Empty;

    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private bool _hasError;

    private LegacyConfigImport? _lastPreview;

    public SettingsViewModel(
        SettingsService settingsService,
        ProviderCatalogService catalogService,
        ITranslationBackend? backend,
        LocalizationService localization,
        TranslateViewModel translateViewModel,
        ShellContext shellContext)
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
    }

    partial void OnSelectedSchemaProviderChanged(ProviderEntrySchema? value)
    {
        DynamicFields.Clear();
        ShowExternalCommandWarning = ProviderCatalogService.RequiresExternalCommandWarning(value?.EngineType);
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

        SavedProfiles.Clear();
        foreach (ProviderProfile p in cur.Providers) SavedProfiles.Add(p);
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
            AvailableProviders.Clear();
            foreach (ProviderEntrySchema p in schema.Providers)
            {
                AvailableProviders.Add(p);
            }
            if (SelectedSchemaProvider is null && AvailableProviders.Count > 0)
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

        // Immediately clear plaintext secret inputs and show masked values
        foreach (DynamicProviderFieldViewModel f in DynamicFields.Where(x => x.IsSecret))
        {
            f.Value = string.Empty;
            f.MaskedSavedDisplay = await _catalogService.GetMaskedSecretDisplayAsync(saved, f.Name);
        }

        EditingProfileId = null;
        LoadFromCurrentSettings();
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
        ImportedSecretNames.Clear();

        if (_backend is null)
        {
            SetError("엔진이 없어 config.v3.toml을 읽을 수 없습니다.");
            return;
        }
        if (string.IsNullOrWhiteSpace(LegacyConfigPath) || !File.Exists(LegacyConfigPath))
        {
            SetError($"설정 파일을 찾을 수 없습니다: {LegacyConfigPath}");
            return;
        }

        try
        {
            // Step 1: Read non-secret fields + secret existence ONLY (includeSecrets = false)
            LegacyConfigImport preview = await _backend.ImportLegacyConfigAsync(LegacyConfigPath, CancellationToken.None);
            _lastPreview = preview;
            foreach (string sk in preview.SecretFieldNames) ImportedSecretNames.Add(sk);

            ImportPreviewSummary =
                $"서비스: {preview.SelectedService ?? "(없음)"} | 언어: {preview.LangIn ?? "-"} → {preview.LangOut ?? "-"} | QPS: {preview.Qps?.ToString() ?? "-"} | " +
                $"일반 필드 {preview.NonSecretFields.Count}개, 비밀 필드 {preview.SecretFieldNames.Count}개 감지됨 (원본 파일 미수정)";
            HasImportPreview = true;
            StatusMessage = "미리보기 완료. 가져오기를 눌러 적용하세요.";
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
        if (_backend is null || _lastPreview is null || string.IsNullOrWhiteSpace(LegacyConfigPath))
        {
            SetError("먼저 [미리보기]를 실행해 주세요.");
            return;
        }

        try
        {
            LegacyConfigImport imported = _lastPreview;
            if (ConsentImportSecrets && _backend is PythonBridgeBackend pbb)
            {
                imported = await pbb.ImportLegacyConfigAsync(LegacyConfigPath, includeSecrets: true, CancellationToken.None);
            }

            if (!string.IsNullOrWhiteSpace(imported.SelectedService))
            {
                await _catalogService.SaveProfileAsync(
                    existingProfileId: null,
                    displayName: $"{imported.SelectedService} (가져옴)",
                    engineType: imported.SelectedService,
                    nonSecretFields: imported.NonSecretFields,
                    newSecrets: ConsentImportSecrets ? imported.ConsentedSecrets : null);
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

            // Discard in-memory reference immediately
            _lastPreview = null;
            ConsentImportSecrets = false;
            LoadFromCurrentSettings();

            ImportPlaintextNotice = "원본 config.v3.toml 파일은 수정하지 않았으며, 원본 파일에 API 키가 평문으로 남아 있을 수 있습니다. 필요 시 직접 정리하세요.";
            StatusMessage = "기존 설정 가져오기를 완료했습니다 (원본 파일 무변경).";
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

    private void ClearError() { HasError = false; ErrorMessage = string.Empty; }
    private void SetError(string msg) { ErrorMessage = msg; HasError = true; }
}
