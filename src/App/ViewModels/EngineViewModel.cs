using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFMathTranslate.Core.Services;
using PDFMathTranslate.Infrastructure.Lifecycle;

namespace PDFMathTranslate.App.ViewModels;

/// <summary>
/// ViewModel for EnginePage (05_UI_UX_DESIGN.md §3.7, UI-09):
/// displays installed engine, BabelDOC version, native-UI bridge compatibility,
/// checks releases, installs/updates/rolls back/cleans up engines with ActivityGate + Queue pause guard.
/// </summary>
public sealed partial class EngineViewModel : ObservableObject
{
    private readonly IDesktopLifecycleFacade _lifecycle;
    private readonly ShellViewModel _shellViewModel;
    private readonly TranslationQueueService? _queueService;
    private CancellationTokenSource? _opCts;

    public ObservableCollection<EngineReleaseInfo> AvailableReleases { get; } = new();
    public ObservableCollection<string> InstalledVersionTags { get; } = new();

    [ObservableProperty] private string _installedTag = "미설치";
    [ObservableProperty] private string _babelDocVersion = "-";
    [ObservableProperty] private string _installedCompatibility = "-";
    [ObservableProperty] private string _installedExePath = "-";
    [ObservableProperty] private string _previousTag = string.Empty;
    [ObservableProperty] private bool _hasPreviousVersion;
    [ObservableProperty] private string _stableTag = EngineManager.DefaultStableTag;
    [ObservableProperty] private string _stableBabelDoc = EngineManager.DefaultStableBabelDoc;
    [ObservableProperty] private string _latestSummary = "확인 필요";
    [ObservableProperty] private string _bridgeCompatibilityText = "미확인 (진단 전)";
    [ObservableProperty] private bool _isBridgeCompatible;
    [ObservableProperty] private string _customTagInput = string.Empty;
    [ObservableProperty] private EngineReleaseInfo? _selectedRelease;
    [ObservableProperty] private int _progressPercent;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private bool _hasError;
    [ObservableProperty] private bool _isBusy;

    public bool CanModify => !IsBusy;
    public bool CanRollback => !IsBusy && HasPreviousVersion;
    public bool CanInstallSelected => !IsBusy && SelectedRelease is not null;

    public EngineViewModel(
        IDesktopLifecycleFacade lifecycle,
        ShellViewModel shellViewModel,
        TranslationQueueService? queueService = null)
    {
        _lifecycle = lifecycle ?? throw new ArgumentNullException(nameof(lifecycle));
        _shellViewModel = shellViewModel ?? throw new ArgumentNullException(nameof(shellViewModel));
        _queueService = queueService;
        RefreshLocalState();
    }

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanModify));
        OnPropertyChanged(nameof(CanRollback));
        OnPropertyChanged(nameof(CanInstallSelected));
        CheckUpdatesCommand.NotifyCanExecuteChanged();
        InstallStableCommand.NotifyCanExecuteChanged();
        InstallSelectedCommand.NotifyCanExecuteChanged();
        InstallByTagCommand.NotifyCanExecuteChanged();
        RollbackEngineCommand.NotifyCanExecuteChanged();
        CleanupOldVersionsCommand.NotifyCanExecuteChanged();
        RunBridgeSelfTestCommand.NotifyCanExecuteChanged();
    }

    partial void OnHasPreviousVersionChanged(bool value)
    {
        OnPropertyChanged(nameof(CanRollback));
        RollbackEngineCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedReleaseChanged(EngineReleaseInfo? value)
    {
        OnPropertyChanged(nameof(CanInstallSelected));
        InstallSelectedCommand.NotifyCanExecuteChanged();
    }

    public void RefreshLocalState()
    {
        try
        {
            InstalledEngineInfo installed = _lifecycle.GetInstalledEngine();
            InstalledTag = string.IsNullOrWhiteSpace(installed.Tag) ? "미설치" : installed.Tag;
            BabelDocVersion = string.IsNullOrWhiteSpace(installed.BabelDocVersion) ? "-" : installed.BabelDocVersion;
            InstalledCompatibility = installed.Compatibility switch
            {
                CompatibilityStatus.Compatible => "호환됨 (권장/검증)",
                CompatibilityStatus.Unverified => "미검증 신규 버전",
                CompatibilityStatus.Incompatible => "비호환",
                _ => "알 수 없음"
            };
            InstalledExePath = string.IsNullOrWhiteSpace(installed.ExePath) ? "-" : installed.ExePath;
            PreviousTag = installed.PreviousTag ?? string.Empty;
            HasPreviousVersion = !string.IsNullOrWhiteSpace(installed.PreviousTag)
                && !string.IsNullOrWhiteSpace(installed.PreviousExePath)
                && File.Exists(installed.PreviousExePath);

            EngineReleaseInfo stable = _lifecycle.GetStableEngine();
            StableTag = stable.Tag ?? EngineManager.DefaultStableTag;
            StableBabelDoc = stable.BabelDocVersion ?? EngineManager.DefaultStableBabelDoc;

            InstalledVersionTags.Clear();
            foreach (string t in _lifecycle.GetInstalledVersionTags())
            {
                InstalledVersionTags.Add(t);
            }

            if (!string.IsNullOrWhiteSpace(installed.ExePath) && File.Exists(installed.ExePath))
            {
                _shellViewModel.UpdateEngineStatus(InstalledTag, available: true);
            }
            else
            {
                _shellViewModel.UpdateEngineStatus(null, available: false);
            }
        }
        catch (Exception ex)
        {
            SetError($"설치된 엔진 정보를 읽지 못했습니다: {ex.Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(CanModify))]
    public async Task CheckUpdatesAsync()
    {
        ClearError();
        IsBusy = true;
        StatusMessage = "GitHub Releases에서 번역 엔진 최신 버전을 확인하고 있습니다...";
        try
        {
            UpdateCheckResult res = await _lifecycle.CheckEngineUpdatesAsync(forceRefresh: true, CancellationToken.None);
            AvailableReleases.Clear();
            if (res.AvailableReleases is not null)
            {
                foreach (EngineReleaseInfo rel in res.AvailableReleases)
                {
                    AvailableReleases.Add(rel);
                }
            }
            SelectedRelease = AvailableReleases.FirstOrDefault();

            if (!string.IsNullOrWhiteSpace(res.ErrorMessage))
            {
                LatestSummary = $"확인 실패 ({res.ErrorMessage})";
                SetError($"엔진 업데이트 확인 실패: {res.ErrorMessage}");
            }
            else if (res.Latest is not null)
            {
                string cacheNote = res.FromCache ? " (캐시)" : string.Empty;
                LatestSummary = res.HasNewerVersion
                    ? $"최신 버전: {res.Latest.Tag} (BabelDOC {res.Latest.BabelDocVersion}, {res.Latest.CompatibilityLabel}){cacheNote}"
                    : $"최신 버전 사용 중 ({res.Latest.Tag}){cacheNote}";
                StatusMessage = $"엔진 목록 조회 완료 ({AvailableReleases.Count}개 버전).";
            }
            else
            {
                LatestSummary = "사용 가능한 릴리스를 찾지 못했습니다.";
                StatusMessage = LatestSummary;
            }
        }
        catch (Exception ex)
        {
            SetError($"엔진 업데이트 확인 오류: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanModify))]
    public async Task RunBridgeSelfTestAsync()
    {
        ClearError();
        IsBusy = true;
        StatusMessage = "자체 UI 브리지 호환성(selftest)을 확인하고 있습니다...";
        try
        {
            BridgeCompatibilityProbeResult res = await _lifecycle.ProbeBridgeCompatibilityAsync(null, CancellationToken.None);
            IsBridgeCompatible = res.IsNativeUiCompatible;
            BridgeCompatibilityText = res.Summary;
            StatusMessage = res.IsNativeUiCompatible
                ? "자체 UI 브리지 호환성 검증 통과."
                : "자체 UI 호환성 경고: 레거시 WebUI 사용을 권장합니다.";
        }
        catch (Exception ex)
        {
            IsBridgeCompatible = false;
            BridgeCompatibilityText = $"브리지 검증 오류: {ex.Message}";
            SetError(BridgeCompatibilityText);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanModify))]
    public Task InstallStableAsync()
        => InstallReleaseCoreAsync(_lifecycle.GetStableEngine());

    [RelayCommand(CanExecute = nameof(CanInstallSelected))]
    public Task InstallSelectedAsync()
    {
        if (SelectedRelease is null) return Task.CompletedTask;
        return InstallReleaseCoreAsync(SelectedRelease);
    }

    [RelayCommand(CanExecute = nameof(CanModify))]
    public async Task InstallByTagAsync()
    {
        ClearError();
        string tag = (CustomTagInput ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(tag))
        {
            SetError("설치할 엔진 태그(예: v2.10.2)를 입력해 주세요.");
            return;
        }

        if (!TryGuardIdle(out string? busyReason))
        {
            SetError($"번역 작업 또는 레거시 WebUI가 실행 중이어서 엔진을 설치할 수 없습니다: {busyReason}");
            return;
        }

        IsBusy = true;
        StatusMessage = $"릴리스 태그 '{tag}' 조회 중...";
        EngineReleaseInfo? release = null;
        try
        {
            release = await _lifecycle.GetEngineReleaseByTagAsync(tag, CancellationToken.None);
        }
        catch (Exception ex)
        {
            SetError($"엔진 태그 '{tag}' 조회 실패: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }

        if (release is not null)
        {
            await InstallReleaseCoreAsync(release);
        }
    }

    public async Task InstallReleaseCoreAsync(EngineReleaseInfo release)
    {
        ClearError();
        if (release is null) return;

        bool wasPaused = _queueService?.IsPaused ?? false;
        _queueService?.PauseQueue();
        if (!TryGuardIdle(out string? busyReason))
        {
            if (!wasPaused) _queueService?.ResumeQueue();
            SetError($"번역 작업 또는 레거시 WebUI가 실행 중이어서 엔진을 변경할 수 없습니다: {busyReason}");
            return;
        }

        IsBusy = true;
        ProgressPercent = 0;
        _opCts = new CancellationTokenSource();
        var uiSync = SynchronizationContext.Current;
        try
        {
            StatusMessage = $"엔진 {release.Tag} 다운로드 및 설치를 시작합니다...";
            await _lifecycle.InstallOrUpdateEngineAsync(
                release,
                msg => PostToUi(uiSync, () => StatusMessage = msg),
                pct => PostToUi(uiSync, () => ProgressPercent = Math.Clamp(pct, 0, 100)),
                _opCts.Token);

            RefreshLocalState();
            StatusMessage = $"엔진 {release.Tag} 설치 완료. 자체 UI 브리지 호환성(selftest)을 확인 중입니다...";
            BridgeCompatibilityProbeResult probe = await _lifecycle.ProbeBridgeCompatibilityAsync(null, CancellationToken.None);
            IsBridgeCompatible = probe.IsNativeUiCompatible;
            BridgeCompatibilityText = probe.Summary;
            StatusMessage = probe.IsNativeUiCompatible
                ? $"엔진 {release.Tag} 설치 및 자체 UI 호환성 검증을 완료했습니다."
                : $"엔진 {release.Tag} 설치 완료(경고: 자체 UI 비호환 — 레거시 WebUI에서 사용 가능).";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "엔진 설치가 취소되었습니다. 기존 엔진은 유지됩니다.";
        }
        catch (Exception ex)
        {
            SetError($"엔진 설치 실패 (기존 엔진 유지): {ex.Message}");
        }
        finally
        {
            _opCts?.Dispose();
            _opCts = null;
            IsBusy = false;
            if (!wasPaused) _queueService?.ResumeQueue();
        }
    }

    [RelayCommand]
    public void CancelOperation()
    {
        try { _opCts?.Cancel(); } catch { }
    }

    [RelayCommand(CanExecute = nameof(CanRollback))]
    public async Task RollbackEngineAsync()
    {
        ClearError();
        bool wasPaused = _queueService?.IsPaused ?? false;
        _queueService?.PauseQueue();
        if (!TryGuardIdle(out string? busyReason))
        {
            if (!wasPaused) _queueService?.ResumeQueue();
            SetError($"번역 작업 또는 레거시 WebUI가 실행 중이어서 엔진을 롤백할 수 없습니다: {busyReason}");
            return;
        }

        IsBusy = true;
        var uiSync = SynchronizationContext.Current;
        try
        {
            await _lifecycle.RollbackEngineAsync(
                msg => PostToUi(uiSync, () => StatusMessage = msg),
                CancellationToken.None);
            RefreshLocalState();
            BridgeCompatibilityProbeResult probe = await _lifecycle.ProbeBridgeCompatibilityAsync(null, CancellationToken.None);
            IsBridgeCompatible = probe.IsNativeUiCompatible;
            BridgeCompatibilityText = probe.Summary;
            StatusMessage = $"이전 엔진 버전({InstalledTag})으로 복구를 완료했습니다.";
        }
        catch (Exception ex)
        {
            SetError($"엔진 롤백 실패: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
            if (!wasPaused) _queueService?.ResumeQueue();
        }
    }

    [RelayCommand(CanExecute = nameof(CanModify))]
    public async Task CleanupOldVersionsAsync()
    {
        ClearError();
        if (!TryGuardIdle(out string? busyReason))
        {
            SetError($"번역 작업 또는 레거시 WebUI가 실행 중이어서 구 엔진 버전을 정리할 수 없습니다: {busyReason}");
            return;
        }

        IsBusy = true;
        try
        {
            int removed = await _lifecycle.CleanupOldEnginesAsync(CancellationToken.None);
            RefreshLocalState();
            StatusMessage = removed > 0
                ? $"비활성 엔진 버전 {removed}개를 정리했습니다 (기존 pdf2zh_files 결과물은 userdata\\legacy-results로 안전 이관)."
                : "정리할 비활성 엔진 버전이 없습니다.";
        }
        catch (Exception ex)
        {
            SetError($"구 엔진 정리 실패: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool TryGuardIdle(out string? busyReason) => _lifecycle.EnsureIdle(out busyReason);

    private static void PostToUi(SynchronizationContext? ctx, Action action)
    {
        if (ctx is not null) ctx.Post(_ => action(), null);
        else action();
    }

    private void ClearError() { HasError = false; ErrorMessage = string.Empty; }
    private void SetError(string msg) { ErrorMessage = msg; HasError = true; }
}
