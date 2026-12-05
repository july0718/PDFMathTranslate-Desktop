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
}
