using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class EngineDialog : Form
{
    private readonly EngineManager manager;
    private readonly Func<bool> canModifyEngine;
    private readonly Action stopBackend;
    private readonly Action restartBackend;
    private readonly Action<string> log;

    private readonly Label lblAppVer, lblInstalled, lblStable, lblLatest, lblBabel, lblChecked, lblCompat, lblSize, lblStatus;
    private readonly ComboBox cboReleases;
    private readonly ProgressBar progressBar;
    private readonly Button btnCheck, btnInstallStable, btnInstallLatest, btnInstallSelected, btnRollback, btnCleanup, btnReleaseNotes, btnClose;

    private UpdateCheckResult lastCheck;
    private CancellationTokenSource operationCancel;
    private bool busy;

    internal EngineDialog(
        EngineManager manager,
        UpdateCheckResult initialCheck,
        Func<bool> canModifyEngine,
        Action stopBackend,
        Action restartBackend,
        Action<string> log)
    {
        this.manager = manager;
        this.lastCheck = initialCheck;
        this.canModifyEngine = canModifyEngine;
        this.stopBackend = stopBackend;
        this.restartBackend = restartBackend;
        this.log = log;

        Text = "번역 엔진 버전 관리 — " + DesktopApp.Title;
        Font = new Font("Segoe UI", 9.5f);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(640, 490);

        var grid = new TableLayoutPanel
        {
            Location = new Point(16, 14),
            Size = new Size(608, 224),
            ColumnCount = 2,
            RowCount = 8,
            CellBorderStyle = TableLayoutPanelCellBorderStyle.Single
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 165));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        lblAppVer = AddRow(grid, 0, "데스크톱 앱 버전");
        lblInstalled = AddRow(grid, 1, "현재 설치된 엔진");
        lblStable = AddRow(grid, 2, "권장 안정 버전");
        lblLatest = AddRow(grid, 3, "최신 정식 버전");
        lblBabel = AddRow(grid, 4, "BabelDOC 버전");
        lblChecked = AddRow(grid, 5, "마지막 확인 시각");
        lblCompat = AddRow(grid, 6, "호환성 상태");
        lblSize = AddRow(grid, 7, "다운로드 크기");
        Controls.Add(grid);

        var lblSelect = new Label
        {
            Text = "설치 가능 버전 선택 (공식 GitHub 정식 릴리스):",
            Location = new Point(16, 250),
            AutoSize = true
        };
        Controls.Add(lblSelect);

        cboReleases = new ComboBox
        {
            Location = new Point(16, 274),
            Size = new Size(456, 26),
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        cboReleases.SelectedIndexChanged += delegate { UpdateSelectedReleaseMetadata(); };
        Controls.Add(cboReleases);

        btnInstallSelected = new Button
        {
            Text = "선택 버전 설치",
            Location = new Point(482, 272),
            Size = new Size(142, 28)
        };
        btnInstallSelected.Click += delegate {
            var rel = cboReleases.SelectedItem as EngineReleaseInfo;
            if (rel != null) RunInstallAsync(rel);
        };
        Controls.Add(btnInstallSelected);

        btnCheck = new Button { Text = "업데이트 확인", Location = new Point(16, 314), Size = new Size(116, 30) };
        btnCheck.Click += delegate { RunCheckAsync(true); };
        Controls.Add(btnCheck);

        btnInstallStable = new Button { Text = "안정 버전 설치", Location = new Point(140, 314), Size = new Size(116, 30) };
        btnInstallStable.Click += delegate { RunInstallAsync(manager.StableEngine); };
        Controls.Add(btnInstallStable);

        btnInstallLatest = new Button { Text = "최신 버전 설치", Location = new Point(264, 314), Size = new Size(116, 30) };
        btnInstallLatest.Click += delegate {
            if (lastCheck != null && lastCheck.Latest != null) RunInstallAsync(lastCheck.Latest);
            else MessageBox.Show(this, "먼저 ‘업데이트 확인’을 실행해 주세요.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        };
        Controls.Add(btnInstallLatest);

        btnRollback = new Button { Text = "이전 버전 복구", Location = new Point(388, 314), Size = new Size(116, 30) };
        btnRollback.Click += delegate { RunRollbackAsync(); };
        Controls.Add(btnRollback);

        btnReleaseNotes = new Button { Text = "Release Notes", Location = new Point(512, 314), Size = new Size(112, 30) };
        btnReleaseNotes.Click += delegate { OpenSelectedReleaseNotes(); };
        Controls.Add(btnReleaseNotes);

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
            Location = new Point(16, 388),
            Size = new Size(608, 44),
            Text = "안정 버전 사용이 기본 권장 설정입니다. 업데이트는 사용자 승인 후에만 진행됩니다."
        };
        Controls.Add(lblStatus);

        btnCleanup = new Button { Text = "오래된 엔진 정리", Location = new Point(16, 444), Size = new Size(140, 30) };
        btnCleanup.Click += delegate {
            int removed = manager.CleanupOldVersions();
            MessageBox.Show(this, removed > 0
                ? "현재 및 이전 정상 버전을 제외한 " + removed + "개의 오래된 엔진 버전을 정리했습니다."
                : "정리할 오래된 엔진 버전이 없습니다.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        };
        Controls.Add(btnCleanup);

        btnClose = new Button { Text = "닫기", Location = new Point(524, 444), Size = new Size(100, 30) };
        btnClose.Click += delegate { Close(); };
        Controls.Add(btnClose);

        RefreshSummary();
        if (lastCheck == null) Shown += delegate { RunCheckAsync(false); };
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

    private void RefreshSummary()
    {
        var installed = manager.GetInstalledEngine();
        lblAppVer.Text = "v" + manager.DesktopAppVersion.TrimStart('v', 'V');
        lblInstalled.Text = installed.Tag + (string.IsNullOrEmpty(installed.PreviousTag) ? "" : " (이전 복구 가능: " + installed.PreviousTag + ")");
        lblStable.Text = manager.StableEngine.Tag + " / BabelDOC " + manager.StableEngine.BabelDocVersion + " [검증 완료]";
        lblBabel.Text = installed.BabelDocVersion;

        cboReleases.Items.Clear();
        if (lastCheck != null)
        {
            lblLatest.Text = lastCheck.Latest != null
                ? lastCheck.Latest.Tag + " (" + lastCheck.Latest.CompatibilityLabel + ")"
                : "조회 실패";
            DateTime dt;
            lblChecked.Text = DateTime.TryParse(lastCheck.CheckedAt, out dt)
                ? dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") + (lastCheck.FromCache ? " (캐시)" : "")
                : "-";
            if (lastCheck.AvailableReleases != null)
            {
                foreach (var r in lastCheck.AvailableReleases) cboReleases.Items.Add(r);
            }
            if (cboReleases.Items.Count > 0) cboReleases.SelectedIndex = 0;
            if (!string.IsNullOrEmpty(lastCheck.ErrorMessage))
                lblStatus.Text = lastCheck.ErrorMessage;
        }
        else
        {
            lblLatest.Text = "확인 필요";
            lblChecked.Text = "-";
            cboReleases.Items.Add(manager.StableEngine);
            cboReleases.SelectedIndex = 0;
        }

        UpdateSelectedReleaseMetadata();
        btnRollback.Enabled = !busy && !string.IsNullOrEmpty(installed.PreviousTag);
    }

    private void UpdateSelectedReleaseMetadata()
    {
        var sel = cboReleases.SelectedItem as EngineReleaseInfo;
        if (sel != null)
        {
            lblCompat.Text = sel.CompatibilityLabel;
            lblSize.Text = sel.DisplaySize;
            if (!string.IsNullOrEmpty(sel.BabelDocVersion))
                lblBabel.Text = manager.GetInstalledEngine().BabelDocVersion + " (선택: " + sel.BabelDocVersion + ")";
        }
        else
        {
            lblCompat.Text = "-";
            lblSize.Text = "-";
        }
    }

    private void SetBusy(bool value)
    {
        busy = value;
        btnCheck.Enabled = !value;
        btnInstallStable.Enabled = !value;
        btnInstallLatest.Enabled = !value;
        btnInstallSelected.Enabled = !value;
        btnCleanup.Enabled = !value;
        cboReleases.Enabled = !value;
        btnRollback.Enabled = !value && !string.IsNullOrEmpty(manager.GetInstalledEngine().PreviousTag);
        btnClose.Text = value ? "취소" : "닫기";
    }

    private async void RunCheckAsync(bool force)
    {
        if (busy) return;
        SetBusy(true);
        lblStatus.Text = "공식 GitHub Releases에서 최신 번역 엔진을 확인하고 있습니다...";
        progressBar.Style = ProgressBarStyle.Marquee;
        try
        {
            lastCheck = await Task.Run(() => manager.CheckEngineUpdates(force));
            progressBar.Style = ProgressBarStyle.Blocks;
            progressBar.Value = 0;
            RefreshSummary();
            if (string.IsNullOrEmpty(lastCheck.ErrorMessage))
            {
                lblStatus.Text = lastCheck.HasNewerVersion && lastCheck.Latest != null
                    ? "새 정식 엔진(" + lastCheck.Latest.Tag + ")이 있습니다. 호환성 상태를 확인한 뒤 필요 시 설치하세요."
                    : "현재 최신 정식 엔진을 사용 중이거나 확인을 완료했습니다.";
            }
        }
        catch (Exception ex)
        {
            progressBar.Style = ProgressBarStyle.Blocks;
            lblStatus.Text = "업데이트 확인 오류: " + ex.Message;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void RunInstallAsync(EngineReleaseInfo target)
    {
        if (busy || target == null) return;
        if (canModifyEngine != null && !canModifyEngine()) return;

        string warning = target.Compatibility == CompatibilityStatus.Compatible
            ? "호환성이 검증된 권장 안정 버전입니다."
            : "주의: 이 버전은 호환성 " + target.CompatibilityLabel + " 상태입니다.\n설치 전 격리 환경에서 자동 실행 검증을 수행하며, 실패 시 기존 엔진을 유지합니다.";
        string confirmMsg =
            "번역 엔진을 " + target.Tag + " (BabelDOC " + target.BabelDocVersion + ", " + target.DisplaySize + ")로 설치/업데이트하시겠습니까?\n\n" +
            warning + "\n\n기존 사용자 설정 및 이전 정상 엔진은 보존됩니다.";
        if (MessageBox.Show(this, confirmMsg, "번역 엔진 설치 확인", MessageBoxButtons.YesNo,
            target.Compatibility == CompatibilityStatus.Compatible ? MessageBoxIcon.Question : MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

        SetBusy(true);
        progressBar.Style = ProgressBarStyle.Blocks;
        progressBar.Value = 0;
        operationCancel = new CancellationTokenSource();
        try
        {
            await Task.Run(() => manager.InstallOrUpdateEngine(
                target,
                stopBackend,
                restartBackend,
                msg => BeginInvoke((Action)(() => { lblStatus.Text = msg; if (log != null) log(msg); })),
                pct => BeginInvoke((Action)(() => { progressBar.Value = Math.Max(0, Math.Min(100, pct)); })),
                operationCancel.Token));
            RefreshSummary();
            MessageBox.Show(this, "번역 엔진 " + target.Tag + " 설치 및 활성화가 완료되었습니다.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (OperationCanceledException)
        {
            lblStatus.Text = "엔진 설치가 취소되었습니다. 기존 엔진이 그대로 유지됩니다.";
        }
        catch (Exception ex)
        {
            lblStatus.Text = "설치 실패 (기존 엔진 유지됨): " + ex.Message;
            MessageBox.Show(this, ex.Message, "번역 엔진 업데이트 실패", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            if (operationCancel != null) { operationCancel.Dispose(); operationCancel = null; }
            progressBar.Value = 0;
            SetBusy(false);
            RefreshSummary();
        }
    }

    private async void RunRollbackAsync()
    {
        if (busy) return;
        if (canModifyEngine != null && !canModifyEngine()) return;
        var installed = manager.GetInstalledEngine();
        if (string.IsNullOrEmpty(installed.PreviousTag)) return;

        if (MessageBox.Show(this, "이전 정상 작동 엔진(" + installed.PreviousTag + ")으로 복구하시겠습니까?",
            "이전 버전 복구", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;

        SetBusy(true);
        progressBar.Style = ProgressBarStyle.Marquee;
        try
        {
            await Task.Run(() => manager.RollbackToPrevious(
                stopBackend,
                restartBackend,
                msg => BeginInvoke((Action)(() => { lblStatus.Text = msg; if (log != null) log(msg); }))));
            progressBar.Style = ProgressBarStyle.Blocks;
            RefreshSummary();
            MessageBox.Show(this, "이전 버전(" + installed.PreviousTag + ")으로 복구되었습니다.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            progressBar.Style = ProgressBarStyle.Blocks;
            lblStatus.Text = "복구 실패: " + ex.Message;
            MessageBox.Show(this, ex.Message, "복구 오류", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void OpenSelectedReleaseNotes()
    {
        var sel = cboReleases.SelectedItem as EngineReleaseInfo;
        string url = (sel != null && !string.IsNullOrEmpty(sel.HtmlUrl))
            ? sel.HtmlUrl
            : "https://github.com/" + manager.EngineRepo + "/releases";
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (busy && operationCancel != null)
        {
            e.Cancel = true;
            operationCancel.Cancel();
            lblStatus.Text = "작업을 취소하고 있습니다...";
            return;
        }
        base.OnFormClosing(e);
    }
}
