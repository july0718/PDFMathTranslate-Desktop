using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFMathTranslate.Core.Services;
using PDFMathTranslate.Infrastructure.Lifecycle;

namespace PDFMathTranslate.App.ViewModels;

/// <summary>
/// ViewModel for LegacyWebUiPage (05_UI_UX_DESIGN.md §3.9, 12_SECURITY_AND_RECOVERY.md):
/// requires explicit network-binding consent before launching LegacyWebUiWindow on demand,
/// tracks active server state, and cleanly stops the owned server on request.
/// </summary>
public sealed partial class LegacyWebUiViewModel : ObservableObject
{
    private readonly ILegacyWebUiHost _host;
    private readonly IDesktopLifecycleFacade _lifecycle;
    private readonly SettingsService _settingsService;
    private readonly ShellContext _shellContext;

    [ObservableProperty] private bool _consentAccepted;
    [ObservableProperty] private int _legacyPort = Backend.DefaultPort;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string _serverUrl = Backend.Url;
    [ObservableProperty] private string _statusMessage = "레거시 WebUI 서버가 중지되어 있습니다.";
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private bool _hasError;

    public bool CanOpenLegacyWebUi => ConsentAccepted;
    public bool CanStopLegacyWebUi => IsRunning;

    public string SecurityNoticeText =>
        "안내: 원본 레거시 WebUI는 v2 자체 설정(settings.json / DPAPI 키)과 별개로 ~/.config/pdf2zh/config.v3.toml을 사용하며, " +
        "원본 엔진 특성상 모든 네트워크 인터페이스(0.0.0.0)에 바인딩되어 같은 네트워크의 다른 기기에서 접근될 수 있습니다. " +
        "또한 레거시 WebUI 세션이 열려 있는 동안에는 앱·엔진 업데이트 및 제거가 안전을 위해 차단됩니다.";

    public LegacyWebUiViewModel(
        ILegacyWebUiHost host,
        IDesktopLifecycleFacade lifecycle,
        SettingsService settingsService,
        ShellContext shellContext)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _lifecycle = lifecycle ?? throw new ArgumentNullException(nameof(lifecycle));
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _shellContext = shellContext ?? throw new ArgumentNullException(nameof(shellContext));
        RefreshFromSettings();
    }

    partial void OnConsentAcceptedChanged(bool value)
    {
        OnPropertyChanged(nameof(CanOpenLegacyWebUi));
    }

    partial void OnIsRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(CanStopLegacyWebUi));
        StopServerCommand.NotifyCanExecuteChanged();
    }

    public void RefreshFromSettings()
    {
        var adv = _settingsService.Current.Advanced;
        ConsentAccepted = adv.LegacyWebUiConsentAccepted;
        LegacyPort = adv.LegacyWebUiPort is >= 1024 and <= 65535 ? adv.LegacyWebUiPort : Backend.DefaultPort;
        IsRunning = _host.IsRunning;
        ServerUrl = $"http://localhost:{LegacyPort}/";
    }

    public async Task SaveConsentAsync(bool accepted)
    {
        ConsentAccepted = accepted;
        await _settingsService.UpdateAsync(s => s with
        {
            Advanced = s.Advanced with { LegacyWebUiConsentAccepted = accepted }
        }, CancellationToken.None);
    }

    public bool TryResolveLaunchParameters(out string engineExePath, out string logDir, out int port, out string outputFolder, out string? error)
    {
        ClearError();
        engineExePath = string.Empty;
        logDir = Path.Combine(_shellContext.InstallRoot, "logs");
        port = LegacyPort is >= 1024 and <= 65535 ? LegacyPort : Backend.DefaultPort;
        outputFolder = _settingsService.Current.Translation.OutputFolder;
        error = null;

        if (!ConsentAccepted)
        {
            error = "레거시 WebUI를 열려면 먼저 네트워크 바인딩 및 설정 분리 안내에 동의해 주세요.";
            SetError(error);
            return false;
        }

        InstalledEngineInfo info = _lifecycle.GetInstalledEngine();
        string? exe = info?.ExePath;
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
        {
            exe = _shellContext.Engine?.ExePath;
        }
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
        {
            error = "설치된 번역 엔진(pdf2zh.exe)을 찾을 수 없습니다. 먼저 [번역 엔진] 메뉴에서 엔진을 설치해 주세요.";
            SetError(error);
            return false;
        }

        engineExePath = exe;
        return true;
    }

    public void MarkSessionRunning(string url)
    {
        IsRunning = true;
        ServerUrl = url;
        StatusMessage = $"레거시 WebUI 세션 실행 중 ({url}) — 창을 닫으면 서버가 자동 종료됩니다.";
    }

    public void MarkSessionStopped()
    {
        IsRunning = false;
        StatusMessage = "레거시 WebUI 서버가 종료되었습니다.";
    }

    [RelayCommand(CanExecute = nameof(CanStopLegacyWebUi))]
    public void StopServer()
    {
        ClearError();
        _host.Stop();
        MarkSessionStopped();
    }

    private void ClearError() { HasError = false; ErrorMessage = string.Empty; }
    private void SetError(string msg) { ErrorMessage = msg; HasError = true; }
}
