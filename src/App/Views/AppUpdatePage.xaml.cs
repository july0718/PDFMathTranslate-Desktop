using System.Windows;
using System.Windows.Controls;
using PDFMathTranslate.App.ViewModels;

namespace PDFMathTranslate.App.Views;

public partial class AppUpdatePage : Page
{
    private readonly AppUpdateViewModel _viewModel;

    public AppUpdatePage(AppUpdateViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        Loaded += (_, _) => _viewModel.RefreshLocalState();
    }

    private async void OnApplyUpdateClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.LatestRelease is null) return;
        var rel = _viewModel.LatestRelease;
        var confirm = MessageBox.Show(
            $"PDFMathTranslate Desktop을 {rel.InstalledVersion} → {rel.LatestVersion} ({rel.DisplaySize})로 업데이트하시겠습니까?\n\n" +
            "• SHA-256 무결성 검증 후 기존 앱을 자동 백업하고 독립 실행기로 교체합니다.\n" +
            "• 번역 엔진, 사용자 설정 및 번역 결과물은 그대로 보존됩니다.\n" +
            "• 실패 시 이전 버전으로 자동 복구됩니다.",
            "데스크톱 앱 업데이트 승인",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);
        if (confirm == MessageBoxResult.Yes)
        {
            await _viewModel.DownloadAndApplyUpdateAsync();
        }
    }

    private void OnRollbackClick(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(
            $"이전 정상 작동 데스크톱 앱({_viewModel.PreviousBackupVersion})으로 복구하시겠습니까?\n\n앱이 종료된 뒤 이전 버전으로 다시 실행됩니다. (엔진·번역 결과물·사용자 설정·.NET 런타임은 보존됩니다.)",
            "이전 버전으로 복구",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (confirm == MessageBoxResult.Yes)
        {
            _viewModel.RollbackToPreviousVersion();
        }
    }
}
