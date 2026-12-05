using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class AppUpdateDialog : Form
{
    private readonly AppUpdateManager manager;
    private readonly string rootDir;
    private readonly Func<bool> canStartUpdate;
    private readonly Action exitForUpdate;
    private readonly Action<string> log;

    private readonly Label lblInstalled, lblLatest, lblPublished, lblSize, lblIntegrity, lblStatus;
    private readonly TextBox txtNotes;
    private readonly ProgressBar progressBar;
    private readonly Button btnCheck, btnUpdate, btnCancelDownload, btnRollback, btnReleaseNotes, btnLog, btnClose;

    private AppUpdateRelease lastRelease;
    private CancellationTokenSource downloadCancel;
    private bool downloading, handingOff;

    internal AppUpdateDialog(
        AppUpdateManager manager,
        string rootDir,
        AppUpdateRelease initialRelease,
        Func<bool> canStartUpdate,
        Action exitForUpdate,
        Action<string> log)
    {
        this.manager = manager;
        this.rootDir = rootDir;
        this.lastRelease = initialRelease;
        this.canStartUpdate = canStartUpdate;
        this.exitForUpdate = exitForUpdate;
        this.log = log;

        Text = "데스크톱 앱 업데이트 — " + DesktopApp.Title;
        Font = new Font("Segoe UI", 9.5f);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(640, 520);

        var grid = new TableLayoutPanel
        {
            Location = new Point(16, 14),
            Size = new Size(608, 140),
            ColumnCount = 2,
            RowCount = 5,
            CellBorderStyle = TableLayoutPanelCellBorderStyle.Single
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 165));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        lblInstalled = AddRow(grid, 0, "현재 설치 버전");
        lblLatest = AddRow(grid, 1, "최신 공개 버전");
        lblPublished = AddRow(grid, 2, "신규 버전 게시일");
        lblSize = AddRow(grid, 3, "다운로드 크기");
        lblIntegrity = AddRow(grid, 4, "무결성 검증 상태");
        Controls.Add(grid);

        Controls.Add(new Label
        {
            Text = "Release Notes (SHA-256 검증은 파일 무결성을 확인하며 Authenticode 코드 서명을 대신하지 않습니다):",
            Location = new Point(16, 164),
            AutoSize = true
        });

        txtNotes = new TextBox
        {
            Location = new Point(16, 186),
            Size = new Size(608, 162),
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = SystemColors.Window
        };
        Controls.Add(txtNotes);

        progressBar = new ProgressBar
        {
            Location = new Point(16, 360),
            Size = new Size(608, 20),
            Minimum = 0,
            Maximum = 100
        };
        Controls.Add(progressBar);

        lblStatus = new Label
        {
            Location = new Point(16, 386),
            Size = new Size(608, 42),
            Text = "업데이트는 사용자 승인 후에만 진행되며, 기존 번역 엔진·설정·결과물은 그대로 보존됩니다."
        };
        Controls.Add(lblStatus);

        btnCheck = new Button { Text = "업데이트 확인", Location = new Point(16, 434), Size = new Size(112, 30) };
        btnCheck.Click += delegate { RunCheckAsync(true); };
        Controls.Add(btnCheck);

        btnUpdate = new Button { Text = "다운로드 및 업데이트", Location = new Point(136, 434), Size = new Size(150, 30), Enabled = false };
        btnUpdate.Click += delegate { RunDownloadAndUpdateAsync(); };
        Controls.Add(btnUpdate);

        btnCancelDownload = new Button { Text = "다운로드 취소", Location = new Point(294, 434), Size = new Size(108, 30), Enabled = false };
        btnCancelDownload.Click += delegate { if (downloadCancel != null) downloadCancel.Cancel(); };
        Controls.Add(btnCancelDownload);

        btnRollback = new Button { Text = "이전 버전 복구", Location = new Point(410, 434), Size = new Size(110, 30) };
        btnRollback.Click += delegate { RunManualRollback(); };
        Controls.Add(btnRollback);

        btnClose = new Button { Text = "나중에", Location = new Point(528, 434), Size = new Size(96, 30) };
        btnClose.Click += delegate { Close(); };
        Controls.Add(btnClose);

        btnReleaseNotes = new Button { Text = "GitHub Release Notes 열기", Location = new Point(16, 474), Size = new Size(190, 28) };
        btnReleaseNotes.Click += delegate { OpenReleasePage(); };
        Controls.Add(btnReleaseNotes);

        btnLog = new Button { Text = "업데이트 로그 열기", Location = new Point(214, 474), Size = new Size(150, 28) };
        btnLog.Click += delegate { OpenUpdateLog(); };
        Controls.Add(btnLog);

        RefreshView();
        if (lastRelease == null) Shown += delegate { RunCheckAsync(false); };
    }

    private static Label AddRow(TableLayoutPanel grid, int row, string caption)
    {
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
        var k = new Label { Text = caption, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(6, 0, 0, 0), Font = new Font("Segoe UI", 9f, FontStyle.Bold) };
        var v = new Label { Text = "-", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(6, 0, 0, 0) };
        grid.Controls.Add(k, 0, row);
        grid.Controls.Add(v, 1, row);
        return v;
    }

    private void RefreshView()
    {
        string prevVer;
        string prevDir = manager.GetPreviousBackupDir(out prevVer);
        lblInstalled.Text = "v" + manager.InstalledVersion + (string.IsNullOrEmpty(prevVer) ? "" : " (복구 가능 백업: " + prevVer + ")");

        if (lastRelease != null)
        {
            lblLatest.Text = string.IsNullOrEmpty(lastRelease.LatestVersion)
                ? "확인 실패"
                : lastRelease.LatestVersion + (lastRelease.HasUpdate ? " (업데이트 가능)" : " (최신 버전)");
            DateTime dt;
            lblPublished.Text = DateTime.TryParse(lastRelease.PublishedAt, out dt)
                ? dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
                : "-";
            lblSize.Text = lastRelease.DisplaySize;
            lblIntegrity.Text = string.IsNullOrEmpty(lastRelease.Sha256)
                ? "SHA-256 미확인 (자동 업데이트 불가)"
                : "SHA-256 확인됨 (" + lastRelease.Sha256.Substring(0, 12) + "…)";
            txtNotes.Text = string.IsNullOrEmpty(lastRelease.ReleaseNotes)
                ? "(릴리스 노트 없음)"
                : lastRelease.ReleaseNotes.Replace("\r\n", "\n").Replace("\n", "\r\n");
            if (!string.IsNullOrEmpty(lastRelease.ErrorMessage))
                lblStatus.Text = lastRelease.ErrorMessage;
            else if (lastRelease.HasUpdate)
                lblStatus.Text = "새 데스크톱 앱 버전(" + lastRelease.LatestVersion + ")이 있습니다. ‘다운로드 및 업데이트’를 눌러 진행할 수 있습니다.";
            else
                lblStatus.Text = "현재 최신 데스크톱 앱을 사용 중입니다.";
        }
        else
        {
            lblLatest.Text = "확인 필요";
            lblPublished.Text = "-";
            lblSize.Text = "-";
            lblIntegrity.Text = "-";
            txtNotes.Text = "";
        }

        bool canUpdate = !downloading && !handingOff && lastRelease != null && lastRelease.HasUpdate && !string.IsNullOrEmpty(lastRelease.Sha256);
        btnUpdate.Enabled = canUpdate;
        btnCheck.Enabled = !downloading && !handingOff;
        btnCancelDownload.Enabled = downloading && !handingOff;
        btnRollback.Enabled = !downloading && !handingOff && prevDir != null;
        btnClose.Enabled = !handingOff;
    }

    private async void RunCheckAsync(bool force)
    {
        if (downloading || handingOff) return;
        btnCheck.Enabled = false;
        btnUpdate.Enabled = false;
        lblStatus.Text = "공식 GitHub Releases에서 최신 데스크톱 앱을 확인하고 있습니다...";
        progressBar.Style = ProgressBarStyle.Marquee;
        try
        {
            lastRelease = await Task.Run(() => manager.CheckForUpdates(force));
        }
        catch (Exception ex)
        {
            lblStatus.Text = "업데이트 확인 오류: " + ex.Message;
        }
        finally
        {
            progressBar.Style = ProgressBarStyle.Blocks;
            progressBar.Value = 0;
            RefreshView();
        }
    }

    private async void RunDownloadAndUpdateAsync()
    {
        if (downloading || handingOff || lastRelease == null || !lastRelease.HasUpdate) return;
        if (canStartUpdate != null && !canStartUpdate()) return;

        string prompt = "PDFMathTranslate Desktop을 " + lastRelease.InstalledVersion + " → " + lastRelease.LatestVersion +
            " (" + lastRelease.DisplaySize + ")로 업데이트하시겠습니까?\n\n" +
            "• 다운로드 및 SHA-256 무결성 검증 후 기존 앱을 자동 백업하고 재실행합니다.\n" +
            "• 기존 번역 엔진, 사용자 설정 및 번역 결과물은 그대로 보존됩니다.\n" +
            "• 실패 시 이전 버전으로 자동 복구됩니다.";
        if (MessageBox.Show(this, prompt, "데스크톱 앱 업데이트 승인", MessageBoxButtons.YesNo,
            MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

        downloading = true;
        downloadCancel = new CancellationTokenSource();
        progressBar.Style = ProgressBarStyle.Blocks;
        progressBar.Value = 0;
        RefreshView();

        try
        {
            StagedAppUpdate staged = await Task.Run(() => manager.DownloadAndStageUpdate(
                lastRelease,
                msg => BeginInvoke((Action)(() => { lblStatus.Text = msg; if (log != null) log(msg); })),
                pct => BeginInvoke((Action)(() => { progressBar.Value = Math.Max(0, Math.Min(100, pct)); })),
                downloadCancel.Token));

            // Re-check active translation/download guard right before file replacement handoff
            if (canStartUpdate != null && !canStartUpdate())
            {
                downloading = false;
                RefreshView();
                return;
            }

            handingOff = true;
            downloading = false;
            lblIntegrity.Text = "SHA-256 검증 통과";
            lblStatus.Text = "파일 교체를 위해 독립 업데이트 실행기를 시작하고 앱을 종료합니다...";
            RefreshView();

            manager.LaunchUpdaterForStagedUpdate(staged, Process.GetCurrentProcess().Id, null);
            if (exitForUpdate != null) exitForUpdate();
            Close();
        }
        catch (OperationCanceledException)
        {
            downloading = false;
            lblStatus.Text = "다운로드가 취소되었습니다. 기존 앱은 변경되지 않았습니다.";
            progressBar.Value = 0;
            RefreshView();
        }
        catch (Exception ex)
        {
            downloading = false;
            handingOff = false;
            lblStatus.Text = "업데이트 실패 (기존 앱 유지됨): " + ex.Message;
            progressBar.Value = 0;
            RefreshView();
            MessageBox.Show(this, ex.Message, "데스크톱 앱 업데이트 실패", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            if (downloadCancel != null) { downloadCancel.Dispose(); downloadCancel = null; }
        }
    }

    private void RunManualRollback()
    {
        if (downloading || handingOff) return;
        if (canStartUpdate != null && !canStartUpdate()) return;
        string prevVer;
        string prevDir = manager.GetPreviousBackupDir(out prevVer);
        if (prevDir == null) return;

        if (MessageBox.Show(this, "이전 정상 작동 데스크톱 앱(" + prevVer + ")으로 복구하시겠습니까?\n\n앱이 잠시 종료된 뒤 이전 버전으로 다시 실행됩니다.",
            "이전 앱 버전 복구", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;

        try
        {
            handingOff = true;
            RefreshView();
            manager.LaunchUpdaterForRollback(prevDir, prevVer, Process.GetCurrentProcess().Id);
            if (exitForUpdate != null) exitForUpdate();
            Close();
        }
        catch (Exception ex)
        {
            handingOff = false;
            RefreshView();
            MessageBox.Show(this, "복구 시작 실패: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void OpenReleasePage()
    {
        string url = (lastRelease != null && !string.IsNullOrEmpty(lastRelease.HtmlUrl))
            ? lastRelease.HtmlUrl
            : "https://github.com/" + manager.DesktopRepo + "/releases";
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    private void OpenUpdateLog()
    {
        string logPath = UpdateCoordinator.GetAppUpdateLogPath(rootDir);
        string dir = Path.GetDirectoryName(logPath);
        Directory.CreateDirectory(dir);
        try
        {
            if (File.Exists(logPath)) Process.Start(new ProcessStartInfo("notepad.exe", "\"" + logPath + "\"") { UseShellExecute = true });
            else Process.Start("explorer.exe", "\"" + dir + "\"");
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (handingOff)
        {
            base.OnFormClosing(e);
            return;
        }
        if (downloading && downloadCancel != null)
        {
            e.Cancel = true;
            downloadCancel.Cancel();
            lblStatus.Text = "다운로드를 취소하고 있습니다...";
            return;
        }
        base.OnFormClosing(e);
    }
}
