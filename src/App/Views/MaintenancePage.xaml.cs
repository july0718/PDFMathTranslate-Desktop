using System.Windows.Controls;
using PDFMathTranslate.App.ViewModels;

namespace PDFMathTranslate.App.Views;

public partial class MaintenancePage : Page
{
    private readonly MaintenanceViewModel _viewModel;
    private readonly AppUpdatePage _appUpdatePage;
    private bool _initialLoaded;

    public MaintenancePage(MaintenanceViewModel viewModel, AppUpdatePage appUpdatePage)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _appUpdatePage = appUpdatePage;
        DataContext = viewModel;
        AppUpdateHostFrame.Content = _appUpdatePage;
        Loaded += async (_, _) =>
        {
            if (!_initialLoaded)
            {
                _initialLoaded = true;
                await _viewModel.RefreshStorageAsync();
            }
        };
    }
}
