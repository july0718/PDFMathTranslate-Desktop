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
    internal static void Main(string[] args)
    {
        SetProcessDPIAware();
        string verifyHandshake = null;
        if (args != null)
        {
            for (int i = 0; i < args.Length - 1; i++)
                if (string.Equals(args[i], "--verify-update", StringComparison.OrdinalIgnoreCase))
                    verifyHandshake = args[i + 1];
        }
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
                using (var form = new DesktopWindow(AppDomain.CurrentDomain.BaseDirectory, verifyHandshake))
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
    private Backend backend;
    private readonly EngineManager engineManager;
    private readonly AppUpdateManager appUpdateManager;
    private readonly string rootDir, profile, logs, sessionLog, verifyHandshakeFile;
    private readonly object logLock = new object();
    private readonly CancellationTokenSource cancel = new CancellationTokenSource();
    private readonly NotifyIcon tray;
    private readonly ToolStripMenuItem downloads, retry;
    private readonly Label message;
    private WebView2 browser;
    private Task loading = Task.FromResult(0);
    private UpdateCheckResult lastEngineCheck;
    private AppUpdateRelease lastAppRelease;
    private int activeDownloads;
    private bool exiting, closed, explainedHide, handshakeWritten;

    internal DesktopWindow(string root, string verifyHandshakeFile)
    {
        rootDir = root;
        this.verifyHandshakeFile = verifyHandshakeFile;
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
        engineManager = new EngineManager(root);
        appUpdateManager = new AppUpdateManager(root, engineManager.DesktopAppVersion, engineManager.DesktopRepo);
        backend = new Backend(engineManager.GetActiveExePath(), logs);
        message = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
            Padding = new Padding(24), Text = "번역 서버를 확인하고 있습니다…" };
        var menu = new MenuStrip();
        var fileMenu = new ToolStripMenuItem("파일(&F)");
        retry = new ToolStripMenuItem("다시 연결", null, delegate { StartConnection(); });
        downloads = new ToolStripMenuItem("다운로드 목록", null, delegate {
            if (browser != null && browser.CoreWebView2 != null)
                browser.CoreWebView2.OpenDefaultDownloadDialog();
        }) { Enabled = false };
        fileMenu.DropDownItems.Add(retry);
        fileMenu.DropDownItems.Add(downloads);
        fileMenu.DropDownItems.Add("로그 폴더 열기", null, delegate { Process.Start("explorer.exe", "\"" + logs + "\""); });
        fileMenu.DropDownItems.Add("설치 및 유지보수 관리자…", null, delegate { OpenMaintenanceDialog("overview"); });
        fileMenu.DropDownItems.Add(new ToolStripSeparator());
        fileMenu.DropDownItems.Add("창 숨기기", null, delegate { HideToTray(); });
        fileMenu.DropDownItems.Add(new ToolStripMenuItem("앱 종료…", null, delegate { ConfirmExit(); },
            Keys.Control | Keys.Shift | Keys.Q));

        var engineMenu = new ToolStripMenuItem("번역 엔진(&E)");
        engineMenu.DropDownItems.Add("버전 정보 및 관리…", null, delegate { OpenEngineDialog(); });
        engineMenu.DropDownItems.Add("업데이트 확인", null, delegate { CheckUpdatesManually(); });
        engineMenu.DropDownItems.Add(new ToolStripSeparator());
        engineMenu.DropDownItems.Add("안정 버전 설치 / 최신 버전 관리…", null, delegate { OpenEngineDialog(); });
        engineMenu.DropDownItems.Add("이전 버전으로 복구…", null, delegate { OpenEngineDialog(); });

        var helpMenu = new ToolStripMenuItem("도움말(&H)");
        helpMenu.DropDownItems.Add("데스크톱 앱 업데이트 확인", null, delegate { CheckDesktopAppUpdateManually(); });
        helpMenu.DropDownItems.Add("프로그램 복구…", null, delegate { OpenMaintenanceDialog("repair"); });
        helpMenu.DropDownItems.Add("설치 상태 진단…", null, delegate { OpenMaintenanceDialog("diagnostics"); });
        helpMenu.DropDownItems.Add("저장공간 관리…", null, delegate { OpenMaintenanceDialog("storage"); });
        helpMenu.DropDownItems.Add(new ToolStripSeparator());
        helpMenu.DropDownItems.Add("GitHub 저장소 열기", null, delegate {
            OpenLink(new Uri("https://github.com/" + engineManager.DesktopRepo));
        });
        helpMenu.DropDownItems.Add("Release Notes 열기", null, delegate {
            OpenLink(new Uri("https://github.com/" + engineManager.DesktopRepo + "/releases"));
        });
        helpMenu.DropDownItems.Add(new ToolStripSeparator());
        helpMenu.DropDownItems.Add("프로그램 정보", null, delegate { ShowAboutDialog(); });

        menu.Items.Add(fileMenu);
        menu.Items.Add(engineMenu);
        menu.Items.Add(helpMenu);
        Controls.Add(message);
        Controls.Add(menu);
        MainMenuStrip = menu;
        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("앱 열기", null, delegate { RestoreWindow(); });
        trayMenu.Items.Add("번역 엔진 관리…", null, delegate { RestoreWindow(); OpenEngineDialog(); });
        trayMenu.Items.Add("앱 종료…", null, delegate { ConfirmExit(); });
        tray = new NotifyIcon { Icon = Icon, Text = DesktopApp.Title, ContextMenuStrip = trayMenu, Visible = true };
        tray.DoubleClick += delegate { RestoreWindow(); };
        Shown += delegate {
            Log("앱 시작 (v" + engineManager.DesktopAppVersion + ", 엔진: " + engineManager.GetInstalledEngine().Tag + ")");
            string recovered = appUpdateManager.RecoverInterruptedUpdateIfNeeded();
            if (!string.IsNullOrEmpty(recovered))
            {
                Log("업데이트 복구 알림: " + recovered);
                tray.ShowBalloonTip(5000, DesktopApp.Title, recovered, ToolTipIcon.Warning);
            }
            StartConnection();
            CheckUpdatesInBackground();
        };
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
                if (e.IsSuccess)
                    WriteUpdateHandshake("OK|" + engineManager.DesktopAppVersion);
                else if (!exiting && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                {
                    WriteUpdateHandshake("FAIL|WebUI navigation failed: " + e.WebErrorStatus);
                    ShowFailure("번역 화면을 열 수 없습니다. 앱 메뉴의 ‘다시 연결’을 눌러 주세요.");
                }
            };
            core.DownloadStarting += delegate(object sender, CoreWebView2DownloadStartingEventArgs e) {
                var operation = e.DownloadOperation;
                Interlocked.Increment(ref activeDownloads);
                Log("다운로드 시작");
                operation.StateChanged += delegate {
                    if (operation.State == CoreWebView2DownloadState.Completed) { Interlocked.Decrement(ref activeDownloads); Log("다운로드 완료 (" + operation.BytesReceived + " bytes)"); }
                    if (operation.State == CoreWebView2DownloadState.Interrupted) { Interlocked.Decrement(ref activeDownloads); Log("다운로드 중단: " + operation.InterruptReason); }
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
            WriteUpdateHandshake("FAIL|" + ex.Message);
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

    private void WriteUpdateHandshake(string content)
    {
        if (handshakeWritten || string.IsNullOrWhiteSpace(verifyHandshakeFile)) return;
        handshakeWritten = true;
        try { File.WriteAllText(verifyHandshakeFile, content, Encoding.UTF8); }
        catch (Exception ex) { Log("업데이트 핸드셰이크 기록 실패: " + ex.Message); }
    }

    private async void CheckUpdatesInBackground()
    {
        try
        {
            var result = await Task.Run(() => engineManager.CheckEngineUpdates(false));
            lastEngineCheck = result;
            if (result != null && result.HasNewerVersion && result.Latest != null && !exiting && !closed)
            {
                Log("새 정식 엔진 버전 감지: " + result.Latest.Tag + " (" + result.Latest.CompatibilityLabel + ")");
                tray.ShowBalloonTip(5000, DesktopApp.Title,
                    "새 번역 엔진(" + result.Latest.Tag + ")이 공개되었습니다. ‘번역 엔진 → 버전 정보 및 관리’에서 확인할 수 있습니다.",
                    ToolTipIcon.Info);
            }
        }
        catch (Exception ex) { Log("백그라운드 엔진 업데이트 확인 실패: " + ex.Message); }

        try
        {
            var appRel = await Task.Run(() => appUpdateManager.CheckForUpdates(false));
            lastAppRelease = appRel;
            if (appRel != null && appRel.HasUpdate && !string.IsNullOrEmpty(appRel.LatestVersion) && !exiting && !closed)
            {
                Log("새 데스크톱 앱 버전 감지: " + appRel.LatestVersion);
                tray.ShowBalloonTip(5000, DesktopApp.Title,
                    "새 데스크톱 앱(" + appRel.LatestVersion + ")이 공개되었습니다. ‘도움말 → 데스크톱 앱 업데이트 확인’에서 업데이트할 수 있습니다.",
                    ToolTipIcon.Info);
            }
        }
        catch (Exception ex) { Log("백그라운드 앱 업데이트 확인 실패: " + ex.Message); }
    }

    private async void CheckUpdatesManually()
    {
        try
        {
            lastEngineCheck = await Task.Run(() => engineManager.CheckEngineUpdates(true));
            OpenEngineDialog();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "업데이트 확인 중 오류가 발생했습니다: " + ex.Message, DesktopApp.Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void CheckDesktopAppUpdateManually()
    {
        using (var dlg = new AppUpdateDialog(appUpdateManager, rootDir, lastAppRelease, CanModifyEngine, ExitForAppUpdate, Log))
        {
            dlg.ShowDialog(this);
        }
    }

    private async void ExitForAppUpdate()
    {
        if (exiting) return;
        exiting = true;
        cancel.Cancel();
        try { await loading; } catch { }
        try { backend.StopOwned(); } catch { }
        Log("데스크톱 앱 자체 업데이트를 위해 정상 종료합니다.");
        closed = true;
        Close();
    }

    private void ShowAboutDialog()
    {
        var inst = engineManager.GetInstalledEngine();
        string info = DesktopApp.Title + " v" + engineManager.DesktopAppVersion + "\n" +
            "비공식 PDFMathTranslate-next / BabelDOC Windows 데스크톱 클라이언트\n\n" +
            "설치된 번역 엔진: " + inst.Tag + " (BabelDOC " + inst.BabelDocVersion + ")\n" +
            "권장 안정 버전: " + engineManager.StableEngine.Tag + " (BabelDOC " + engineManager.StableEngine.BabelDocVersion + ")\n" +
            "라이선스: AGPL-3.0\n" +
            "저장소: https://github.com/" + engineManager.DesktopRepo;
        MessageBox.Show(this, info, "프로그램 정보", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private bool CanModifyEngine()
    {
        using (var probeLock = UpdateLock.TryAcquire(rootDir, 0))
        {
            if (probeLock == null)
            {
                MessageBox.Show(this, "다른 앱 또는 번역 엔진 업데이트 작업이 진행 중입니다. 완료 후 다시 시도해 주세요.", DesktopApp.Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }
        if (Volatile.Read(ref activeDownloads) > 0)
        {
            MessageBox.Show(this, "진행 중인 PDF 다운로드가 있습니다. 완료된 뒤 업데이트를 진행해 주세요.", DesktopApp.Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        if (!loading.IsCompleted)
        {
            MessageBox.Show(this, "번역 서버 연결이 진행 중입니다. 잠시 후 다시 시도해 주세요.", DesktopApp.Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        if (downloads.Enabled && !backend.OwnsServer)
        {
            MessageBox.Show(this, "별도로 실행된 외부 pdf2zh 서버에 연결되어 있습니다. 외부 서버를 먼저 종료한 뒤 업데이트해 주세요.", DesktopApp.Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        if (backend.OwnsServer && backend.IsTranslationBusy())
        {
            MessageBox.Show(this, "현재 PDF 번역 작업이 진행 중입니다. 번역이 끝난 뒤 업데이트해 주세요.", DesktopApp.Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        return true;
    }

    private void StopBackendForUpdate()
    {
        backend.StopOwned();
        backend.Dispose();
    }

    private void RestartBackendAfterUpdate()
    {
        backend = new Backend(engineManager.GetActiveExePath(), logs);
        using (var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3)))
            backend.EnsureReady(status => Log(status), timeout.Token);
        BeginInvoke((Action)delegate {
            if (browser != null && browser.CoreWebView2 != null) browser.CoreWebView2.Navigate(Backend.Url);
            else StartConnection();
        });
    }

    private void OpenMaintenanceDialog(string tab)
    {
        using (var dlg = new MaintenanceDialog(rootDir, tab, null, null))
        {
            dlg.ShowDialog(this);
        }
    }

    private void OpenEngineDialog()
    {
        using (var dlg = new EngineDialog(engineManager, lastEngineCheck, CanModifyEngine, StopBackendForUpdate, RestartBackendAfterUpdate, Log))
        {
            dlg.ShowDialog(this);
        }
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
