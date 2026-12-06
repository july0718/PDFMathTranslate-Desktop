using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using PDFMathTranslate.Infrastructure.Lifecycle;

namespace PDFMathTranslate.App.Views;

/// <summary>
/// Separate WebView2 window for Legacy Gradio WebUI (05_UI_UX_DESIGN.md §3.9, 12_SECURITY_AND_RECOVERY.md):
/// - Uses root\WebView2 profile (separate from userdata\WebView2Viewer)
/// - Restricts navigation to http://localhost:&lt;port&gt; / 127.0.0.1:&lt;port&gt; / about:blank
/// - Routes WebView2 downloads into settings.Translation.OutputFolder
/// - Stops owned Backend server cleanly on close.
/// </summary>
public partial class LegacyWebUiWindow : Window
{
    private readonly ILegacyWebUiHost _host;
    private readonly string _installRoot;
    private readonly string _engineExePath;
    private readonly string _logDir;
    private readonly int _port;
    private readonly string _outputFolder;
    private readonly Action<string>? _onReady;
    private readonly Action? _onClosed;
    private CancellationTokenSource? _cts;
    private bool _webViewInitialized;

    public LegacyWebUiWindow(
        ILegacyWebUiHost host,
        string installRoot,
        string engineExePath,
        string logDir,
        int port,
        string outputFolder,
        Action<string>? onReady = null,
        Action? onClosed = null)
    {
        InitializeComponent();
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _installRoot = installRoot;
        _engineExePath = engineExePath;
        _logDir = logDir;
        _port = port;
        _outputFolder = outputFolder;
        _onReady = onReady;
        _onClosed = onClosed;

        Loaded += async (_, _) => await StartAndConnectAsync();
        Closed += OnWindowClosed;
    }

    private async void OnRetryClick(object sender, RoutedEventArgs e)
    {
        await StartAndConnectAsync();
    }

    private async Task StartAndConnectAsync()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        CancellationToken ct = _cts.Token;

        OverlayMessageText.Visibility = Visibility.Visible;
        LegacyWebView.Visibility = Visibility.Collapsed;
        OverlayMessageText.Text = $"레거시 WebUI 서버를 포트 {_port}에서 시작하고 있습니다...";
        StatusBannerText.Text = $"레거시 세션 시작 중 (http://localhost:{_port}/) — 창을 닫으면 서버가 종료됩니다.";

        try
        {
            await _host.StartAsync(
                _engineExePath,
                _logDir,
                _port,
                msg => Dispatcher.BeginInvoke(() =>
                {
                    OverlayMessageText.Text = msg;
                    StatusBannerText.Text = msg;
                }),
                ct);

            ct.ThrowIfCancellationRequested();

            if (!_webViewInitialized)
            {
                string legacyProfile = Path.Combine(_installRoot, "WebView2");
                Directory.CreateDirectory(legacyProfile);
                CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, legacyProfile);
                await LegacyWebView.EnsureCoreWebView2Async(env);

                CoreWebView2 core = LegacyWebView.CoreWebView2;
                core.NavigationStarting += (_, args) =>
                {
                    if (!Uri.TryCreate(args.Uri, UriKind.Absolute, out Uri? target)
                        || !LegacyWebUiHost.IsAllowedLegacyNavigationUri(target, _port))
                    {
                        args.Cancel = true;
                        if (args.IsUserInitiated && Uri.TryCreate(args.Uri, UriKind.Absolute, out Uri? extUri)
                            && (extUri.Scheme == Uri.UriSchemeHttp || extUri.Scheme == Uri.UriSchemeHttps))
                        {
                            TryOpenExternal(extUri);
                        }
                    }
                };
                core.NewWindowRequested += (_, args) =>
                {
                    args.Handled = true;
                    if (args.IsUserInitiated && Uri.TryCreate(args.Uri, UriKind.Absolute, out Uri? extUri)
                        && (extUri.Scheme == Uri.UriSchemeHttp || extUri.Scheme == Uri.UriSchemeHttps))
                    {
                        TryOpenExternal(extUri);
                    }
                };
                core.DownloadStarting += (_, args) =>
                {
                    try
                    {
                        if (!string.IsNullOrWhiteSpace(_outputFolder))
                        {
                            Directory.CreateDirectory(_outputFolder);
                            string suggested = Path.GetFileName(args.ResultFilePath);
                            if (string.IsNullOrWhiteSpace(suggested)) suggested = "legacy-output.pdf";
                            args.ResultFilePath = ResolveNonCollidingPath(_outputFolder, suggested);
                        }
                    }
                    catch { }
                };

                _webViewInitialized = true;
            }

            string url = _host.ServerUrl;
            StatusBannerText.Text = $"레거시 세션 활성 ({url}) — 창을 닫으면 서버가 자동 종료됩니다.";
            OverlayMessageText.Visibility = Visibility.Collapsed;
            LegacyWebView.Visibility = Visibility.Visible;
            LegacyWebView.CoreWebView2.Navigate(url);
            _onReady?.Invoke(url);
        }
        catch (OperationCanceledException)
        {
            // Window closed or retry triggered.
        }
        catch (Exception ex)
        {
            OverlayMessageText.Visibility = Visibility.Visible;
            LegacyWebView.Visibility = Visibility.Collapsed;
            OverlayMessageText.Text = $"레거시 WebUI를 열 수 없습니다.\n\n{ex.Message}";
            StatusBannerText.Text = "레거시 WebUI 연결 실패 — [다시 연결]을 누르거나 로그를 확인해 주세요.";
        }
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        try { _cts?.Cancel(); } catch { }
        try { _cts?.Dispose(); } catch { }
        _cts = null;

        try { LegacyWebView.Dispose(); } catch { }
        try { _host.Stop(); } catch { }
        _onClosed?.Invoke();
    }

    private static string ResolveNonCollidingPath(string folder, string fileName)
    {
        string dest = Path.Combine(folder, fileName);
        if (!File.Exists(dest)) return dest;
        string stem = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        for (int i = 2; i < 1000; i++)
        {
            string candidate = Path.Combine(folder, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        return dest;
    }

    private static void TryOpenExternal(Uri uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch { }
    }
}
