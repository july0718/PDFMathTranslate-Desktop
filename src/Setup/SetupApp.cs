using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal static class SetupProgram
{
    internal const string AppVersion = "2.0.0";

    [STAThread]
    internal static int Main(string[] args)
    {
        var opts = ParseArgs(args);
        bool silent = opts.ContainsKey("--silent");
        string installRoot = GetOpt(opts, "--install-root");
        if (string.IsNullOrWhiteSpace(installRoot))
            installRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PDFMathTranslate-Desktop");

        string regSubKey = opts.ContainsKey("--skip-registry") ? "SKIP" : GetOpt(opts, "--reg-subkey");
        string deskDir = GetOpt(opts, "--desktop-dir");
        if (string.IsNullOrWhiteSpace(deskDir)) deskDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string menuDir = GetOpt(opts, "--startmenu-dir");
        if (string.IsNullOrWhiteSpace(menuDir)) menuDir = Environment.GetFolderPath(Environment.SpecialFolder.Programs);

        string payloadDir = ExtractEmbeddedPayload();
        try
        {
            if (silent)
            {
                if (opts.ContainsKey("--uninstall"))
                {
                    var uopts = new UninstallOptions
                    {
                        Mode = opts.ContainsKey("--remove-engine") ? UninstallMode.AppAndEngine : UninstallMode.AppOnly,
                        DesktopDirectory = deskDir,
                        StartMenuDirectory = menuDir,
                        RegistrySubKey = regSubKey == "SKIP" ? null : regSubKey,
                        SkipRegistry = regSubKey == "SKIP"
                    };
                    var res = UninstallManager.Execute(installRoot, uopts);
                    Console.WriteLine(res.Message);
                    return res.Success ? 0 : 1;
                }
                if (opts.ContainsKey("--repair"))
                {
                    string msg = RepairManager.RepairAppFromDirectoryOrBackup(installRoot, payloadDir, AppVersion, regSubKey, deskDir, menuDir);
                    Console.WriteLine(msg);
                    return 0;
                }
                return RunSilentInstall(payloadDir, installRoot, GetOpt(opts, "--source-path"), opts.ContainsKey("--auto-download"), opts.ContainsKey("--upgrade"), deskDir, menuDir, regSubKey, GetOpt(opts, "--local-runtime-dir"), opts.ContainsKey("--provision-runtime"), opts.ContainsKey("--skip-runtime"));
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // Detect existing installation -> open Maintenance Manager instead of blind reinstall!
            string receipt = Path.Combine(installRoot, "desktop-install.json");
            if (File.Exists(receipt))
            {
                using (var maint = new MaintenanceDialog(installRoot, "overview", payloadDir, regSubKey))
                {
                    Application.Run(maint);
                }
                return 0;
            }

            using (var wizard = new SetupWizardForm(payloadDir, installRoot, deskDir, menuDir, regSubKey))
            {
                Application.Run(wizard);
                return wizard.Succeeded ? 0 : 1;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Setup failed: " + ex.Message);
            if (!silent) MessageBox.Show(ex.Message, "PDFMathTranslate Desktop Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
        finally
        {
            if (Directory.Exists(payloadDir)) try { Directory.Delete(payloadDir, true); } catch { }
        }
    }

    internal static string ExtractEmbeddedPayload()
    {
        string temp = Path.Combine(Path.GetTempPath(), "pmt-setup-payload-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(temp);
        using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))
        {
            if (s == null) throw new InvalidOperationException("내장 배포 페이로드(payload.zip)를 찾을 수 없습니다.");
            string zipPath = Path.Combine(temp, "payload.zip");
            using (var fs = File.Create(zipPath)) s.CopyTo(fs);
            AppUpdateManager.ExtractAppZipSafely(zipPath, temp);
            File.Delete(zipPath);
        }
        return temp;
    }

    internal static int RunSilentInstall(string payloadDir, string installRoot, string sourcePath, bool autoDownload, bool upgrade, string deskDir, string menuDir, string regSubKey, string localRuntimeDir, bool provisionRuntime, bool skipRuntime)
    {
        string ps1 = Path.Combine(payloadDir, "Install.ps1");
        string winPs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"System32\WindowsPowerShell\v1.0\powershell.exe");
        var sb = new StringBuilder();
        sb.Append("-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File \"").Append(ps1).Append("\" -NonInteractive");
        sb.Append(" -InstallRoot \"").Append(installRoot).Append("\"");
        sb.Append(" -DesktopDirectory \"").Append(deskDir).Append("\"");
        sb.Append(" -StartMenuDirectory \"").Append(menuDir).Append("\"");
        if (!string.IsNullOrWhiteSpace(sourcePath)) sb.Append(" -SourcePath \"").Append(sourcePath).Append("\"");
        if (autoDownload) sb.Append(" -AutoDownload");
        if (upgrade) sb.Append(" -Upgrade");
        if (provisionRuntime) sb.Append(" -ProvisionRuntime");
        if (skipRuntime) sb.Append(" -SkipRuntimeProvision");
        if (!string.IsNullOrWhiteSpace(localRuntimeDir)) sb.Append(" -LocalRuntimeDir \"").Append(localRuntimeDir).Append("\"");
        if (regSubKey == "SKIP") sb.Append(" -SkipRegistry");
        else if (!string.IsNullOrWhiteSpace(regSubKey)) sb.Append(" -RegistrySubKey \"").Append(regSubKey).Append("\"");

        return RunHiddenPowerShell(winPs, sb.ToString(), payloadDir, installRoot, regSubKey, null);
    }

    internal static int RunHiddenPowerShell(string winPs, string args, string workingDir, string installRoot, string regSubKey, Action<string> onOutput)
    {
        string logPath = Path.Combine(Path.GetTempPath(), "pmt-setup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");
        var logLines = new List<string>();
        var psi = new ProcessStartInfo(winPs, args)
        {
            UseShellExecute = false,
            WorkingDirectory = workingDir,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using (var p = Process.Start(psi))
        {
            p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
            {
                if (string.IsNullOrEmpty(e.Data)) return;
                lock (logLines) { logLines.Add(e.Data); }
                if (onOutput != null) onOutput(e.Data);
            };
            p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
            {
                if (string.IsNullOrEmpty(e.Data)) return;
                lock (logLines) { logLines.Add("[ERR] " + e.Data); }
                if (onOutput != null) onOutput("[오류] " + e.Data);
            };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            p.WaitForExit();
            try
            {
                string finalLogDir = Directory.Exists(installRoot) ? Path.Combine(installRoot, "logs") : Path.GetTempPath();
                Directory.CreateDirectory(finalLogDir);
                string savedLog = Path.Combine(finalLogDir, Path.GetFileName(logPath));
                File.WriteAllLines(savedLog, logLines.ToArray(), Encoding.UTF8);
            }
            catch { }
            if (p.ExitCode == 0 && regSubKey != "SKIP")
            {
                InstallRegistry.Register(installRoot, AppVersion, regSubKey);
            }
            return p.ExitCode;
        }
    }

    private static Dictionary<string, string> ParseArgs(string[] args)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (a.StartsWith("--"))
            {
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) { map[a] = args[i + 1]; i++; }
                else map[a] = "true";
            }
        }
        return map;
    }

    private static string GetOpt(Dictionary<string, string> map, string k)
    {
        string v; return map.TryGetValue(k, out v) ? v : "";
    }
}

internal sealed class SetupWizardForm : Form
{
    private readonly string payloadDir, deskDir, menuDir, regSubKey;
    private readonly Panel contentPanel;
    private readonly Button btnBack, btnNext, btnCancel;
    private readonly Label lblStepTitle;
    private int step = 0;

    // Wizard state
    private string installRoot;
    private bool createDesktopShortcut = true;
    private bool createStartMenuShortcut = true;
    private bool launchAfterInstall = true;
    private string engineChoice = "Stable"; // Stable, Latest, Local
    private string localSourcePath = "";
    private bool installing;
    public bool Succeeded { get; private set; }

    internal SetupWizardForm(string payloadDir, string defaultRoot, string deskDir, string menuDir, string regSubKey)
    {
        this.payloadDir = payloadDir;
        this.installRoot = defaultRoot;
        this.deskDir = deskDir;
        this.menuDir = menuDir;
        this.regSubKey = regSubKey;

        Text = "PDFMathTranslate Desktop v" + SetupProgram.AppVersion + " 설치 마법사";
        Font = new Font("Segoe UI", 9.5f);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(640, 460);

        lblStepTitle = new Label
        {
            Location = new Point(18, 14), Size = new Size(604, 28),
            Font = new Font("Segoe UI", 12f, FontStyle.Bold)
        };
        Controls.Add(lblStepTitle);

        contentPanel = new Panel { Location = new Point(18, 50), Size = new Size(604, 344), BorderStyle = BorderStyle.FixedSingle };
        Controls.Add(contentPanel);

        btnBack = new Button { Text = "< 이전", Location = new Point(314, 410), Size = new Size(96, 32) };
        btnBack.Click += delegate { if (step > 0 && !installing) { step--; RenderStep(); } };
        btnNext = new Button { Text = "다음 >", Location = new Point(418, 410), Size = new Size(100, 32) };
        btnNext.Click += delegate { OnNext(); };
        btnCancel = new Button { Text = "취소", Location = new Point(526, 410), Size = new Size(96, 32) };
        btnCancel.Click += delegate { if (!installing) Close(); };
        Controls.AddRange(new Control[] { btnBack, btnNext, btnCancel });

        RenderStep();
    }

    private void RenderStep()
    {
        contentPanel.Controls.Clear();
        btnBack.Enabled = step > 0 && step < 6;
        btnNext.Text = step == 5 ? "설치 시작" : (step == 7 ? "완료" : "다음 >");
        btnNext.Enabled = step != 6;
        btnCancel.Enabled = step < 6;

        if (step == 0)
        {
            lblStepTitle.Text = "1/8. 설치 시작 — PDFMathTranslate Desktop v" + SetupProgram.AppVersion;
            contentPanel.Controls.Add(new Label
            {
                Location = new Point(16, 16), Size = new Size(570, 300),
                Text = "PDFMathTranslate Desktop (Windows x64) 설치 마법사에 오신 것을 환영합니다.\n\n" +
                       "• 이 프로그램은 PDFMathTranslate-next 및 BabelDOC을 Windows 독립 데스크톱 창(WebView2)으로 실행하는 비공식 클라이언트입니다.\n" +
                       "• 관리자 권한 없이 현재 사용자 폴더(%LOCALAPPDATA%)에 안전하게 설치됩니다.\n" +
                       "• 설치 후 Windows ‘설치된 앱’ 및 통합 유지보수 관리자에서 업데이트·복구·저장공간 관리·제거를 지원합니다.\n\n" +
                       "참고: Authenticode 코드 서명이 적용되지 않은 오픈소스 배포본이며, 모든 다운로드는 공식 GitHub Release SHA-256으로 검증됩니다."
            });
        }
        else if (step == 1)
        {
            lblStepTitle.Text = "2/8. 라이선스 및 제3자 고지";
            string licText = File.Exists(Path.Combine(payloadDir, "LICENSE"))
                ? File.ReadAllText(Path.Combine(payloadDir, "LICENSE"), Encoding.UTF8)
                : "GNU AGPL-3.0";
            string notices = File.Exists(Path.Combine(payloadDir, "THIRD_PARTY_NOTICES.md"))
                ? File.ReadAllText(Path.Combine(payloadDir, "THIRD_PARTY_NOTICES.md"), Encoding.UTF8)
                : "";
            var box = new TextBox
            {
                Location = new Point(12, 12), Size = new Size(578, 318),
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                Text = (notices + "\r\n\r\n" + licText).Replace("\r\n", "\n").Replace("\n", "\r\n")
            };
            contentPanel.Controls.Add(box);
        }
        else if (step == 2)
        {
            lblStepTitle.Text = "3/8. 설치 경로 선택";
            var txtPath = new TextBox { Location = new Point(16, 48), Size = new Size(460, 26), Text = installRoot };
            txtPath.TextChanged += delegate { installRoot = txtPath.Text; };
            var btnBrowse = new Button { Text = "찾아보기…", Location = new Point(486, 46), Size = new Size(100, 28) };
            btnBrowse.Click += delegate {
                using (var fbd = new FolderBrowserDialog { SelectedPath = installRoot })
                    if (fbd.ShowDialog(this) == DialogResult.OK) txtPath.Text = fbd.SelectedPath;
            };
            contentPanel.Controls.Add(new Label { Location = new Point(16, 18), AutoSize = true, Text = "설치 폴더 (관리자 권한 불필요):" });
            contentPanel.Controls.Add(txtPath);
            contentPanel.Controls.Add(btnBrowse);
            contentPanel.Controls.Add(new Label { Location = new Point(16, 92), Size = new Size(570, 80), Text = "기존 파일이 있는 비관련 폴더나 시스템 중요 폴더는 안전을 위해 자동으로 차단됩니다." });
        }
        else if (step == 3)
        {
            lblStepTitle.Text = "4/8. 설치 환경 확인";
            var lv = new ListView { Location = new Point(12, 12), Size = new Size(578, 316), View = View.Details, GridLines = true };
            lv.Columns.Add("상태", 70); lv.Columns.Add("항목", 210); lv.Columns.Add("결과", 290);
            string wv2 = RuntimeEnvironmentCheck.GetWebView2Version();
            string vc = RuntimeEnvironmentCheck.GetVcRedistX64Version();
            bool dotnetInstalled = RuntimeManager.IsRuntimeInstalled(installRoot);
            string setupDir = AppDomain.CurrentDomain.BaseDirectory;
            bool hasOfflineRuntime = File.Exists(Path.Combine(setupDir, "windowsdesktop-runtime-10.0.15-win-x64.zip"))
                                  && File.Exists(Path.Combine(setupDir, "dotnet-runtime-10.0.15-win-x64.zip"));
            long freeGb = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(installRoot))).AvailableFreeSpace / (1024L * 1024L * 1024L);
            lv.Items.Add(new ListViewItem(new[] { Environment.Is64BitOperatingSystem ? "정상" : "오류", "Windows x64", Environment.OSVersion.VersionString }));
            lv.Items.Add(new ListViewItem(new[] { "정상", ".NET 10 앱 전용 런타임", dotnetInstalled ? "설치됨 (v" + RuntimeManager.GetInstalledRuntimeVersion(installRoot) + ")" : (hasOfflineRuntime ? "오프라인 패키지 감지됨 (SHA-512 검증 후 설치)" : "설치 시 Microsoft 공식 서버에서 자동 설치 (SHA-512 검증)") }));
            lv.Items.Add(new ListViewItem(new[] { !string.IsNullOrEmpty(wv2) ? "정상" : "주의", "WebView2 Runtime", !string.IsNullOrEmpty(wv2) ? "v" + wv2 : "미설치 (공식 설치 필요)" }));
            lv.Items.Add(new ListViewItem(new[] { !string.IsNullOrEmpty(vc) ? "정상" : "주의", "VC++ 2015-2022 x64", !string.IsNullOrEmpty(vc) ? vc : "미감지 (엔진 실행 시 필요할 수 있음)" }));
            lv.Items.Add(new ListViewItem(new[] { freeGb >= 2 ? "정상" : "주의", "디스크 여유 공간", "약 " + freeGb + " GB (권장 2 GB 이상)" }));
            contentPanel.Controls.Add(lv);
        }
        else if (step == 4)
        {
            lblStepTitle.Text = "5/8. 번역 엔진 선택";
            var rb1 = new RadioButton { Text = "권장 안정 버전 자동 설치 (v2.10.2 / BabelDOC v0.7.1, 약 579 MB) [기본]", Location = new Point(16, 20), Size = new Size(560, 26), Checked = engineChoice == "Stable" };
            var rb2 = new RadioButton { Text = "공식 최신 정식 버전 자동 설치 (호환성 미검증 시 경고)", Location = new Point(16, 56), Size = new Size(560, 26), Checked = engineChoice == "Latest" };
            var rb3 = new RadioButton { Text = "기존 로컬 pdf2zh.exe 또는 with-assets ZIP 파일 사용", Location = new Point(16, 92), Size = new Size(560, 26), Checked = engineChoice == "Local" };
            var txtLocal = new TextBox { Location = new Point(36, 126), Size = new Size(440, 26), Text = localSourcePath, Enabled = engineChoice == "Local" };
            var btnPick = new Button { Text = "파일 선택…", Location = new Point(484, 124), Size = new Size(100, 28), Enabled = engineChoice == "Local" };
            btnPick.Click += delegate {
                using (var ofd = new OpenFileDialog { Filter = "PDFMathTranslate 배포본|pdf2zh.exe;*.zip|모든 파일|*.*" })
                    if (ofd.ShowDialog(this) == DialogResult.OK) { txtLocal.Text = ofd.FileName; localSourcePath = ofd.FileName; }
            };
            rb1.CheckedChanged += delegate { if (rb1.Checked) { engineChoice = "Stable"; txtLocal.Enabled = btnPick.Enabled = false; } };
            rb2.CheckedChanged += delegate { if (rb2.Checked) { engineChoice = "Latest"; txtLocal.Enabled = btnPick.Enabled = false; } };
            rb3.CheckedChanged += delegate { if (rb3.Checked) { engineChoice = "Local"; txtLocal.Enabled = btnPick.Enabled = true; } };
            contentPanel.Controls.AddRange(new Control[] { rb1, rb2, rb3, txtLocal, btnPick });
        }
        else if (step == 5)
        {
            lblStepTitle.Text = "6/8. 추가 설치 옵션";
            var c1 = new CheckBox { Text = "바탕화면 바로가기 생성", Location = new Point(16, 24), Size = new Size(400, 26), Checked = createDesktopShortcut };
            var c2 = new CheckBox { Text = "시작 메뉴 바로가기 생성", Location = new Point(16, 60), Size = new Size(400, 26), Checked = createStartMenuShortcut };
            var c3 = new CheckBox { Text = "설치 완료 후 PDFMathTranslate Desktop 실행", Location = new Point(16, 96), Size = new Size(450, 26), Checked = launchAfterInstall };
            c1.CheckedChanged += delegate { createDesktopShortcut = c1.Checked; };
            c2.CheckedChanged += delegate { createStartMenuShortcut = c2.Checked; };
            c3.CheckedChanged += delegate { launchAfterInstall = c3.Checked; };
            contentPanel.Controls.AddRange(new Control[] { c1, c2, c3 });
        }
        else if (step == 6)
        {
            lblStepTitle.Text = "7/8. 설치 진행 중";
            var pb = new ProgressBar { Location = new Point(16, 16), Size = new Size(570, 22), Style = ProgressBarStyle.Marquee };
            var lbl = new Label { Location = new Point(16, 46), Size = new Size(570, 24), Text = "백그라운드에서 다운로드, SHA-256 검증, 설치 및 등록을 진행하고 있습니다..." };
            var txtLog = new TextBox { Location = new Point(16, 76), Size = new Size(570, 250), Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = SystemColors.Window };
            contentPanel.Controls.AddRange(new Control[] { pb, lbl, txtLog });
            StartInstallAsync(lbl, txtLog);
        }
        else if (step == 7)
        {
            lblStepTitle.Text = "8/8. 설치 완료";
            contentPanel.Controls.Add(new Label
            {
                Location = new Point(16, 24), Size = new Size(570, 240),
                Text = "PDFMathTranslate Desktop v" + SetupProgram.AppVersion + " 설치가 완료되었습니다.\n\n" +
                       "설치 경로: " + installRoot + "\n" +
                       "Windows ‘설치된 앱’ 등록 및 바로가기 생성이 완료되었습니다.\n\n" +
                       "‘완료’를 누르면 마법사가 종료됩니다."
            });
        }
    }

    private void OnNext()
    {
        if (step == 2)
        {
            if (RuntimeEnvironmentCheck.IsSystemCriticalPath(installRoot))
            {
                MessageBox.Show(this, "시스템 중요 폴더는 설치 경로로 사용할 수 없습니다.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
        }
        if (step == 7)
        {
            if (launchAfterInstall)
            {
                string exe = Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe");
                if (File.Exists(exe)) Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = installRoot });
            }
            Close();
            return;
        }
        step++;
        RenderStep();
    }

    private async void StartInstallAsync(Label lbl, TextBox txtLog)
    {
        installing = true;
        try
        {
            string ps1 = Path.Combine(payloadDir, "Install.ps1");
            string winPs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"System32\WindowsPowerShell\v1.0\powershell.exe");
            var sb = new StringBuilder();
            sb.Append("-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File \"").Append(ps1).Append("\" -NonInteractive");
            sb.Append(" -InstallRoot \"").Append(installRoot).Append("\"");
            sb.Append(" -DesktopDirectory \"").Append(createDesktopShortcut ? deskDir : "").Append("\"");
            sb.Append(" -StartMenuDirectory \"").Append(createStartMenuShortcut ? menuDir : "").Append("\"");
            if (engineChoice == "Local" && !string.IsNullOrWhiteSpace(localSourcePath))
                sb.Append(" -SourcePath \"").Append(localSourcePath).Append("\"");
            else
            {
                sb.Append(" -AutoDownload");
                if (engineChoice == "Latest") sb.Append(" -EngineChannel Latest");
            }
            sb.Append(" -ProvisionRuntime");
            string setupDir = AppDomain.CurrentDomain.BaseDirectory;
            if (File.Exists(Path.Combine(setupDir, "windowsdesktop-runtime-10.0.15-win-x64.zip"))
                && File.Exists(Path.Combine(setupDir, "dotnet-runtime-10.0.15-win-x64.zip")))
            {
                sb.Append(" -LocalRuntimeDir \"").Append(setupDir.TrimEnd('\\')).Append("\"");
            }
            if (regSubKey == "SKIP") sb.Append(" -SkipRegistry");
            else if (!string.IsNullOrWhiteSpace(regSubKey)) sb.Append(" -RegistrySubKey \"").Append(regSubKey).Append("\"");

            int code = await Task.Run(() => SetupProgram.RunHiddenPowerShell(
                winPs, sb.ToString(), payloadDir, installRoot, regSubKey,
                line => {
                    try { BeginInvoke((Action)(() => { lbl.Text = line; txtLog.AppendText(line + "\r\n"); })); } catch { }
                }));
            if (code != 0) throw new InvalidOperationException("설치 스크립트가 오류 코드(" + code + ")로 종료되었습니다. 위 로그를 확인해 주세요.");
            Succeeded = true;
            installing = false;
            step = 7;
            RenderStep();
        }
        catch (Exception ex)
        {
            installing = false;
            lbl.Text = "설치 실패: " + ex.Message;
            btnBack.Enabled = true;
            btnCancel.Enabled = true;
            MessageBox.Show(this, ex.Message, "설치 오류", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
