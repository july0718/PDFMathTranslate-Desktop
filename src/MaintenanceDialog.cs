using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

public sealed class MaintenanceDialog : Form
{
    private readonly string installRoot;
    private readonly string repairSourceDir;
    private readonly string regSubKeyOverride;
    private readonly TabControl tabs;

    // Overview
    private readonly Label lblInstallPath, lblAppVer, lblEngineVer, lblStableEngine, lblTotalSize, lblStatus;
    // Storage
    private readonly ListView lvStorage;
    // Diagnostics
    private readonly ListView lvDiag;
    private List<DiagItem> lastDiag = new List<DiagItem>();
    // Uninstall
    private readonly RadioButton rbAppOnly, rbAppAndEngine, rbCustom;
    private readonly CheckBox chkEngine, chkBackups, chkCache, chkLogs, chkWebView2, chkPdfs;
    private readonly Label lblUninstallSummary;

    public MaintenanceDialog(string installRoot, string initialTab, string repairSourceDir, string regSubKeyOverride)
    {
        this.installRoot = Path.GetFullPath(installRoot);
        this.repairSourceDir = repairSourceDir;
        this.regSubKeyOverride = regSubKeyOverride;

        Text = "PDFMathTranslate Desktop — 설치 및 유지보수 관리자";
        Font = new Font("Segoe UI", 9.5f);
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(740, 560);
        MinimumSize = new Size(680, 500);

        tabs = new TabControl { Dock = DockStyle.Fill };

        // --- TAB 1: Overview & Updates ---
        var tabOverview = new TabPage("개요 / 업데이트");
        var grid = new TableLayoutPanel { Location = new Point(16, 16), Size = new Size(680, 170), ColumnCount = 2, RowCount = 6, CellBorderStyle = TableLayoutPanelCellBorderStyle.Single };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        lblInstallPath = AddRow(grid, 0, "설치 경로");
        lblAppVer = AddRow(grid, 1, "데스크톱 앱 버전");
        lblEngineVer = AddRow(grid, 2, "설치된 번역 엔진");
        lblStableEngine = AddRow(grid, 3, "권장 안정 엔진");
        lblTotalSize = AddRow(grid, 4, "전체 저장공간");
        lblStatus = AddRow(grid, 5, "설치 상태");
        tabOverview.Controls.Add(grid);

        var btnLaunchApp = new Button { Text = "데스크톱 앱 실행", Location = new Point(16, 204), Size = new Size(150, 34) };
        btnLaunchApp.Click += delegate {
            string exe = Path.Combine(this.installRoot, "PDFMathTranslate-Desktop.exe");
            if (File.Exists(exe)) Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = this.installRoot });
            else MessageBox.Show(this, "PDFMathTranslate-Desktop.exe가 없습니다. ‘복구’ 탭에서 복구해 주세요.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        };
        tabOverview.Controls.Add(btnLaunchApp);

        var btnCheckAppUpdate = new Button { Text = "데스크톱 앱 업데이트…", Location = new Point(176, 204), Size = new Size(170, 34) };
        btnCheckAppUpdate.Click += delegate {
            var em = new EngineManager(this.installRoot);
            var am = new AppUpdateManager(this.installRoot, em.DesktopAppVersion, em.DesktopRepo);
            var rel = am.CheckForUpdates(true);
            MessageBox.Show(this,
                rel.HasUpdate
                    ? "새 데스크톱 앱(" + rel.LatestVersion + ")이 있습니다. 데스크톱 앱의 ‘도움말 → 데스크톱 앱 업데이트 확인’에서 자동 업데이트할 수 있습니다."
                    : (string.IsNullOrEmpty(rel.ErrorMessage) ? "현재 최신 데스크톱 앱(" + rel.InstalledVersion + ")입니다." : rel.ErrorMessage),
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        };
        tabOverview.Controls.Add(btnCheckAppUpdate);

        var btnOpenFolder = new Button { Text = "설치 폴더 열기", Location = new Point(356, 204), Size = new Size(130, 34) };
        btnOpenFolder.Click += delegate { if (Directory.Exists(this.installRoot)) Process.Start("explorer.exe", "\"" + this.installRoot + "\""); };
        tabOverview.Controls.Add(btnOpenFolder);

        var btnRefreshAll = new Button { Text = "새로고침", Location = new Point(496, 204), Size = new Size(100, 34) };
        btnRefreshAll.Click += delegate { RefreshAll(); };
        tabOverview.Controls.Add(btnRefreshAll);
        tabs.TabPages.Add(tabOverview);

        // --- TAB 2: Repair ---
        var tabRepair = new TabPage("복구");
        tabRepair.Controls.Add(new Label
        {
            Location = new Point(16, 16), Size = new Size(680, 48),
            Text = "누락되거나 손상된 데스크톱 앱 파일, 바로가기, Windows 설치 등록 및 중단된 업데이트 트랜잭션을 복구합니다.\n기존 사용자 설정(config.v3.toml)과 번역 결과물은 보존됩니다."
        });
        var btnRepairApp = new Button { Text = "데스크톱 앱 파일 및 바로가기/등록 복구", Location = new Point(16, 76), Size = new Size(300, 36) };
        btnRepairApp.Click += delegate {
            try
            {
                var em = new EngineManager(this.installRoot);
                string msg = RepairManager.RepairAppFromDirectoryOrBackup(
                    this.installRoot, this.repairSourceDir, em.DesktopAppVersion, this.regSubKeyOverride,
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                    Environment.GetFolderPath(Environment.SpecialFolder.Programs));
                RefreshAll();
                MessageBox.Show(this, msg, "복구 완료", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex) { MessageBox.Show(this, "복구 실패: " + ex.Message, "복구 오류", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        };
        tabRepair.Controls.Add(btnRepairApp);

        var btnRecoverTx = new Button { Text = "중단된 업데이트 트랜잭션 복구 (--recover)", Location = new Point(16, 124), Size = new Size(300, 36) };
        btnRecoverTx.Click += delegate {
            try
            {
                var em = new EngineManager(this.installRoot);
                var am = new AppUpdateManager(this.installRoot, em.DesktopAppVersion, em.DesktopRepo);
                string msg = am.RecoverInterruptedUpdateIfNeeded();
                RefreshAll();
                MessageBox.Show(this, string.IsNullOrEmpty(msg) ? "복구할 미완료 업데이트 트랜잭션이 없습니다." : msg, "트랜잭션 복구", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "오류", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        };
        tabRepair.Controls.Add(btnRecoverTx);

        var btnVerifyEngine = new Button { Text = "활성 번역 엔진 무결성 검사", Location = new Point(16, 172), Size = new Size(300, 36) };
        btnVerifyEngine.Click += delegate {
            try
            {
                var em = new EngineManager(this.installRoot);
                var eng = em.GetInstalledEngine();
                EngineManager.ValidateEngineDirectory(eng.VersionDir);
                MessageBox.Show(this, "활성 번역 엔진(" + eng.Tag + " / BabelDOC " + eng.BabelDocVersion + ") 필수 파일이 모두 정상입니다.", "엔진 검사", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex) { MessageBox.Show(this, "엔진 이상 감지: " + ex.Message + "\n\n데스크톱 앱의 ‘번역 엔진 → 버전 정보 및 관리’에서 안정 버전을 재설치해 주세요.", "엔진 오류", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        };
        tabRepair.Controls.Add(btnVerifyEngine);
        tabs.TabPages.Add(tabRepair);

        // --- TAB 3: Storage ---
        var tabStorage = new TabPage("저장공간 관리");
        lvStorage = new ListView { Location = new Point(16, 16), Size = new Size(680, 340), View = View.Details, FullRowSelect = true, GridLines = true };
        lvStorage.Columns.Add("분류", 220);
        lvStorage.Columns.Add("사용 용량", 140);
        lvStorage.Columns.Add("보호 정책", 310);
        tabStorage.Controls.Add(lvStorage);

        var btnCleanTemp = new Button { Text = "임시 파일 및 캐시 정리", Location = new Point(16, 370), Size = new Size(180, 34) };
        btnCleanTemp.Click += delegate {
            try
            {
                long freed = StorageManager.CleanupTempAndCache(this.installRoot);
                RefreshAll();
                MessageBox.Show(this, "임시 파일 및 캐시 정리 완료 (확보 용량: " + StorageBreakdown.FormatBytes(freed) + ")", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        };
        tabStorage.Controls.Add(btnCleanTemp);

        var btnCleanLogs = new Button { Text = "오래된 로그 정리 (최근 5개 유지)", Location = new Point(206, 370), Size = new Size(220, 34) };
        btnCleanLogs.Click += delegate {
            long freed = StorageManager.CleanupOldLogs(this.installRoot, 5);
            RefreshAll();
            MessageBox.Show(this, "오래된 로그 정리 완료 (확보 용량: " + StorageBreakdown.FormatBytes(freed) + ")", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        };
        tabStorage.Controls.Add(btnCleanLogs);

        var btnCleanEngines = new Button { Text = "오래된 비활성 엔진 정리", Location = new Point(436, 370), Size = new Size(190, 34) };
        btnCleanEngines.Click += delegate {
            var em = new EngineManager(this.installRoot);
            int removed = em.CleanupOldVersions();
            RefreshAll();
            MessageBox.Show(this, removed > 0 ? removed + "개의 오래된 비활성 엔진을 정리했습니다. (현재 활성 및 직전 정상 엔진은 보존됨)" : "정리할 오래된 비활성 엔진이 없습니다.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        };
        tabStorage.Controls.Add(btnCleanEngines);
        tabs.TabPages.Add(tabStorage);

        // --- TAB 4: Diagnostics ---
        var tabDiag = new TabPage("상태 진단");
        lvDiag = new ListView { Location = new Point(16, 16), Size = new Size(680, 360), View = View.Details, FullRowSelect = true, GridLines = true };
        lvDiag.Columns.Add("상태", 70);
        lvDiag.Columns.Add("진단 항목", 210);
        lvDiag.Columns.Add("세부 내용 / 해결 방법", 390);
        tabDiag.Controls.Add(lvDiag);

        var btnRunDiag = new Button { Text = "진단 다시 실행", Location = new Point(16, 388), Size = new Size(140, 34) };
        btnRunDiag.Click += delegate { RunDiagnosticsAsync(); };
        tabDiag.Controls.Add(btnRunDiag);

        var btnCopyDiag = new Button { Text = "민감정보 제거 보고서 복사", Location = new Point(166, 388), Size = new Size(200, 34) };
        btnCopyDiag.Click += delegate {
            Clipboard.SetText(EnvironmentDiagnostics.ExportSanitizedReport(lastDiag));
            MessageBox.Show(this, "사용자명이 제거된 진단 보고서를 클립보드에 복사했습니다.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        };
        tabDiag.Controls.Add(btnCopyDiag);
        tabs.TabPages.Add(tabDiag);

        // --- TAB 5: Uninstall ---
        var tabUninstall = new TabPage("제거");
        rbAppOnly = new RadioButton { Text = "옵션 1. 프로그램만 제거 (기본 — 번역 엔진·설정·번역 결과물 보존)", Location = new Point(16, 18), Size = new Size(660, 24), Checked = true };
        rbAppAndEngine = new RadioButton { Text = "옵션 2. 프로그램 및 앱 전용 번역 엔진 제거 (번역 결과물은 문서 폴더로 안전 백업 후 보존)", Location = new Point(16, 48), Size = new Size(660, 24) };
        rbCustom = new RadioButton { Text = "옵션 3. 사용자 지정 전체 제거 (아래 항목 선택 — 공유 사용자 설정은 자동 삭제하지 않음)", Location = new Point(16, 78), Size = new Size(660, 24) };
        tabUninstall.Controls.AddRange(new Control[] { rbAppOnly, rbAppAndEngine, rbCustom });

        chkEngine = new CheckBox { Text = "번역 엔진 (runtime\\)", Location = new Point(38, 110), Size = new Size(260, 22), Enabled = false };
        chkBackups = new CheckBox { Text = "이전 앱 백업 (backups\\)", Location = new Point(38, 136), Size = new Size(260, 22), Enabled = false };
        chkCache = new CheckBox { Text = "다운로드 캐시 및 임시 파일 (updates\\)", Location = new Point(38, 162), Size = new Size(280, 22), Enabled = false };
        chkLogs = new CheckBox { Text = "로그 파일 (logs\\)", Location = new Point(340, 110), Size = new Size(260, 22), Enabled = false };
        chkWebView2 = new CheckBox { Text = "WebView2 프로필 (WebView2\\)", Location = new Point(340, 136), Size = new Size(260, 22), Enabled = false };
        chkPdfs = new CheckBox { Text = "엔진 폴더 내 번역 결과물 PDF 삭제 (주의)", Location = new Point(340, 162), Size = new Size(320, 22), Enabled = false };
        tabUninstall.Controls.AddRange(new Control[] { chkEngine, chkBackups, chkCache, chkLogs, chkWebView2, chkPdfs });

        EventHandler toggleCustom = delegate {
            bool en = rbCustom.Checked;
            chkEngine.Enabled = chkBackups.Enabled = chkCache.Enabled = chkLogs.Enabled = chkWebView2.Enabled = chkPdfs.Enabled = en;
        };
        rbAppOnly.CheckedChanged += toggleCustom;
        rbAppAndEngine.CheckedChanged += toggleCustom;
        rbCustom.CheckedChanged += toggleCustom;

        lblUninstallSummary = new Label
        {
            Location = new Point(16, 200), Size = new Size(680, 80),
            Text = "참고: %USERPROFILE%\\.config\\pdf2zh\\config.v3.toml 및 BabelDOC 공유 캐시는 다른 pdf2zh 도구와 공유될 수 있으므로 자동 삭제 대상에서 제외됩니다."
        };
        tabUninstall.Controls.Add(lblUninstallSummary);

        var btnUninstall = new Button { Text = "선택한 옵션으로 제거 실행", Location = new Point(16, 294), Size = new Size(220, 38), BackColor = Color.MistyRose };
        btnUninstall.Click += delegate { RunUninstall(); };
        tabUninstall.Controls.Add(btnUninstall);
        tabs.TabPages.Add(tabUninstall);

        Controls.Add(tabs);

        if (initialTab == "repair") tabs.SelectedIndex = 1;
        else if (initialTab == "storage") tabs.SelectedIndex = 2;
        else if (initialTab == "diagnostics") tabs.SelectedIndex = 3;
        else if (initialTab == "uninstall") tabs.SelectedIndex = 4;

        Shown += delegate { RefreshAll(); RunDiagnosticsAsync(); };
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

    private void RefreshAll()
    {
        lblInstallPath.Text = installRoot;
        var em = new EngineManager(installRoot);
        var eng = em.GetInstalledEngine();
        lblAppVer.Text = "v" + em.DesktopAppVersion;
        lblEngineVer.Text = eng.Tag + " / BabelDOC " + eng.BabelDocVersion;
        lblStableEngine.Text = em.StableEngine.Tag + " / BabelDOC " + em.StableEngine.BabelDocVersion;
        var st = StorageManager.Analyze(installRoot);
        lblTotalSize.Text = StorageBreakdown.FormatBytes(st.TotalBytes);
        lblStatus.Text = File.Exists(Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe")) ? "설치됨" : "복구 필요 (Desktop.exe 누락)";

        lvStorage.Items.Clear();
        AddStorageRow("현재 데스크톱 앱", st.CurrentAppBytes, "필수 실행 파일");
        AddStorageRow("현재 활성 번역 엔진", st.ActiveEngineBytes, "자동 정리 차단 (활성 보호)");
        AddStorageRow("비활성 이전 엔진 (" + st.InactiveEnginesCount + "개)", st.InactiveEnginesBytes, "직전 정상 버전 기본 보존");
        AddStorageRow("앱 롤백 백업 (" + st.AppBackupsCount + "개)", st.AppBackupsBytes, "직전 정상 버전 보존");
        AddStorageRow("다운로드 캐시", st.DownloadCacheBytes, "정리 가능");
        AddStorageRow("임시 및 스테이징 파일", st.TempStagingBytes, "미완료 트랜잭션 시 보호");
        AddStorageRow("앱 및 서버 로그", st.LogsBytes, "최근 5개 유지 후 정리 가능");
        AddStorageRow("WebView2 프로필", st.WebView2Bytes, "기본 보존");
        AddStorageRow("번역 결과물 PDF", st.TranslatedPdfsBytes, "자동 정리 제외 (사용자 데이터 보호)");
    }

    private void AddStorageRow(string name, long bytes, string policy)
    {
        var item = new ListViewItem(new[] { name, StorageBreakdown.FormatBytes(bytes), policy });
        lvStorage.Items.Add(item);
    }

    private async void RunDiagnosticsAsync()
    {
        lvDiag.Items.Clear();
        lvDiag.Items.Add(new ListViewItem(new[] { "진행", "환경 진단 중...", "잠시만 기다려 주세요." }));
        lastDiag = await Task.Run(() => EnvironmentDiagnostics.RunAll(installRoot, true, regSubKeyOverride));
        lvDiag.Items.Clear();
        foreach (var d in lastDiag)
        {
            string info = d.Detail + (string.IsNullOrEmpty(d.Remediation) ? "" : " | 조치: " + d.Remediation);
            lvDiag.Items.Add(new ListViewItem(new[] { d.SeverityLabel, d.Name, info }));
        }
    }

    private void RunUninstall()
    {
        if (MessageBox.Show(this, "선택한 옵션으로 PDFMathTranslate Desktop을 제거하시겠습니까?\n\n대상 경로: " + installRoot,
            "프로그램 제거 확인", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;

        var opts = new UninstallOptions
        {
            Mode = rbAppOnly.Checked ? UninstallMode.AppOnly : (rbAppAndEngine.Checked ? UninstallMode.AppAndEngine : UninstallMode.CustomFull),
            RemoveEngine = chkEngine.Checked,
            RemoveBackups = chkBackups.Checked,
            RemoveCache = chkCache.Checked,
            RemoveLogs = chkLogs.Checked,
            RemoveWebView2 = chkWebView2.Checked,
            RemoveTranslatedPdfs = chkPdfs.Checked,
            RegistrySubKey = regSubKeyOverride
        };

        try
        {
            var res = UninstallManager.Execute(installRoot, opts);
            string extra = string.IsNullOrEmpty(res.PreservedOutputsPath) ? "" : "\n\n번역 결과물 보존 위치:\n" + res.PreservedOutputsPath;
            MessageBox.Show(this, res.Message + extra, "제거 결과", MessageBoxButtons.OK, res.Success ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            if (res.Success) Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "제거 중단: " + ex.Message, "제거 오류", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
