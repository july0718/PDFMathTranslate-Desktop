using System.Windows;
using System.Windows.Controls;
using PDFMathTranslate.App.ViewModels;
using PDFMathTranslate.Infrastructure.Lifecycle;

namespace PDFMathTranslate.App.Views;

public partial class LegacyWebUiPage : Page
{
    private readonly LegacyWebUiViewModel _viewModel;
    private readonly ILegacyWebUiHost _host;
    private readonly ShellContext _shellContext;
    private LegacyWebUiWindow? _activeWindow;

    public LegacyWebUiPage(
        LegacyWebUiViewModel viewModel,
        ILegacyWebUiHost host,
        ShellContext shellContext)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _host = host;
        _shellContext = shellContext;
        DataContext = viewModel;
        Loaded += (_, _) => _viewModel.RefreshFromSettings();
    }

    private async void OnConsentCheckClick(object sender, RoutedEventArgs e)
    {
        await _viewModel.SaveConsentAsync(_viewModel.ConsentAccepted);
    }

    private void OnOpenLegacyWindowClick(object sender, RoutedEventArgs e)
    {
        if (_activeWindow is not null && _activeWindow.IsLoaded)
        {
            if (_activeWindow.WindowState == WindowState.Minimized)
                _activeWindow.WindowState = WindowState.Normal;
            _activeWindow.Activate();
            return;
        }

        if (!_viewModel.TryResolveLaunchParameters(
                out string engineExe,
                out string logDir,
                out int port,
                out string outputFolder,
                out _))
        {
            return;
        }

        var win = new LegacyWebUiWindow(
            _host,
            _shellContext.InstallRoot,
            engineExe,
            logDir,
            port,
            outputFolder,
            onReady: url => Dispatcher.Invoke(() => _viewModel.MarkSessionRunning(url)),
            onClosed: () => Dispatcher.Invoke(() =>
            {
                _activeWindow = null;
                _viewModel.MarkSessionStopped();
            }));

        _activeWindow = win;
        win.Show();
    }

    private void OnStopLegacyServerClick(object sender, RoutedEventArgs e)
    {
        if (_activeWindow is not null && _activeWindow.IsLoaded)
        {
            _activeWindow.Close();
        }
        else
        {
            _viewModel.StopServer();
        }
    }
}
