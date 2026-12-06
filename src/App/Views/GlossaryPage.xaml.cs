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
}
