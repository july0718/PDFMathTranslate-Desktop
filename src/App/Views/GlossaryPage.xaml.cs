using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PDFMathTranslate.App.ViewModels;

namespace PDFMathTranslate.App.Views;

public partial class GlossaryPage : Page
{
    private readonly GlossaryViewModel _viewModel;

    public GlossaryPage(GlossaryViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        Loaded += (_, _) => _viewModel.RefreshList();
    }

    private async void OnImportExternalCsvClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "외부 용어집 CSV 선택",
            Filter = "CSV 파일 (*.csv)|*.csv|모든 파일 (*.*)|*.*"
        };
        if (dialog.ShowDialog() == true)
        {
            await _viewModel.RegisterExternalFileAsync(dialog.FileName);
        }
    }

    private async void OnDeleteSelectedGlossaryClick(object sender, RoutedEventArgs e)
    {
        var selected = _viewModel.SelectedGlossary;
        if (selected is null) return;

        string prompt = selected.IsManagedInUserData
            ? $"용어집 '{selected.Name}'을(를) 제거할까요?\n\n앱이 관리하는 CSV 파일은 휴지통으로 이동됩니다.\n{selected.FilePath}"
            : $"외부 용어집 '{selected.Name}'을(를) 목록에서 제거할까요?\n\n원본 파일은 삭제되지 않고 유지됩니다.\n{selected.FilePath}";

        MessageBoxResult confirm = MessageBox.Show(
            prompt,
            "용어집 제거 확인",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);

        if (confirm == MessageBoxResult.Yes)
        {
            await _viewModel.DeleteSelectedGlossaryAsync();
        }
    }
}
