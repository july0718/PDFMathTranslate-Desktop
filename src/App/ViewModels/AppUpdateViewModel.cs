using System.Diagnostics;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFMathTranslate.Core.Services;
using PDFMathTranslate.Infrastructure.Lifecycle;

namespace PDFMathTranslate.App.ViewModels;

/// <summary>
/// ViewModel for AppUpdatePage (05_UI_UX_DESIGN.md §3.8, UI-09, MIG-05):
/// checks GitHub Releases, displays release notes, downloads/stages with SHA-256 verification,
/// pauses queue + checks ActivityGate.EnsureIdle before handing off to PDFMathTranslate-Updater.exe,
/// and supports manual rollback to previous backup (including v1.3.0).
/// </summary>
public sealed partial class AppUpdateViewModel : ObservableObject
{
    private readonly IDesktopLifecycleFacade _lifecycle;
    private readonly TranslationQueueService? _queueService;
    private readonly Action _requestAppShutdown;
    private CancellationTokenSource? _downloadCts;
    private string? _previousBackupDir;

    [ObservableProperty] private string _installedVersionText = string.Empty;
    [ObservableProperty] private string _desktopRepoText = string.Empty;
    [ObservableProperty] private string _latestVersionText = "확인 필요";
    [ObservableProperty] private string _publishedAtText = "-";
    [ObservableProperty] private string _sizeText = "-";
    [ObservableProperty] private string _integrityText = "-";
    [ObservableProperty] private string _releaseNotes = string.Empty;
    [ObservableProperty] private string _previousBackupVersion = string.Empty;
    [ObservableProperty] private string _rollbackSummary = string.Empty;
    [ObservableProperty] private bool _hasPreviousBackup;
    [ObservableProperty] private AppUpdateRelease? _latestRelease;
    [ObservableProperty] private int _downloadProgress;
    [ObservableProperty] private bool _isChecking;
    [ObservableProperty] private bool _isDownloading;
    [ObservableProperty] private bool _isHandingOff;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private bool _hasError;

    public bool CanCheck => !IsChecking && !IsDownloading && !IsHandingOff;
    public bool CanApplyUpdate => !IsChecking && !IsDownloading && !IsHandingOff
        && LatestRelease is { HasUpdate: true }
        && !string.IsNullOrWhiteSpace(LatestRelease.Sha256);
    public bool CanCancelDownload => IsDownloading && !IsHandingOff;
    public bool CanRollback => !IsChecking && !IsDownloading && !IsHandingOff && HasPreviousBackup;

    public AppUpdateViewModel(
        IDesktopLifecycleFacade lifecycle,
        TranslationQueueService? queueService = null,
        Action? requestAppShutdown = null)
    {
        _lifecycle = lifecycle ?? throw new ArgumentNullException(nameof(lifecycle));
        _queueService = queueService;
        _requestAppShutdown = requestAppShutdown ?? (() => Application.Current?.Shutdown(0));
        RefreshLocalState();
    }

    partial void OnIsCheckingChanged(bool value) => NotifyCommands();
    partial void OnIsDownloadingChanged(bool value) => NotifyCommands();
    partial void OnIsHandingOffChanged(bool value) => NotifyCommands();
    partial void OnHasPreviousBackupChanged(bool value) => NotifyCommands();
    partial void OnLatestReleaseChanged(AppUpdateRelease? value) => NotifyCommands();

    private void NotifyCommands()
    {
        OnPropertyChanged(nameof(CanCheck));
        OnPropertyChanged(nameof(CanApplyUpdate));
        OnPropertyChanged(nameof(CanCancelDownload));
        OnPropertyChanged(nameof(CanRollback));
        CheckUpdateCommand.NotifyCanExecuteChanged();
        DownloadAndApplyUpdateCommand.NotifyCanExecuteChanged();
        CancelDownloadCommand.NotifyCanExecuteChanged();
        RollbackToPreviousVersionCommand.NotifyCanExecuteChanged();
    }

    public void RefreshLocalState()
    {
        InstalledVersionText = "v" + _lifecycle.DesktopAppVersion;
        DesktopRepoText = _lifecycle.DesktopRepo;
        try
        {
            _previousBackupDir = _lifecycle.GetPreviousAppBackupDir(out string prevVer);
            PreviousBackupVersion = prevVer ?? string.Empty;
            HasPreviousBackup = !string.IsNullOrWhiteSpace(_previousBackupDir) && Directory.Exists(_previousBackupDir);
            RollbackSummary = HasPreviousBackup
                ? $"복구 가능한 이전 버전 백업: {PreviousBackupVersion} ({_previousBackupDir})"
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

    [RelayCommand(CanExecute = nameof(CanCheck))]
    public async Task CheckUpdateAsync()
    {
        ClearError();
        IsChecking = true;
        StatusMessage = "GitHub Releases에서 최신 데스크톱 앱을 확인하고 있습니다...";
        try
        {
            AppUpdateRelease rel = await _lifecycle.CheckAppUpdateAsync(forceRefresh: true, CancellationToken.None);
            LatestRelease = rel;

            LatestVersionText = string.IsNullOrWhiteSpace(rel.LatestVersion)
                ? "확인 실패"
                : rel.LatestVersion + (rel.HasUpdate ? " (업데이트 가능)" : " (최신 버전)");
            PublishedAtText = DateTime.TryParse(rel.PublishedAt, out DateTime dt)
                ? dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
                : "-";
            SizeText = rel.DisplaySize;
            IntegrityText = string.IsNullOrWhiteSpace(rel.Sha256)
                ? "SHA-256 미확인 (자동 업데이트 차단)"
                : $"SHA-256 확인됨 ({rel.Sha256[..Math.Min(12, rel.Sha256.Length)]}…)";
            ReleaseNotes = string.IsNullOrWhiteSpace(rel.ReleaseNotes)
                ? "(릴리스 노트 없음)"
                : rel.ReleaseNotes;

            if (!string.IsNullOrWhiteSpace(rel.ErrorMessage))
            {
                SetError($"업데이트 확인 오류: {rel.ErrorMessage}");
            }
            else if (rel.HasUpdate)
            {
                StatusMessage = $"새 데스크톱 앱({rel.LatestVersion})이 있습니다. 다운로드 및 업데이트를 진행할 수 있습니다.";
            }
            else
            {
                StatusMessage = "현재 최신 데스크톱 앱을 사용 중입니다.";
            }
        }
        catch (Exception ex)
        {
            SetError($"업데이트 확인 실패: {ex.Message}");
        }
        finally
        {
            IsChecking = false;
            RefreshLocalState();
        }
    }

    [RelayCommand(CanExecute = nameof(CanApplyUpdate))]
    public async Task DownloadAndApplyUpdateAsync()
    {
        ClearError();
        if (LatestRelease is null || !LatestRelease.HasUpdate) return;

        bool wasPaused = _queueService?.IsPaused ?? false;
        _queueService?.PauseQueue();
        if (!_lifecycle.EnsureIdle(out string? busyReason))
        {
            if (!wasPaused) _queueService?.ResumeQueue();
            SetError($"번역 작업 또는 레거시 WebUI가 진행 중이어서 업데이트를 시작할 수 없습니다: {busyReason}");
            return;
        }

        IsDownloading = true;
        DownloadProgress = 0;
        _downloadCts = new CancellationTokenSource();
        var uiSync = SynchronizationContext.Current;
        try
        {
            StagedAppUpdate staged = await _lifecycle.DownloadAndStageAppUpdateAsync(
                LatestRelease,
                msg => PostToUi(uiSync, () => StatusMessage = msg),
                pct => PostToUi(uiSync, () => DownloadProgress = Math.Clamp(pct, 0, 100)),
                _downloadCts.Token);

            // Re-verify EnsureIdle right before handoff to Updater
            if (!_lifecycle.EnsureIdle(out string? recheckReason))
            {
                if (!wasPaused) _queueService?.ResumeQueue();
                SetError($"번역 작업 또는 레거시 WebUI가 시작되어 업데이트 적용을 중단했습니다: {recheckReason}");
                return;
            }

            IsHandingOff = true;
            IsDownloading = false;
            IntegrityText = "SHA-256 검증 통과";
            StatusMessage = "독립 업데이트 실행기를 시작하고 앱을 종료합니다...";

            _lifecycle.LaunchUpdaterForStagedUpdate(staged, Environment.ProcessId);
            _requestAppShutdown();
        }
        catch (OperationCanceledException)
        {
            if (!wasPaused) _queueService?.ResumeQueue();
            StatusMessage = "업데이트 다운로드가 취소되었습니다. 기존 앱은 변경되지 않았습니다.";
            DownloadProgress = 0;
        }
        catch (Exception ex)
        {
            if (!wasPaused) _queueService?.ResumeQueue();
            IsHandingOff = false;
            SetError($"앱 업데이트 실패 (기존 앱 유지됨): {ex.Message}");
        }
        finally
        {
            IsDownloading = false;
            _downloadCts?.Dispose();
            _downloadCts = null;
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancelDownload))]
    public void CancelDownload()
    {
        try { _downloadCts?.Cancel(); } catch { }
    }

    [RelayCommand(CanExecute = nameof(CanRollback))]
    public void RollbackToPreviousVersion()
    {
        ClearError();
        RefreshLocalState();
        if (!HasPreviousBackup || string.IsNullOrWhiteSpace(_previousBackupDir))
        {
            SetError("복구할 이전 버전 백업 폴더를 찾을 수 없습니다.");
            return;
        }

        bool wasPaused = _queueService?.IsPaused ?? false;
        _queueService?.PauseQueue();
        if (!_lifecycle.EnsureIdle(out string? busyReason))
        {
            if (!wasPaused) _queueService?.ResumeQueue();
            SetError($"번역 작업 또는 레거시 WebUI가 진행 중이어서 이전 버전으로 복구할 수 없습니다: {busyReason}");
            return;
        }

        try
        {
            IsHandingOff = true;
            StatusMessage = $"이전 버전({PreviousBackupVersion}) 복구 실행기를 시작하고 앱을 종료합니다...";
            _lifecycle.LaunchUpdaterForRollback(_previousBackupDir, PreviousBackupVersion, Environment.ProcessId);
            _requestAppShutdown();
        }
        catch (Exception ex)
        {
            IsHandingOff = false;
            if (!wasPaused) _queueService?.ResumeQueue();
            SetError($"이전 버전 복구 실행 실패: {ex.Message}");
        }
    }

    [RelayCommand]
    public void OpenUpdateLog()
    {
        ClearError();
        try
        {
            string logPath = _lifecycle.GetAppUpdateLogPath();
            string? dir = Path.GetDirectoryName(logPath);
            if (File.Exists(logPath))
            {
                Process.Start(new ProcessStartInfo("notepad.exe", $"\"{logPath}\"") { UseShellExecute = true });
            }
            else if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
            }
            else
            {
                StatusMessage = "아직 기록된 앱 업데이트 로그가 없습니다.";
            }
        }
        catch (Exception ex)
        {
            SetError($"업데이트 로그 열기 실패: {ex.Message}");
        }
    }

    private static void PostToUi(SynchronizationContext? ctx, Action action)
    {
        if (ctx is not null) ctx.Post(_ => action(), null);
        else action();
    }

    private void ClearError() { HasError = false; ErrorMessage = string.Empty; }
    private void SetError(string msg) { ErrorMessage = msg; HasError = true; }
}
