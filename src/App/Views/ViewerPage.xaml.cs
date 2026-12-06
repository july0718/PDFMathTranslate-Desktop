using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using PDFMathTranslate.App.Controls;
using PDFMathTranslate.App.ViewModels;
using PDFMathTranslate.Infrastructure.Viewer;

namespace PDFMathTranslate.App.Views;

public partial class ViewerPage : Page
{
    private readonly ViewerViewModel _viewModel;
    private readonly SharedViewerEnvironmentProvider _envProvider;
    private readonly DocumentTokenRegistry _tokenRegistry;
    private readonly string _viewerAssetsDir;
    private bool _leftInitStarted;
    private bool _rightInitStarted;

    public ViewerPage(
        ViewerViewModel viewModel,
        SharedViewerEnvironmentProvider envProvider,
        DocumentTokenRegistry tokenRegistry)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _envProvider = envProvider;
        _tokenRegistry = tokenRegistry;
        _viewerAssetsDir = Path.Combine(AppContext.BaseDirectory, "web", "pdfviewer");
        DataContext = viewModel;

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.LeftOpenRequested += path => _ = OpenOnLeftAsync(path);
        _viewModel.RightOpenRequested += path => _ = OpenOnRightAsync(path);
        _viewModel.LeftGoToPageRequested += page => LeftViewer.GoToPage(page);
        _viewModel.RightGoToPageRequested += page => RightViewer.GoToPage(page);
        _viewModel.ScaleRequested += scale =>
        {
            LeftViewer.SetScale(scale);
            if (_viewModel.IsCompareMode) RightViewer.SetScale(scale);
        };
        _viewModel.FindRequested += (q, prev, again) => LeftViewer.Find(q, prev, again);
        _viewModel.OpenExternalRequested += OpenExternalPdf;

        LeftViewer.DocumentLoaded += count => Dispatcher.Invoke(() => _viewModel.OnLeftDocumentLoaded(count));
        LeftViewer.PageChanged += (page, total) => Dispatcher.Invoke(() => _viewModel.HandleLeftPageChanged(page, total));
        LeftViewer.ViewerError += (code, msg) => Dispatcher.Invoke(() => _viewModel.ReportError(code, msg));
        LeftViewer.FallbackOpenExternalRequested += OpenExternalPdf;

        RightViewer.DocumentLoaded += count => Dispatcher.Invoke(() => _viewModel.OnRightDocumentLoaded(count));
        RightViewer.PageChanged += (page, total) => Dispatcher.Invoke(() => _viewModel.HandleRightPageChanged(page, total));
        RightViewer.ViewerError += (code, msg) => Dispatcher.Invoke(() => _viewModel.ReportError(code, msg));
        RightViewer.FallbackOpenExternalRequested += OpenExternalPdf;

        Loaded += OnPageLoaded;
    }

    private async void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        ApplyCompareLayout();
        await EnsureLeftInitializedAsync();
        if (!string.IsNullOrWhiteSpace(_viewModel.LeftDocumentPath))
        {
            await LeftViewer.OpenDocumentAsync(_viewModel.LeftDocumentPath);
        }
        if (_viewModel.IsCompareMode)
        {
            await EnsureRightInitializedAsync();
            if (!string.IsNullOrWhiteSpace(_viewModel.RightDocumentPath))
            {
                await RightViewer.OpenDocumentAsync(_viewModel.RightDocumentPath);
            }
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ViewerViewModel.IsCompareMode))
        {
            Dispatcher.Invoke(() =>
            {
                ApplyCompareLayout();
                if (_viewModel.IsCompareMode)
                {
                    _ = EnsureRightInitializedAsync();
                }
            });
        }
    }

    private void ApplyCompareLayout()
    {
        if (_viewModel.IsCompareMode)
        {
            CompareSplitter.Visibility = Visibility.Visible;
            RightViewerBorder.Visibility = Visibility.Visible;
            RightPaneColumn.Width = new GridLength(1, GridUnitType.Star);
        }
        else
        {
            CompareSplitter.Visibility = Visibility.Collapsed;
            RightViewerBorder.Visibility = Visibility.Collapsed;
            RightPaneColumn.Width = new GridLength(0);
        }
    }

    private async Task EnsureLeftInitializedAsync()
    {
        if (_leftInitStarted) return;
        _leftInitStarted = true;
        await LeftViewer.InitializeAsync(_envProvider, _tokenRegistry, _viewerAssetsDir, compareMode: _viewModel.IsCompareMode);
    }

    private async Task EnsureRightInitializedAsync()
    {
        if (_rightInitStarted) return;
        _rightInitStarted = true;
        await RightViewer.InitializeAsync(_envProvider, _tokenRegistry, _viewerAssetsDir, compareMode: true);
    }

    private async Task OpenOnLeftAsync(string path)
    {
        await EnsureLeftInitializedAsync();
        await LeftViewer.OpenDocumentAsync(path);
    }

    private async Task OpenOnRightAsync(string path)
    {
        await EnsureRightInitializedAsync();
        await RightViewer.OpenDocumentAsync(path);
    }

    private void OnOpenLeftFileClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "PDF 파일 열기",
            Filter = "PDF 파일 (*.pdf)|*.pdf"
        };
        if (dialog.ShowDialog() == true)
        {
            _viewModel.OpenLeftDocument(dialog.FileName);
        }
    }

    private void OnOpenRightFileClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "비교할 PDF 파일 열기",
            Filter = "PDF 파일 (*.pdf)|*.pdf"
        };
        if (dialog.ShowDialog() == true)
        {
            _viewModel.OpenRightDocument(dialog.FileName);
        }
    }

    private void OnPageInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _viewModel.GoToPageInputCommand.Execute(null);
        }
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _viewModel.FindNextCommand.Execute(null);
        }
    }

    private static void OpenExternalPdf(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;
        try
        {
            Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
        }
        catch
        {
            // Ignore shell launch failure.
        }
    }
}
