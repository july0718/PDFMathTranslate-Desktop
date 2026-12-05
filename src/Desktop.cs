using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

internal static class DesktopApp
{
    internal const string Title = "PDFMathTranslate Desktop";
    [DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")]
    internal static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int pid);

    [STAThread]
    internal static void Main()
    {
        SetProcessDPIAware();
        string name = @"Local\PDFMathTranslateDesktop-v1-" + WindowsIdentity.GetCurrent().User.Value;
        bool first;
        using (var activate = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-Activate"))
        using (var instance = new Mutex(true, name, out first))
        {
            if (!first)
            {
                AllowSetForegroundWindow(-1);
                activate.Set();
                return;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                using (var form = new DesktopWindow(AppDomain.CurrentDomain.BaseDirectory))
                {
                    // Create the handle on the UI thread before secondary launches can signal it.
                    IntPtr hwnd = form.Handle;
                    var wait = ThreadPool.RegisterWaitForSingleObject(activate, delegate {
                        try { form.BeginInvoke((Action)form.RestoreWindow); }
                        catch (InvalidOperationException) { }
                    }, null, -1, false);
                    try { Application.Run(form); }
                    finally { wait.Unregister(null); }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { instance.ReleaseMutex(); }
        }
    }
}

internal sealed class DesktopWindow : Form
{
    private readonly Backend backend;
    private readonly string profile, logs, sessionLog;
    private readonly object logLock = new object();
    private readonly CancellationTokenSource cancel = new CancellationTokenSource();
    private readonly NotifyIcon tray;
    private readonly ToolStripMenuItem downloads, retry;
    private readonly Label message;
    private WebView2 browser;
    private Task loading = Task.FromResult(0);
    private bool exiting, closed, explainedHide;

    internal DesktopWindow(string root)
    {
        Text = DesktopApp.Title;
        Font = new Font("Segoe UI", 10);
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1160, 860);
        MinimumSize = new Size(620, 420);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        profile = Path.Combine(root, "WebView2");
        logs = Path.Combine(root, "logs");
        Directory.CreateDirectory(logs);
        sessionLog = Path.Combine(logs, "desktop-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")
            + "-" + Process.GetCurrentProcess().Id + ".log");
        backend = new Backend(Path.Combine(root, @"runtime\pdf2zh\pdf2zh.exe"), logs);
        message = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
            Padding = new Padding(24), Text = "번역 서버를 확인하고 있습니다…" };
        var menu = new MenuStrip();
        var app = new ToolStripMenuItem("앱(&A)");
        retry = new ToolStripMenuItem("다시 연결", null, delegate { StartConnection(); });
        downloads = new ToolStripMenuItem("다운로드 목록", null, delegate {
            if (browser != null && browser.CoreWebView2 != null)
                browser.CoreWebView2.OpenDefaultDownloadDialog();
        }) { Enabled = false };
        app.DropDownItems.Add(retry);
        app.DropDownItems.Add(downloads);
        app.DropDownItems.Add("로그 폴더 열기", null, delegate { Process.Start("explorer.exe", "\"" + logs + "\""); });
        app.DropDownItems.Add(new ToolStripSeparator());
        app.DropDownItems.Add("창 숨기기", null, delegate { HideToTray(); });
        app.DropDownItems.Add(new ToolStripMenuItem("앱 종료…", null, delegate { ConfirmExit(); },
            Keys.Control | Keys.Shift | Keys.Q));
        menu.Items.Add(app);
        Controls.Add(message);
        Controls.Add(menu);
        MainMenuStrip = menu;
        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("앱 열기", null, delegate { RestoreWindow(); });
        trayMenu.Items.Add("앱 종료…", null, delegate { ConfirmExit(); });
        tray = new NotifyIcon { Icon = Icon, Text = DesktopApp.Title, ContextMenuStrip = trayMenu, Visible = true };
        tray.DoubleClick += delegate { RestoreWindow(); };
        Shown += delegate { Log("앱 시작"); StartConnection(); };
    }

    private void Log(string text)
    {
        lock (logLock)
        {
            try { File.AppendAllText(sessionLog, DateTime.Now.ToString("O") + " " + text + Environment.NewLine, Encoding.UTF8); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private void StartConnection()
    {
        if (exiting || !loading.IsCompleted || downloads.Enabled) return;
        retry.Enabled = false;
        loading = Connect();
    }

    private async Task Connect()
    {
        try
        {
            await Task.Run(delegate {
                backend.EnsureReady(delegate(string status) {
                    Log(status);
                    BeginInvoke((Action)delegate { message.Text = status; });
                }, cancel.Token);
            });
            cancel.Token.ThrowIfCancellationRequested();
            message.Text = "번역 화면을 여는 중입니다…";
            var environment = await CoreWebView2Environment.CreateAsync(null, profile);
            cancel.Token.ThrowIfCancellationRequested();
            browser = new WebView2 { Dock = DockStyle.Fill, Visible = true };
            Controls.Add(browser);
            browser.BringToFront();
            MainMenuStrip.BringToFront();
            await browser.EnsureCoreWebView2Async(environment);
            cancel.Token.ThrowIfCancellationRequested();
            var core = browser.CoreWebView2;
            core.NavigationStarting += delegate(object sender, CoreWebView2NavigationStartingEventArgs e) {
                Uri target;
                if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out target)) { e.Cancel = true; return; }
                if (IsServer(target) || target.AbsoluteUri == "about:blank") return;
                e.Cancel = true;
                if (e.IsUserInitiated) OpenLink(target);
            };
            core.NewWindowRequested += delegate(object sender, CoreWebView2NewWindowRequestedEventArgs e) {
                e.Handled = true;
                Uri target;
                if (e.IsUserInitiated && Uri.TryCreate(e.Uri, UriKind.Absolute, out target))
                    OpenLink(target);
            };
            core.NavigationCompleted += delegate(object sender, CoreWebView2NavigationCompletedEventArgs e) {
                Log(e.IsSuccess ? "WebUI 페이지 로드 완료" : "페이지 로드 실패: " + e.WebErrorStatus);
                if (!e.IsSuccess && !exiting && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                    ShowFailure("번역 화면을 열 수 없습니다. 앱 메뉴의 ‘다시 연결’을 눌러 주세요.");
            };
            core.DownloadStarting += delegate(object sender, CoreWebView2DownloadStartingEventArgs e) {
                var operation = e.DownloadOperation;
                Log("다운로드 시작");
                operation.StateChanged += delegate {
                    if (operation.State == CoreWebView2DownloadState.Completed) Log("다운로드 완료 (" + operation.BytesReceived + " bytes)");
                    if (operation.State == CoreWebView2DownloadState.Interrupted) Log("다운로드 중단: " + operation.InterruptReason);
                };
                // Keep WebView2's native download UI, Downloads folder and file name collision handling.
            };
            core.ProcessFailed += delegate(object sender, CoreWebView2ProcessFailedEventArgs e) {
                Log("WebView2 프로세스 오류: " + e.ProcessFailedKind);
                if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited
                    || e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited)
                    ShowFailure("번역 화면이 종료되었습니다. 앱 메뉴의 ‘다시 연결’을 눌러 주세요.");
            };
            message.Visible = false;
            downloads.Enabled = true;
            core.Navigate(Backend.Url);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log(ex.ToString());
            ShowFailure(ex is WebView2RuntimeNotFoundException
                ? "Microsoft Edge WebView2 Runtime이 필요합니다. 설치한 뒤 앱 메뉴에서 다시 연결해 주세요."
                : ex.Message);
        }
    }

    private void ShowFailure(string reason)
    {
        if (exiting || closed) return;
        if (browser != null)
        {
            var failed = browser;
            browser = null;
            failed.Hide();
            BeginInvoke((Action)delegate { failed.Dispose(); });
        }
        message.Text = reason + "\r\n\r\n로그 폴더   " + logs;
        message.Visible = true;
        downloads.Enabled = false;
        retry.Enabled = true;
    }

    private static bool IsServer(Uri uri)
    {
        return uri.Scheme == Uri.UriSchemeHttp && uri.Port == 7860
            && (uri.Host == "localhost" || uri.Host == "127.0.0.1" || uri.Host == "[::1]");
    }

    private void OpenLink(Uri target)
    {
        if (target.Scheme != Uri.UriSchemeHttp && target.Scheme != Uri.UriSchemeHttps) return;
        try { Process.Start(new ProcessStartInfo(target.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) { Log(ex.Message); }
    }

    internal void RestoreWindow()
    {
        if (closed) return;
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        DesktopApp.SetForegroundWindow(Handle);
        Log("창 표시");
    }

    private void HideToTray()
    {
        Hide();
        Log("창 숨김 (번역 세션 유지)");
        if (!explainedHide)
        {
            explainedHide = true;
            tray.ShowBalloonTip(4500, DesktopApp.Title, "창을 숨겼습니다. 바탕화면 아이콘으로 다시 열거나 알림 영역에서 앱을 종료할 수 있습니다.", ToolTipIcon.Info);
        }
    }

    private async void ConfirmExit()
    {
        if (exiting) return;
        RestoreWindow();
        string prompt = (backend.OwnsServer || !loading.IsCompleted)
            ? "번역과 다운로드가 모두 끝났나요? 앱을 종료하면 이 앱이 시작한 서버와 진행 중인 작업도 종료됩니다."
            : "번역과 다운로드가 모두 끝났나요? 앱 창의 세션을 닫습니다. 별도로 실행한 서버는 계속 실행됩니다.";
        if (MessageBox.Show(this, prompt, "PDFMathTranslate Desktop 종료", MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        exiting = true;
        cancel.Cancel();
        try
        {
            await loading;
            backend.StopOwned();
            Log("명시적 앱 종료");
            closed = true;
            Close();
        }
        catch (Exception ex)
        {
            exiting = false;
            Log(ex.ToString());
            MessageBox.Show(this, ex.Message, DesktopApp.Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!closed && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            HideToTray();
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            closed = true;
            if (tray != null) { tray.Visible = false; tray.ContextMenuStrip.Dispose(); tray.Dispose(); }
            if (backend != null) backend.Dispose();
        }
        base.Dispose(disposing);
    }
}
