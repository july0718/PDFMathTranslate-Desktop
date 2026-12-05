using PDFMathTranslate.App.ViewModels;
using Wpf.Ui;
using Wpf.Ui.Abstractions;
using Wpf.Ui.Controls;

namespace PDFMathTranslate.App.Views;

public partial class MainWindow : FluentWindow
{
    private readonly SnackbarService _snackbarService = new();
    private readonly ViewerViewModel _viewerViewModel;

    public MainWindow(
        ShellViewModel shellViewModel,
        ViewerViewModel viewerViewModel,
        INavigationViewPageProvider pageProvider)
    {
        InitializeComponent();
        _viewerViewModel = viewerViewModel;
        DataContext = shellViewModel;
        RootNavigation.SetPageProviderService(pageProvider);
        _snackbarService.SetSnackbarPresenter(RootSnackbarPresenter);
        Loaded += (_, _) => RootNavigation.Navigate(typeof(TranslatePage));
    }

    public void NavigateToQueue()
    {
        RootNavigation.Navigate(typeof(QueuePage));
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
