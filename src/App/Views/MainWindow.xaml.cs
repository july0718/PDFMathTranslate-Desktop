using PDFMathTranslate.App.Services;
using PDFMathTranslate.App.ViewModels;
using Wpf.Ui;
using Wpf.Ui.Abstractions;
using Wpf.Ui.Controls;

namespace PDFMathTranslate.App.Views;

public partial class MainWindow : FluentWindow
{
    private readonly SnackbarService _snackbarService = new();
    private readonly ViewerViewModel _viewerViewModel;
    private readonly LocalizationService _localization;

    private Type _initialPageType = typeof(TranslatePage);

    public MainWindow(
        ShellViewModel shellViewModel,
        ViewerViewModel viewerViewModel,
        LocalizationService localization,
        INavigationViewPageProvider pageProvider)
    {
        InitializeComponent();
        _viewerViewModel = viewerViewModel;
        _localization = localization;
        DataContext = shellViewModel;
        RootNavigation.SetPageProviderService(pageProvider);
        _snackbarService.SetSnackbarPresenter(RootSnackbarPresenter);
        _localization.LanguageChanged += _ => Dispatcher.Invoke(ApplyLocalizedNavigationLabels);
        ApplyLocalizedNavigationLabels();
        Loaded += (_, _) => RootNavigation.Navigate(_initialPageType);
    }

    public void SetInitialPageByName(string? pageName)
    {
        if (string.IsNullOrWhiteSpace(pageName)) return;
        _initialPageType = pageName.Trim().ToLowerInvariant() switch
        {
            "queue" => typeof(QueuePage),
            "history" => typeof(HistoryPage),
            "viewer" => typeof(ViewerPage),
            "glossary" => typeof(GlossaryPage),
            "settings" => typeof(SettingsPage),
            "engine" => typeof(EnginePage),
            "maintenance" or "update" => typeof(MaintenancePage),
            "legacy" or "webui" => typeof(LegacyWebUiPage),
            _ => typeof(TranslatePage)
        };
    }

    private void ApplyLocalizedNavigationLabels()
    {
        NavTranslateItem.Content = _localization["NavTranslate"];
        NavQueueItem.Content = _localization["NavQueue"];
        NavHistoryItem.Content = _localization["NavHistory"];
        NavViewerItem.Content = _localization["NavViewer"];
        NavGlossaryItem.Content = _localization["NavGlossary"];
        NavSettingsItem.Content = _localization["NavSettings"];
        NavEngineItem.Content = _localization["NavEngine"];
        NavMaintenanceItem.Content = _localization["NavMaintenance"];
        NavLegacyWebUiItem.Content = _localization["NavLegacyWebUi"];
    }

    public void NavigateToQueue()
    {
        RootNavigation.Navigate(typeof(QueuePage));
    }

    public void NavigateToSettings()
    {
        RootNavigation.Navigate(typeof(SettingsPage));
    }

    public void NavigateToGlossary()
    {
        RootNavigation.Navigate(typeof(GlossaryPage));
    }

    public bool NavigateToPage(Type pageType)
    {
        return RootNavigation.Navigate(pageType);
    }

    public void NavigateToViewer(string? sourcePath, string? monoPath, string? dualPath)
    {
        _viewerViewModel.LoadFromTranslation(sourcePath, monoPath, dualPath);
        RootNavigation.Navigate(typeof(ViewerPage));
    }

    public void ShowSnackbar(string title, string message, bool isWarning)
    {
        _snackbarService.Show(
            title,
            message,
            isWarning ? ControlAppearance.Caution : ControlAppearance.Success,
            new SymbolIcon(isWarning ? SymbolRegular.Warning24 : SymbolRegular.CheckmarkCircle24),
            TimeSpan.FromSeconds(4));
    }
}
