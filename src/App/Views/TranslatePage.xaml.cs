using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PDFMathTranslate.App.ViewModels;

namespace PDFMathTranslate.App.Views;

public partial class TranslatePage : Page
{
    private readonly TranslateViewModel _viewModel;

    public TranslatePage(TranslateViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        _viewModel.NotificationRequested += OnNotificationRequested;
    }

    private void OnNotificationRequested(string title, string message, bool isWarning)
    {
        Dispatcher.Invoke(() =>
        {
            if (Window.GetWindow(this) is MainWindow main)
            {
                main.ShowSnackbar(title, message, isWarning);
            }
        });
    }

    private void OnNavigateToQueueClick(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow main)
        {
            main.NavigateToQueue();
        }
    }

    private void OnNavigateToSettingsClick(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow main)
        {
            main.NavigateToSettings();
        }
    }

    private void OnNavigateToGlossaryClick(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow main)
        {
            main.NavigateToGlossary();
        }
    }

    private async void OnAddFilesClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "번역할 PDF 파일 선택",
            Filter = "PDF 파일 (*.pdf)|*.pdf",
            Multiselect = true
        };
        if (dialog.ShowDialog() == true)
        {
            await _viewModel.AddFilesAsync(dialog.FileNames);
        }
    }

    private void OnFileDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnFileDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            await _viewModel.AddFilesAsync(files);
        }
    }

    private void OnBrowseOutputFolderClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "번역 결과 저장 폴더 선택",
            InitialDirectory = Directory.Exists(_viewModel.OutputFolder) ? _viewModel.OutputFolder : string.Empty
        };
        if (dialog.ShowDialog() == true)
        {
            _viewModel.OutputFolder = dialog.FolderName;
        }
    }

    private void OnOpenOutputFolderClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_viewModel.OutputFolder)) return;
        Directory.CreateDirectory(_viewModel.OutputFolder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_viewModel.OutputFolder}\"") { UseShellExecute = true });
    }

    private void OnAttachGlossaryClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "첨부할 용어집 CSV 선택",
            Filter = "CSV 파일 (*.csv)|*.csv",
            Multiselect = true
        };
        if (dialog.ShowDialog() == true)
        {
            foreach (string file in dialog.FileNames)
            {
                _viewModel.AttachGlossary(file);
            }
        }
    }

    private void OnOpenInViewerClick(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is not MainWindow main) return;
        var pdfs = _viewModel.LastOutputPaths.Where(p => p.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) && File.Exists(p)).ToList();
        if (pdfs.Count == 0) return;

        string? mono = pdfs.FirstOrDefault(p => Path.GetFileName(p).Contains("mono", StringComparison.OrdinalIgnoreCase)) ?? pdfs[0];
        string? dual = pdfs.FirstOrDefault(p => Path.GetFileName(p).Contains("dual", StringComparison.OrdinalIgnoreCase));
        if (string.Equals(mono, dual, StringComparison.OrdinalIgnoreCase)) dual = null;
        main.NavigateToViewer(sourcePath: null, monoPath: mono, dualPath: dual);
    }
}
