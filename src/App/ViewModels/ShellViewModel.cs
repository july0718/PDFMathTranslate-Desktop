using CommunityToolkit.Mvvm.ComponentModel;

namespace PDFMathTranslate.App.ViewModels;

public sealed partial class ShellViewModel : ObservableObject
{
    [ObservableProperty]
    private string _appVersionText = string.Empty;

    [ObservableProperty]
    private string _engineStatusText = "엔진 없음";

    [ObservableProperty]
    private bool _isEngineAvailable;

    [ObservableProperty]
    private string _activeJobSummaryText = string.Empty;

    [ObservableProperty]
    private bool _isLegacyWebUiActive;

    [ObservableProperty]
    private string _legacySessionBadgeText = string.Empty;

    public ShellViewModel(ShellContext context)
    {
        AppVersionText = $"앱 v{context.AppVersion}";
        if (context.Engine is not null)
        {
            IsEngineAvailable = true;
            EngineStatusText = $"엔진 {context.Engine.Tag} 준비됨";
        }
        else
        {
            IsEngineAvailable = false;
            EngineStatusText = "엔진 없음";
        }
    }

    public void UpdateActiveJobSummary(string summary)
    {
        ActiveJobSummaryText = summary;
    }

    public void UpdateEngineStatus(string? engineTag, bool available)
    {
        IsEngineAvailable = available;
        EngineStatusText = available && !string.IsNullOrWhiteSpace(engineTag)
            ? $"엔진 {engineTag} 준비됨"
            : "엔진 없음";
    }

    public void SetLegacyWebUiActive(bool active)
    {
        IsLegacyWebUiActive = active;
        LegacySessionBadgeText = active ? "레거시 세션 활성" : string.Empty;
    }
}
