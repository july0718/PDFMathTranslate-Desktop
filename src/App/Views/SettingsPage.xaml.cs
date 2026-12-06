using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PDFMathTranslate.App.ViewModels;

namespace PDFMathTranslate.App.Views;

public partial class SettingsPage : Page
{
    private readonly SettingsViewModel _viewModel;
    private bool _catalogLoaded;

    public SettingsPage(SettingsViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _viewModel.LoadFromCurrentSettings();
        _viewModel.RefreshRollbackState();
        if (!_catalogLoaded)
        {
            _catalogLoaded = true;
            await _viewModel.LoadProviderCatalogAsync();
        }
    }

    private void OnBrowseDefaultOutputClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "기본 출력 폴더 선택",
            InitialDirectory = Directory.Exists(_viewModel.DefaultOutputFolder) ? _viewModel.DefaultOutputFolder : string.Empty
        };
        if (dialog.ShowDialog() == true)
        {
            _viewModel.DefaultOutputFolder = dialog.FolderName;
        }
    }

    private void OnBrowseLegacyConfigClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "가져올 config.v3.toml 선택 (읽기 전용)",
            Filter = "TOML 파일 (*.toml)|*.toml|모든 파일 (*.*)|*.*"
        };
        if (dialog.ShowDialog() == true)
        {
            _viewModel.LegacyConfigPath = dialog.FileName;
        }
    }
}
