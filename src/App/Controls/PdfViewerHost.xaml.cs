using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using PDFMathTranslate.Infrastructure.Viewer;

namespace PDFMathTranslate.App.Controls;

/// <summary>
/// Shares a single CoreWebView2Environment per userdata\WebView2Viewer directory across
/// left/right PdfViewerHost instances (10_PDF_VIEWER_DESIGN.md §2, §4), strictly separate
/// from the legacy WebUI's root\WebView2 profile.
/// </summary>
public sealed class SharedViewerEnvironmentProvider
{
    private readonly string _viewerProfileDir;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CoreWebView2Environment? _env;

    public string ViewerProfileDirectory => _viewerProfileDir;

    public SharedViewerEnvironmentProvider(string userDataRoot)
    {
        _viewerProfileDir = Path.Combine(Path.GetFullPath(userDataRoot), "WebView2Viewer");
    }

    public async Task<CoreWebView2Environment> GetOrCreateAsync()
    {
        if (_env is not null) return _env;
        await _gate.WaitAsync();
        try
        {
            if (_env is not null) return _env;
            Directory.CreateDirectory(_viewerProfileDir);
            _env = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: _viewerProfileDir,
                options: null);
            return _env;
        }
        finally
        {
            _gate.Release();
        }
    }
}

public partial class PdfViewerHost : UserControl, IDisposable
{
    private SharedViewerEnvironmentProvider? _envProvider;
    private DocumentTokenRegistry? _tokenRegistry;
    private string? _viewerAssetsDir;
    private bool _compareMode;
    private bool _isInitialized;
    private bool _isReady;
    private bool _initFailed;
    private string? _currentToken;
    private string? _currentFilePath;
    private string? _pendingOpenUrl;
    private bool _disposed;

    public event Action<int>? DocumentLoaded;
    public event Action<int, int>? PageChanged;
    public event Action<double, string?>? ScaleChanged;
    public event Action<string, string>? ViewerError;
    public event Action<string>? FallbackOpenExternalRequested;

    public bool IsFallbackActive => _initFailed;
    public string? CurrentFilePath => _currentFilePath;

    public PdfViewerHost()
    {
        InitializeComponent();
    }

    public async Task InitializeAsync(
        SharedViewerEnvironmentProvider envProvider,
        DocumentTokenRegistry tokenRegistry,
        string viewerAssetsDir,
        bool compareMode)
    {
        if (_isInitialized || _initFailed) return;

        _envProvider = envProvider;
        _tokenRegistry = tokenRegistry;
        _viewerAssetsDir = Path.GetFullPath(viewerAssetsDir);
        _compareMode = compareMode;

        if (!File.Exists(Path.Combine(_viewerAssetsDir, "web", "viewer.html")))
        {
            ShowFallback("PDF.js 뷰어 자산(web\\pdfviewer\\web\\viewer.html)을 찾을 수 없습니다. 외부 프로그램으로 열어 주세요.");
            return;
        }

        try
        {
            CoreWebView2Environment env = await _envProvider.GetOrCreateAsync();
            await WebView.EnsureCoreWebView2Async(env);

            CoreWebView2 core = WebView.CoreWebView2;

            // Security settings (10_PDF_VIEWER_DESIGN.md §4)
#if DEBUG
            core.Settings.AreDevToolsEnabled = true;
#else
            core.Settings.AreDevToolsEnabled = false;
#endif
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsWebMessageEnabled = true;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsStatusBarEnabled = false;

            core.SetVirtualHostNameToFolderMapping(
                WebViewSecurityPolicy.ViewerHost,
                _viewerAssetsDir,
                CoreWebView2HostResourceAccessKind.DenyCors);

            core.AddWebResourceRequestedFilter(
                DocumentTokenRegistry.DocumentUrlPrefix + "*",
                CoreWebView2WebResourceContext.All);

            core.WebResourceRequested += OnWebResourceRequested;
            core.NavigationStarting += OnNavigationStarting;
            core.FrameNavigationStarting += OnFrameNavigationStarting;
            core.NewWindowRequested += OnNewWindowRequested;
            core.DownloadStarting += OnDownloadStarting;
            core.WebMessageReceived += OnWebMessageReceived;

            _isInitialized = true;
            string modeQuery = _compareMode ? "?mode=compare" : string.Empty;
            core.Navigate($"{WebViewSecurityPolicy.ViewerOrigin}/web/viewer.html{modeQuery}");
        }
        catch (Exception ex)
        {
            ShowFallback($"Microsoft Edge WebView2 런타임을 사용할 수 없거나 초기화에 실패했습니다. ({ex.Message})");
        }
    }

    public Task OpenDocumentAsync(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            ViewerError?.Invoke("FILE_NOT_FOUND", $"PDF 파일을 찾을 수 없습니다: {filePath}");
            return Task.CompletedTask;
        }

        _currentFilePath = Path.GetFullPath(filePath);
        if (_initFailed)
        {
            return Task.CompletedTask;
        }

        if (_tokenRegistry is null) return Task.CompletedTask;

        // Revoke previous token when switching documents
        if (!string.IsNullOrEmpty(_currentToken))
        {
            _tokenRegistry.Revoke(_currentToken);
            _currentToken = null;
        }

        (string token, string docUrl) = _tokenRegistry.Register(_currentFilePath);
        _currentToken = token;

        if (_isReady && WebView.CoreWebView2 is not null)
        {
            PostCommand(new { type = "open", url = docUrl });
        }
        else
        {
            _pendingOpenUrl = docUrl;
        }

        return Task.CompletedTask;
    }

    public void GoToPage(int page)
    {
        if (!_isReady || WebView.CoreWebView2 is null || page < 1) return;
        PostCommand(new { type = "goToPage", page });
    }

    public void SetScale(string scaleValue)
    {
        if (!_isReady || WebView.CoreWebView2 is null || string.IsNullOrWhiteSpace(scaleValue)) return;
        PostCommand(new { type = "setScale", value = scaleValue });
    }

    public void Find(string query, bool previous = false, bool again = false)
    {
        if (!_isReady || WebView.CoreWebView2 is null) return;
        PostCommand(new { type = "find", query = query ?? string.Empty, previous, again });
    }

    public void ForceRender()
    {
        if (!_isReady || WebView.CoreWebView2 is null) return;
        PostCommand(new { type = "forceRender" });
    }

    public void CloseDocument()
    {
        if (!string.IsNullOrEmpty(_currentToken) && _tokenRegistry is not null)
        {
            _tokenRegistry.Revoke(_currentToken);
            _currentToken = null;
        }
        _currentFilePath = null;
        _pendingOpenUrl = null;
        if (_isReady && WebView.CoreWebView2 is not null)
        {
            PostCommand(new { type = "close" });
        }
    }

    private void PostCommand(object payload)
    {
        try
        {
            string json = JsonSerializer.Serialize(payload);
            WebView.CoreWebView2?.PostWebMessageAsJson(json);
        }
        catch
        {
            // Ignore during teardown.
        }
    }

    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (_tokenRegistry is null || WebView.CoreWebView2 is null) return;

        string corsBase = string.Join("\r\n", new[]
        {
            $"Access-Control-Allow-Origin: {WebViewSecurityPolicy.ViewerOrigin}",
            "Access-Control-Allow-Methods: GET, HEAD, OPTIONS",
            "Access-Control-Allow-Headers: Range",
            "Access-Control-Expose-Headers: Accept-Ranges, Content-Range, Content-Length",
            "Cache-Control: no-store"
        });

        if (string.Equals(e.Request.Method, "OPTIONS", StringComparison.OrdinalIgnoreCase))
        {
            e.Response = WebView.CoreWebView2.Environment.CreateWebResourceResponse(
                Stream.Null, 204, "No Content", corsBase);
            return;
        }

        if (!_tokenRegistry.TryResolveFromUri(e.Request.Uri, out string filePath) || !File.Exists(filePath))
        {
            e.Response = WebView.CoreWebView2.Environment.CreateWebResourceResponse(
                Stream.Null, 404, "Not Found", $"Content-Type: text/plain\r\n{corsBase}");
            return;
        }

        long totalLength = new FileInfo(filePath).Length;
        string? rangeHeader = e.Request.Headers.Contains("Range") ? e.Request.Headers.GetHeader("Range") : null;
        ByteRangeResult range = DocumentTokenRegistry.ParseByteRange(rangeHeader, totalLength);

        if (!range.IsSatisfiable)
        {
            e.Response = WebView.CoreWebView2.Environment.CreateWebResourceResponse(
                Stream.Null, 416, "Range Not Satisfiable",
                $"Content-Range: {range.ContentRangeHeader}\r\nAccept-Ranges: bytes\r\n{corsBase}");
            return;
        }

        Stream slice = DocumentTokenRegistry.OpenSliceStream(filePath, range.Start, range.Length);
        if (range.IsRangeRequest)
        {
            string headers = string.Join("\r\n", new[]
            {
                "Content-Type: application/pdf",
                "Accept-Ranges: bytes",
                $"Content-Length: {range.Length}",
                $"Content-Range: {range.ContentRangeHeader}",
                corsBase
            });
            e.Response = WebView.CoreWebView2.Environment.CreateWebResourceResponse(slice, 206, "Partial Content", headers);
        }
        else
        {
            string headers = string.Join("\r\n", new[]
            {
                "Content-Type: application/pdf",
                "Accept-Ranges: bytes",
                $"Content-Length: {range.Length}",
                corsBase
            });
            e.Response = WebView.CoreWebView2.Environment.CreateWebResourceResponse(slice, 200, "OK", headers);
        }
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        ViewerNavigationDecision decision = WebViewSecurityPolicy.EvaluateNavigation(e.Uri);
        if (decision == ViewerNavigationDecision.Allow) return;

        e.Cancel = true;
        if (decision == ViewerNavigationDecision.PromptExternalBrowser)
        {
            PromptOpenExternalUrl(e.Uri);
        }
    }

    private void OnFrameNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (WebViewSecurityPolicy.EvaluateFrameNavigation(e.Uri) != ViewerNavigationDecision.Allow)
        {
            e.Cancel = true;
        }
    }

    private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        if (WebViewSecurityPolicy.ShouldCancelDownload(e.DownloadOperation?.Uri))
        {
            e.Cancel = true;
            e.Handled = true;
        }
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (WebViewSecurityPolicy.EvaluateNavigation(e.Uri) == ViewerNavigationDecision.PromptExternalBrowser)
        {
            PromptOpenExternalUrl(e.Uri);
        }
    }

    private void PromptOpenExternalUrl(string url)
    {
        MessageBoxResult answer = MessageBox.Show(
            $"PDF 문서의 외부 링크를 기본 브라우저로 열겠습니까?\n\n{url}",
            "외부 링크 열기 확인",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer == MessageBoxResult.Yes)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch
            {
                // Ignore shell launch error.
            }
        }
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!WebViewSecurityPolicy.IsAllowedWebMessageSource(e.Source))
        {
            return;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(e.WebMessageAsJson);
            JsonElement root = doc.RootElement;
            if (!root.TryGetProperty("type", out JsonElement typeEl)) return;
            string? type = typeEl.GetString();

            switch (type)
            {
                case "ready":
                    _isReady = true;
                    if (!string.IsNullOrEmpty(_pendingOpenUrl))
                    {
                        string url = _pendingOpenUrl;
                        _pendingOpenUrl = null;
                        PostCommand(new { type = "open", url });
                    }
                    break;

                case "loaded":
                    int count = root.TryGetProperty("pageCount", out JsonElement pc) ? pc.GetInt32() : 0;
                    DocumentLoaded?.Invoke(count);
                    break;

                case "pageChanged":
                    int page = root.TryGetProperty("page", out JsonElement pg) ? pg.GetInt32() : 1;
                    int total = root.TryGetProperty("pageCount", out JsonElement tot) ? tot.GetInt32() : 0;
                    PageChanged?.Invoke(page, total);
                    break;

                case "scaleChanged":
                    double scale = root.TryGetProperty("scale", out JsonElement sc) ? sc.GetDouble() : 1.0;
                    string? preset = root.TryGetProperty("presetValue", out JsonElement pv) && pv.ValueKind == JsonValueKind.String
                        ? pv.GetString()
                        : null;
                    ScaleChanged?.Invoke(scale, preset);
                    break;

                case "error":
                    string code = root.TryGetProperty("code", out JsonElement ce) ? (ce.GetString() ?? "VIEWER_ERROR") : "VIEWER_ERROR";
                    string message = root.TryGetProperty("message", out JsonElement me) ? (me.GetString() ?? "Unknown viewer error") : "Unknown viewer error";
                    ViewerError?.Invoke(code, message);
                    break;
            }
        }
        catch
        {
            // Ignore malformed messages.
        }
    }

    private void ShowFallback(string message)
    {
        _initFailed = true;
        WebView.Visibility = Visibility.Collapsed;
        FallbackMessageText.Text = message;
        FallbackPanel.Visibility = Visibility.Visible;
    }

    private void OnFallbackOpenExternalClick(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_currentFilePath))
        {
            FallbackOpenExternalRequested?.Invoke(_currentFilePath);
        }
    }

    private void OnHostIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        // Phase 0 R-5: Re-trigger rendering when a hidden viewer tab becomes visible again.
        if (e.NewValue is true && _isReady)
        {
            ForceRender();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CloseDocument();
        try { WebView.Dispose(); } catch { }
    }
}
