using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using PDFMathTranslate.App.ViewModels;

namespace PDFMathTranslate.App.Views;

public partial class HistoryPage : Page
{
    private readonly HistoryViewModel _viewModel;

    public HistoryPage(HistoryViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        Loaded += async (_, _) => await _viewModel.RefreshAsync();
    }

    private void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string folder && Directory.Exists(folder))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
    }

    private void OnOpenInViewerClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is HistoryItemViewModel item &&
            Window.GetWindow(this) is MainWindow main)
        {
            main.NavigateToViewer(item.InputPath, item.MonoOutputPath, item.DualOutputPath);
        }
    }
}
