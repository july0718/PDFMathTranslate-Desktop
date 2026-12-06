using System.Windows;
using System.Windows.Controls;
using PDFMathTranslate.App.ViewModels;

namespace PDFMathTranslate.App.Views;

public partial class EnginePage : Page
{
    private readonly EngineViewModel _viewModel;

    public EnginePage(EngineViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        Loaded += (_, _) => _viewModel.RefreshLocalState();
    }

    private async void OnInstallStableClick(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(
            $"권장 안정 엔진({_viewModel.StableTag}, BabelDOC {_viewModel.StableBabelDoc})을 설치(또는 재설치)하시겠습니까?\n\n기존 번역 결과물과 사용자 설정은 보존됩니다.",
            "권장 안정 엔진 설치",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);
        if (confirm == MessageBoxResult.Yes)
        {
            await _viewModel.InstallStableAsync();
        }
    }

    private async void OnInstallSelectedClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedRelease is null) return;
        var rel = _viewModel.SelectedRelease;
        var confirm = MessageBox.Show(
            $"선택한 엔진({rel.Tag}, BabelDOC {rel.BabelDocVersion}, {rel.DisplaySize})을 설치하시겠습니까?\n\n호환성: {rel.CompatibilityLabel}\n설치 후 프로브 및 자체 UI 브리지 호환성 검사를 수행합니다.",
            "엔진 버전 설치",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);
        if (confirm == MessageBoxResult.Yes)
        {
            await _viewModel.InstallSelectedAsync();
        }
    }

    private async void OnInstallByTagClick(object sender, RoutedEventArgs e)
    {
        string tag = (_viewModel.CustomTagInput ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(tag))
        {
            await _viewModel.InstallByTagAsync();
            return;
        }
        var confirm = MessageBox.Show(
            $"엔진 릴리스 태그 '{tag}'을(를) 조회해 설치하시겠습니까?",
            "특정 엔진 버전 설치",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);
        if (confirm == MessageBoxResult.Yes)
        {
            await _viewModel.InstallByTagAsync();
        }
    }

    private async void OnRollbackEngineClick(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(
            $"이전 번역 엔진({_viewModel.PreviousTag})으로 롤백하시겠습니까?",
            "번역 엔진 롤백",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (confirm == MessageBoxResult.Yes)
        {
            await _viewModel.RollbackEngineAsync();
        }
    }

    private async void OnCleanupOldVersionsClick(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(
            "활성 버전과 직전 복구용 버전을 제외한 오래된 엔진 폴더를 정리하시겠습니까?\n\n기존 pdf2zh_files 번역 결과물은 userdata\\legacy-results 폴더로 안전하게 이관됩니다.",
            "비활성 엔진 버전 정리",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);
        if (confirm == MessageBoxResult.Yes)
        {
            await _viewModel.CleanupOldVersionsAsync();
        }
    }
}
