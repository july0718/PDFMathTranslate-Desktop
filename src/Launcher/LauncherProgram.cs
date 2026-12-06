using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

/// <summary>
/// v2.0.0 net48 Launcher Stub (PDFMathTranslate-Desktop.exe).
/// Preserves the v1.x entry point, shortcuts, and --verify-update contract while delegating to
/// &lt;installRoot&gt;\app\&lt;ver&gt;\PDFMathTranslate.App.exe after verifying the app-private .NET 10 runtime
/// and recovering any interrupted update transaction.
/// Pure C# 5 compatible.
/// </summary>
internal static class LauncherProgram
{
    private const string RecoveryGuardEnv = "PMT_LAUNCHER_RECOVERED";

    [DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();

    [STAThread]
    internal static int Main(string[] args)
    {
        try { SetProcessDPIAware(); } catch { }

        string installRoot = ResolveInstallRoot(args);
        string verifyFile = GetArgValue(args, "--verify-update");
        string probeShellFile = GetArgValue(args, "--probe-shell");
        bool isHeadlessHandshake = !string.IsNullOrEmpty(verifyFile) || !string.IsNullOrEmpty(probeShellFile);

        try
        {
            // 1. Check for interrupted update transaction (MIG-06) when no Updater currently holds UpdateLock.
            // Launch Updater --recover with our PID and EXIT immediately so Windows releases the file lock on
            // PDFMathTranslate-Desktop.exe and Updater can restore the backup binary cleanly.
            if (LaunchInterruptedRecoveryAndExit(installRoot, isHeadlessHandshake))
            {
                if (!string.IsNullOrEmpty(verifyFile))
                    WriteHandshakeAtomic(verifyFile, "FAIL|RecoveringInterruptedUpdate");
                return 0;
            }

            // 2. R-2 Pre-Check: verify app-private .NET 10 runtime BEFORE spawning apphost
            if (!RuntimeManager.IsRuntimeInstalled(installRoot))
            {
                UpdateCoordinator.LogAppUpdate(installRoot, "Launcher: 앱 전용 .NET 10 런타임(<root>\\dotnet)이 누락되었거나 손상되었습니다.");
                if (!string.IsNullOrEmpty(verifyFile))
                {
                    WriteHandshakeAtomic(verifyFile, "FAIL|RuntimeMissing");
                    return 1;
                }
                if (isHeadlessHandshake)
                {
                    Console.Error.WriteLine("FAIL|RuntimeMissing");
                    return 1;
                }

                bool recovered = ShowRecoveryDialog(installRoot, isRuntimeMissing: true);
                if (!recovered) return 1;
                if (!RuntimeManager.IsRuntimeInstalled(installRoot)) return 1;
            }

            // 3. Resolve active v2 app binary (<root>\app\<ver>\PDFMathTranslate.App.exe)
            string appExe = ResolveAppEntryPath(installRoot);
            if (string.IsNullOrEmpty(appExe) || !File.Exists(appExe))
            {
                UpdateCoordinator.LogAppUpdate(installRoot, "Launcher: v2 앱 실행 파일(app\\<ver>\\PDFMathTranslate.App.exe)을 찾을 수 없습니다.");
                if (!string.IsNullOrEmpty(verifyFile))
                {
                    WriteHandshakeAtomic(verifyFile, "FAIL|AppEntryMissing");
                    return 1;
                }
                if (isHeadlessHandshake)
                {
                    Console.Error.WriteLine("FAIL|AppEntryMissing");
                    return 1;
                }

                ShowRecoveryDialog(installRoot, isRuntimeMissing: false);
                return 1;
            }

            // 4. Launch v2 WPF App passing through all CLI arguments
            string forwardArgs = BuildForwardArgs(args, HasArg(args, "--install-root") ? null : installRoot);
            var startInfo = new ProcessStartInfo(appExe, forwardArgs)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = installRoot
            };

            Process child = Process.Start(startInfo);
            if (child == null)
            {
                if (!string.IsNullOrEmpty(verifyFile)) WriteHandshakeAtomic(verifyFile, "FAIL|ChildStartNull");
                return 1;
            }

            // 5. During --verify-update or --probe-shell, stay alive until handshake completes or child exits
            if (!string.IsNullOrEmpty(verifyFile))
            {
                return WaitForVerifyHandshake(child, verifyFile, 180000);
            }
            if (!string.IsNullOrEmpty(probeShellFile))
            {
                child.WaitForExit(180000);
                return child.HasExited ? child.ExitCode : 1;
            }

            return 0;
        }
        catch (Exception ex)
        {
            try { UpdateCoordinator.LogAppUpdate(installRoot, "Launcher 오류: " + ex.Message); } catch { }
            if (!string.IsNullOrEmpty(verifyFile))
            {
                try { WriteHandshakeAtomic(verifyFile, "FAIL|" + ex.Message.Replace("\r", " ").Replace("\n", " ")); } catch { }
                return 1;
            }
            if (!isHeadlessHandshake)
            {
                try
                {
                    Application.EnableVisualStyles();
                    MessageBox.Show(
                        "PDFMathTranslate Desktop을 시작하는 중 오류가 발생했습니다.\n\n" + ex.Message,
                        "PDFMathTranslate Desktop",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                }
                catch { }
            }
            return 1;
        }
    }

    private static bool LaunchInterruptedRecoveryAndExit(string installRoot, bool isHeadlessHandshake)
    {
        try
        {
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RecoveryGuardEnv)))
                return false;

            var state = UpdateCoordinator.ReadState(installRoot);
            if (state == null) return false;
            if (state.State != "Replacing" && state.State != "Verifying") return false;

            // If Updater currently holds UpdateLock (e.g., normal Verifying handshake), do NOT interfere!
            using (var lockHandle = UpdateLock.TryAcquire(installRoot, 0))
            {
                if (lockHandle == null) return false;
            }

            string updaterExe = Path.Combine(installRoot, "PDFMathTranslate-Updater.exe");
            if (!File.Exists(updaterExe)) return false;

            int selfPid = Process.GetCurrentProcess().Id;
            UpdateCoordinator.LogAppUpdate(installRoot, "Launcher: 미완료 업데이트 트랜잭션(" + state.State + ") 감지 -> Updater --recover 실행 (parent-pid=" + selfPid + ")");
            string args = "--recover --install-root \"" + installRoot + "\" --parent-pid " + selfPid +
                (isHeadlessHandshake ? "" : " --relaunch");
            var psi = new ProcessStartInfo(updaterExe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = installRoot
            };
            Process.Start(psi);
            return true;
        }
        catch (Exception ex)
        {
            try { UpdateCoordinator.LogAppUpdate(installRoot, "Launcher: 자동 복구 호출 중 경고: " + ex.Message); } catch { }
            return false;
        }
    }

    private static int WaitForVerifyHandshake(Process child, string verifyFile, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (File.Exists(verifyFile))
            {
                try
                {
                    string text = File.ReadAllText(verifyFile, Encoding.UTF8).Trim();
                    if (text.StartsWith("OK|", StringComparison.Ordinal)) return 0;
                    if (text.StartsWith("FAIL|", StringComparison.Ordinal)) return 1;
                }
                catch (IOException) { }
            }

            if (child.HasExited)
            {
                if (File.Exists(verifyFile))
                {
                    try
                    {
                        string text = File.ReadAllText(verifyFile, Encoding.UTF8).Trim();
                        if (text.StartsWith("OK|", StringComparison.Ordinal)) return 0;
                        if (text.StartsWith("FAIL|", StringComparison.Ordinal)) return 1;
                    }
                    catch { }
                }
                WriteHandshakeAtomic(verifyFile, "FAIL|AppExited(" + child.ExitCode + ")");
                return child.ExitCode != 0 ? child.ExitCode : 1;
            }

            Thread.Sleep(150);
        }

        WriteHandshakeAtomic(verifyFile, "FAIL|LauncherVerifyTimeout");
        return 1;
    }

    internal static string ResolveAppEntryPath(string installRoot)
    {
        string fullRoot = Path.GetFullPath(installRoot).TrimEnd('\\');
        string rootPrefix = fullRoot + "\\";

        // 1. Check desktop-install.json activeAppDir (format 3)
        string receiptPath = Path.Combine(fullRoot, "desktop-install.json");
        if (File.Exists(receiptPath))
        {
            try
            {
                var dict = JsonCompat.DeserializeDictionary(File.ReadAllText(receiptPath, Encoding.UTF8));
                if (dict != null)
                {
                    string activeAppDir = GetDictString(dict, "activeAppDir");
                    if (!string.IsNullOrEmpty(activeAppDir) && PackageManifest.IsSafeRelativePath(activeAppDir.Replace('\\', '/')))
                    {
                        string candidate = Path.GetFullPath(Path.Combine(fullRoot, activeAppDir.Replace('/', '\\'), "PDFMathTranslate.App.exe"));
                        if (candidate.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) && File.Exists(candidate))
                            return candidate;
                    }
                }
            }
            catch { }
        }

        // 2. Check engine-manifest.json appPackage
        string manifestPath = Path.Combine(fullRoot, "engine-manifest.json");
        if (File.Exists(manifestPath))
        {
            try
            {
                var dict = JsonCompat.DeserializeDictionary(File.ReadAllText(manifestPath, Encoding.UTF8));
                object pkgObj;
                if (dict != null && dict.TryGetValue("appPackage", out pkgObj) && pkgObj is Dictionary<string, object>)
                {
                    var pkg = (Dictionary<string, object>)pkgObj;
                    string appDir = GetDictString(pkg, "appDir");
                    string entry = GetDictString(pkg, "entry");
                    if (string.IsNullOrEmpty(entry)) entry = "PDFMathTranslate.App.exe";
                    if (!string.IsNullOrEmpty(appDir) && PackageManifest.IsSafeRelativePath(appDir.Replace('\\', '/')))
                    {
                        string candidate = Path.GetFullPath(Path.Combine(fullRoot, appDir.Replace('/', '\\'), entry));
                        if (candidate.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) && File.Exists(candidate))
                            return candidate;
                    }
                }
            }
            catch { }
        }

        // 3. Fallback: scan <root>\app\* sorted by highest SemVer
        string appRoot = Path.Combine(fullRoot, "app");
        if (Directory.Exists(appRoot))
        {
            var candidates = new List<KeyValuePair<string, string>>();
            foreach (string dir in Directory.GetDirectories(appRoot))
            {
                string ver = Path.GetFileName(dir);
                string exe = Path.Combine(dir, "PDFMathTranslate.App.exe");
                if (File.Exists(exe))
                {
                    candidates.Add(new KeyValuePair<string, string>(ver, exe));
                }
            }
            if (candidates.Count > 0)
            {
                candidates.Sort(delegate(KeyValuePair<string, string> a, KeyValuePair<string, string> b)
                {
                    return UpdateCoordinator.CompareSemver(b.Key, a.Key);
                });
                return candidates[0].Value;
            }
        }

        return null;
    }

    private static bool ShowRecoveryDialog(string installRoot, bool isRuntimeMissing)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using (var form = new LauncherRecoveryForm(installRoot, isRuntimeMissing))
        {
            Application.Run(form);
            return form.RetryLaunchRequested;
        }
    }

    private static void WriteHandshakeAtomic(string handshakeFile, string content)
    {
        string dir = Path.GetDirectoryName(handshakeFile);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = handshakeFile + ".tmp";
        File.WriteAllText(tmp, content, new UTF8Encoding(false));
        if (File.Exists(handshakeFile))
            File.Replace(tmp, handshakeFile, null);
        else
            File.Move(tmp, handshakeFile);
    }

    private static string ResolveInstallRoot(string[] args)
    {
        string fromArg = GetArgValue(args, "--install-root");
        if (!string.IsNullOrWhiteSpace(fromArg))
            return Path.GetFullPath(fromArg).TrimEnd('\\');
        return AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
    }

    private static bool HasArg(string[] args, string flag)
    {
        if (args == null) return false;
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static string GetArgValue(string[] args, string flag)
    {
        if (args == null) return null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }

    private static string BuildForwardArgs(string[] args, string appendInstallRoot)
    {
        var sb = new StringBuilder();
        if (args != null)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(QuoteArg(args[i]));
            }
        }
        if (!string.IsNullOrEmpty(appendInstallRoot))
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append("--install-root ").Append(QuoteArg(appendInstallRoot));
        }
        return sb.ToString();
    }

    private static string QuoteArg(string value)
    {
        if (string.IsNullOrEmpty(value)) return "\"\"";
        bool needsQuote = false;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (char.IsWhiteSpace(c) || c == '"')
            {
                needsQuote = true;
                break;
            }
        }
        if (!needsQuote) return value;
        return "\"" + value.Replace("\\\"", "\\\\\"").Replace("\"", "\\\"") + "\"";
    }

    private static string GetDictString(Dictionary<string, object> dict, string key)
    {
        object v;
        if (dict != null && dict.TryGetValue(key, out v) && v != null)
            return Convert.ToString(v);
        return "";
    }
}

internal sealed class LauncherRecoveryForm : Form
{
    private readonly string _installRoot;
    private readonly string _updaterExe;
    private readonly string _backupDir;
    private readonly string _backupVersion;
    private readonly Label _statusLabel;
    private readonly Button _btnProvision;
    private readonly Button _btnRollback;
    private readonly Button _btnMaint;
    private readonly Button _btnClose;

    public bool RetryLaunchRequested { get; private set; }

    internal LauncherRecoveryForm(string installRoot, bool isRuntimeMissing)
    {
        _installRoot = installRoot;
        _updaterExe = Path.Combine(installRoot, "PDFMathTranslate-Updater.exe");

        var appMgr = new AppUpdateManager(installRoot, EngineManager.DefaultAppVersion, EngineManager.DefaultDesktopRepo);
        _backupDir = appMgr.GetPreviousBackupDir(out _backupVersion);

        Text = "PDFMathTranslate Desktop — 실행 환경 복구";
        Font = new Font("Segoe UI", 9.5f);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(540, 260);

        string message = isRuntimeMissing
            ? "PDFMathTranslate Desktop v2 실행에 필요한 앱 전용 .NET 10 런타임이 없거나 손상되었습니다.\n\n" +
              "• [런타임 재설치]: Microsoft 공식 서버에서 .NET 10 런타임을 검증(SHA-512) 후 자동 복구합니다.\n" +
              "• [이전 버전 복구]: 백업된 이전 버전(" + (string.IsNullOrEmpty(_backupVersion) ? "없음" : _backupVersion) + ")으로 되돌립니다.\n" +
              "• [유지보수 관리자]: 복구·진단·저장공간 관리 창을 엽니다."
            : "PDFMathTranslate Desktop v2 실행 파일(app\\<버전>\\PDFMathTranslate.App.exe)을 찾을 수 없습니다.\n\n" +
              "유지보수 관리자의 복구 기능을 사용하거나 이전 버전 백업으로 복구할 수 있습니다.";

        var lblMsg = new Label
        {
            Location = new Point(18, 16),
            Size = new Size(504, 130),
            Text = message
        };
        Controls.Add(lblMsg);

        _statusLabel = new Label
        {
            Location = new Point(18, 154),
            Size = new Size(504, 34),
            ForeColor = SystemColors.GrayText,
            Text = "설치 경로: " + _installRoot
        };
        Controls.Add(_statusLabel);

        _btnProvision = new Button
        {
            Text = "런타임 재설치",
            Location = new Point(18, 204),
            Size = new Size(124, 34),
            Enabled = isRuntimeMissing && File.Exists(_updaterExe)
        };
        _btnProvision.Click += OnProvisionClick;

        _btnRollback = new Button
        {
            Text = string.IsNullOrEmpty(_backupVersion) ? "이전 버전 복구" : _backupVersion + " 복구",
            Location = new Point(150, 204),
            Size = new Size(124, 34),
            Enabled = !string.IsNullOrEmpty(_backupDir) && File.Exists(_updaterExe)
        };
        _btnRollback.Click += OnRollbackClick;

        _btnMaint = new Button
        {
            Text = "유지보수 관리자",
            Location = new Point(282, 204),
            Size = new Size(134, 34),
            Enabled = File.Exists(_updaterExe)
        };
        _btnMaint.Click += OnMaintenanceClick;

        _btnClose = new Button
        {
            Text = "닫기",
            Location = new Point(424, 204),
            Size = new Size(98, 34)
        };
        _btnClose.Click += delegate { Close(); };

        Controls.AddRange(new Control[] { _btnProvision, _btnRollback, _btnMaint, _btnClose });
    }

    private void OnProvisionClick(object sender, EventArgs e)
    {
        SetButtonsEnabled(false);
        _statusLabel.Text = ".NET 10 런타임을 다운로드 및 검증하고 있습니다... (잠시 기다려 주세요)";
        ThreadPool.QueueUserWorkItem(delegate
        {
            int code = -1;
            string err = null;
            try
            {
                var psi = new ProcessStartInfo(_updaterExe, "--provision-runtime --install-root \"" + _installRoot + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = _installRoot
                };
                using (var p = Process.Start(psi))
                {
                    if (p != null) { p.WaitForExit(); code = p.ExitCode; }
                }
            }
            catch (Exception ex) { err = ex.Message; }

            try
            {
                BeginInvoke((Action)delegate
                {
                    if (code == 0 && RuntimeManager.IsRuntimeInstalled(_installRoot))
                    {
                        RetryLaunchRequested = true;
                        Close();
                    }
                    else
                    {
                        _statusLabel.Text = "런타임 재설치 실패" + (string.IsNullOrEmpty(err) ? " (종료 코드 " + code + ")" : ": " + err);
                        SetButtonsEnabled(true);
                    }
                });
            }
            catch { }
        });
    }

    private void OnRollbackClick(object sender, EventArgs e)
    {
        if (string.IsNullOrEmpty(_backupDir)) return;
        try
        {
            string targetVer = UpdateCoordinator.NormalizeVersion(_backupVersion);
            string args = "--rollback --install-root \"" + _installRoot + "\" --backup-dir \"" + _backupDir + "\" --target-version \"" + targetVer + "\" --from-version \"" + EngineManager.DefaultAppVersion + "\" --parent-pid " + Process.GetCurrentProcess().Id;
            Process.Start(new ProcessStartInfo(_updaterExe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = _installRoot
            });
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "이전 버전 복구를 시작할 수 없습니다: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void OnMaintenanceClick(object sender, EventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(_updaterExe, "--maintenance --install-root \"" + _installRoot + "\"")
            {
                UseShellExecute = false,
                WorkingDirectory = _installRoot
            });
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "유지보수 관리자를 열 수 없습니다: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void SetButtonsEnabled(bool enabled)
    {
        _btnProvision.Enabled = enabled && File.Exists(_updaterExe);
        _btnRollback.Enabled = enabled && !string.IsNullOrEmpty(_backupDir) && File.Exists(_updaterExe);
        _btnMaint.Enabled = enabled && File.Exists(_updaterExe);
        _btnClose.Enabled = enabled;
    }
}
