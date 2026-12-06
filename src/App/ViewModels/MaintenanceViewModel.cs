using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFMathTranslate.Infrastructure.Lifecycle;

namespace PDFMathTranslate.App.ViewModels;

public sealed record StorageRowItem(string Category, string SizeDisplay, string Note);

/// <summary>
/// ViewModel for MaintenancePage (05_UI_UX_DESIGN.md §3.8, UI-10):
/// shows read-only storage breakdown and environment diagnostics in WPF, and delegates
/// repair/cleanup/uninstall actions to PDFMathTranslate-Updater.exe (--maintenance|--repair|--diagnostics|--storage).
/// </summary>
public sealed partial class MaintenanceViewModel : ObservableObject
{
    private readonly IDesktopLifecycleFacade _lifecycle;

    public ObservableCollection<StorageRowItem> StorageRows { get; } = new();
    public ObservableCollection<DiagItem> DiagnosticItems { get; } = new();
    public MaintenanceLaunchResult? LastLaunchResult { get; private set; }

    [ObservableProperty] private string _installRootDisplay = string.Empty;
    [ObservableProperty] private string _userDataRootDisplay = string.Empty;
    [ObservableProperty] private string _totalStorageDisplay = "-";
    [ObservableProperty] private string _diagnosticsSummary = "진단을 실행해 설치 상태를 확인하세요.";
    [ObservableProperty] private string _lastSanitizedReport = string.Empty;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private bool _hasError;

    public MaintenanceViewModel(IDesktopLifecycleFacade lifecycle)
    {
        _lifecycle = lifecycle ?? throw new ArgumentNullException(nameof(lifecycle));
        InstallRootDisplay = _lifecycle.InstallRoot;
        UserDataRootDisplay = _lifecycle.UserDataRoot;
    }

    [RelayCommand]
    public async Task RefreshStorageAsync()
    {
        ClearError();
        IsBusy = true;
        try
        {
            StorageBreakdown b = await _lifecycle.AnalyzeStorageAsync(CancellationToken.None);
            StorageRows.Clear();
            StorageRows.Add(new StorageRowItem("현재 데스크톱 앱 (app\\ + 루트)", StorageBreakdown.FormatBytes(b.CurrentAppBytes), "설치된 앱 바이너리"));
            StorageRows.Add(new StorageRowItem("앱 전용 .NET 런타임 (dotnet\\)", StorageBreakdown.FormatBytes(b.AppRuntimeBytes), "v2 전용 공유 런타임"));
            StorageRows.Add(new StorageRowItem("활성 번역 엔진", StorageBreakdown.FormatBytes(b.ActiveEngineBytes), "현재 사용 중인 pdf2zh"));
            StorageRows.Add(new StorageRowItem($"비활성 구 엔진 ({b.InactiveEnginesCount}개)", StorageBreakdown.FormatBytes(b.InactiveEnginesBytes), "정리 시 pdf2zh_files 보존 이관"));
            StorageRows.Add(new StorageRowItem($"앱 롤백 백업 ({b.AppBackupsCount}개)", StorageBreakdown.FormatBytes(b.AppBackupsBytes), "이전 버전 복구용 백업"));
            StorageRows.Add(new StorageRowItem("사용자 데이터 (userdata\\)", StorageBreakdown.FormatBytes(b.UserDataBytes), "설정·기록 DB·용어집·이관 결과"));
            StorageRows.Add(new StorageRowItem("다운로드·임시 스테이징", StorageBreakdown.FormatBytes(b.DownloadCacheBytes + b.TempStagingBytes), "유지보수 관리자에서 정리 가능"));
            StorageRows.Add(new StorageRowItem("로그 및 WebView2 프로필", StorageBreakdown.FormatBytes(b.LogsBytes + b.WebView2Bytes), "진단 로그 및 브라우저 캐시"));
            StorageRows.Add(new StorageRowItem("엔진 내부 번역 결과물", StorageBreakdown.FormatBytes(b.TranslatedPdfsBytes), "자동 정리 제외(항상 보존)"));
            TotalStorageDisplay = StorageBreakdown.FormatBytes(b.TotalBytes);
            StatusMessage = $"저장공간 분석 완료 (총 {TotalStorageDisplay}).";
        }
        catch (Exception ex)
        {
            SetError($"저장공간 분석 실패: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task RunDiagnosticsAsync()
    {
        ClearError();
        IsBusy = true;
        try
        {
            IReadOnlyList<DiagItem> items = await _lifecycle.RunDiagnosticsAsync(checkNetwork: false, CancellationToken.None);
            DiagnosticItems.Clear();
            int ok = 0, warn = 0, err = 0;
            foreach (DiagItem item in items)
            {
                DiagnosticItems.Add(item);
                if (item.Severity == DiagSeverity.Ok) ok++;
                else if (item.Severity == DiagSeverity.Warning) warn++;
                else err++;
            }
            LastSanitizedReport = _lifecycle.ExportSanitizedDiagnosticsReport(items);
            DiagnosticsSummary = $"정상 {ok}건 · 주의 {warn}건 · 오류 {err}건 (개인정보 마스킹됨)";
            StatusMessage = "설치 상태 진단을 완료했습니다.";
        }
        catch (Exception ex)
        {
            SetError($"진단 실행 실패: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public void CopyDiagnosticsReport()
    {
        ClearError();
        if (string.IsNullOrWhiteSpace(LastSanitizedReport))
        {
            SetError("먼저 [진단 실행]을 눌러 보고서를 생성해 주세요.");
            return;
        }
        try
        {
            Clipboard.SetText(LastSanitizedReport);
            StatusMessage = "마스킹된 진단 보고서를 클립보드에 복사했습니다.";
        }
        catch (Exception ex)
        {
            SetError($"클립보드 복사 실패: {ex.Message}");
        }
    }

    [RelayCommand]
    public void LaunchMaintenance() => LaunchMode("--maintenance", "설치 및 유지보수 관리자");

    [RelayCommand]
    public void LaunchRepair() => LaunchMode("--repair", "프로그램 복구 도구");

    [RelayCommand]
    public void LaunchDiagnosticsTool() => LaunchMode("--diagnostics", "설치 상태 진단 도구");

    [RelayCommand]
    public void LaunchStorageTool() => LaunchMode("--storage", "저장공간 관리 도구");

    private void LaunchMode(string modeFlag, string label)
    {
        ClearError();
        MaintenanceLaunchResult res = _lifecycle.LaunchMaintenanceTool(modeFlag);
        LastLaunchResult = res;
        if (res.Launched)
        {
            StatusMessage = $"{label}를 실행했습니다 ({modeFlag}).";
        }
        else
        {
            SetError($"{label} 실행 실패: {res.ErrorMessage}");
        }
    }

    private void ClearError() { HasError = false; ErrorMessage = string.Empty; }
    private void SetError(string msg) { ErrorMessage = msg; HasError = true; }
}
