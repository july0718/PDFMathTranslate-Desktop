using PDFMathTranslate.App.ViewModels;
using Wpf.Ui;
using Wpf.Ui.Abstractions;
using Wpf.Ui.Controls;

namespace PDFMathTranslate.App.Views;

public partial class MainWindow : FluentWindow
{
    private readonly SnackbarService _snackbarService = new();

    public MainWindow(ShellViewModel shellViewModel, INavigationViewPageProvider pageProvider)
    {
        InitializeComponent();
        DataContext = shellViewModel;
        RootNavigation.SetPageProviderService(pageProvider);
        _snackbarService.SetSnackbarPresenter(RootSnackbarPresenter);
        Loaded += (_, _) => RootNavigation.Navigate(typeof(TranslatePage));
    }

    public void NavigateToQueue()
    {
        RootNavigation.Navigate(typeof(QueuePage));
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
