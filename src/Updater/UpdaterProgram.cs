using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

internal static class UpdaterProgram
{
    [STAThread]
    internal static int Main(string[] args)
    {
        var opts = ParseArgs(args);
        string installRoot = GetOpt(opts, "--install-root");
        if (string.IsNullOrWhiteSpace(installRoot))
            installRoot = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        bool isRollback = opts.ContainsKey("--rollback");
        bool isRecover = opts.ContainsKey("--recover");
        bool isProvisionRuntime = opts.ContainsKey("--provision-runtime");
        bool isMaintenance = opts.ContainsKey("--maintenance") || opts.ContainsKey("--repair") || opts.ContainsKey("--diagnostics") || opts.ContainsKey("--storage");
        bool isUninstall = opts.ContainsKey("--uninstall");
        bool isUninstallExec = opts.ContainsKey("--uninstall-exec");
        bool silent = opts.ContainsKey("--silent");
        string regSubKey = opts.ContainsKey("--skip-registry") ? "SKIP" : GetOpt(opts, "--reg-subkey");

        if (isProvisionRuntime)
        {
            return RunProvisionRuntime(installRoot, opts);
        }

        if (isUninstall && !isUninstallExec)
        {
            // If running from inside installRoot, copy self to TEMP so installRoot\PDFMathTranslate-Updater.exe can be deleted cleanly
            string selfExe = Process.GetCurrentProcess().MainModule.FileName;
            string normRoot = Path.GetFullPath(installRoot).TrimEnd('\\') + "\\";
            if (selfExe.StartsWith(normRoot, StringComparison.OrdinalIgnoreCase))
            {
                string tempCopy = Path.Combine(Path.GetTempPath(), "pmt-uninstall-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".exe");
                File.Copy(selfExe, tempCopy, true);
                var forward = new List<string>(args);
                forward.Add("--uninstall-exec");
                var p = Process.Start(new ProcessStartInfo(tempCopy, string.Join(" ", forward.ConvertAll(a => a.Contains(" ") ? "\"" + a + "\"" : a).ToArray()))
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = Path.GetTempPath()
                });
                if (silent && p != null) { p.WaitForExit(); return p.ExitCode; }
                return 0;
            }
            isUninstallExec = true;
        }

        if (isUninstallExec && silent)
        {
            var uopts = new UninstallOptions
            {
                Mode = opts.ContainsKey("--remove-engine") ? UninstallMode.AppAndEngine : UninstallMode.AppOnly,
                RegistrySubKey = regSubKey == "SKIP" ? null : regSubKey,
                SkipRegistry = regSubKey == "SKIP"
            };
            var ures = UninstallManager.Execute(installRoot, uopts);
            Console.WriteLine(ures.Message);
            return ures.Success ? 0 : 1;
        }

        if (isMaintenance || isUninstallExec)
        {
            System.Windows.Forms.Application.EnableVisualStyles();
            System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);
            string tab = isUninstallExec ? "uninstall" : (opts.ContainsKey("--repair") ? "repair" : (opts.ContainsKey("--diagnostics") ? "diagnostics" : (opts.ContainsKey("--storage") ? "storage" : "overview")));
            using (var dlg = new MaintenanceDialog(installRoot, tab, null, regSubKey))
            {
                System.Windows.Forms.Application.Run(dlg);
            }
            return 0;
        }

        string stagingDir = GetOpt(opts, "--staging-dir");
        string backupDirArg = GetOpt(opts, "--backup-dir");
        string targetVersion = UpdateCoordinator.NormalizeVersion(GetOpt(opts, "--target-version"));
        string fromVersion = UpdateCoordinator.NormalizeVersion(GetOpt(opts, "--from-version"));
        int parentPid = 0;
        int.TryParse(GetOpt(opts, "--parent-pid"), out parentPid);
        bool explicitTimeout = opts.ContainsKey("--handshake-timeout");
        int handshakeTimeoutSec = 45;
        int parsedTimeout;
        if (int.TryParse(GetOpt(opts, "--handshake-timeout"), out parsedTimeout) && parsedTimeout > 0)
            handshakeTimeoutSec = parsedTimeout;
        bool noRelaunchOnRollback = opts.ContainsKey("--no-relaunch-on-rollback");

        if (string.IsNullOrWhiteSpace(installRoot))
        {
            Console.Error.WriteLine("Missing --install-root");
            return 2;
        }

        try
        {
            installRoot = Path.GetFullPath(installRoot).TrimEnd('\\');
            UpdateCoordinator.AssertValidInstallRoot(installRoot);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Invalid install root: " + ex.Message);
            return 2;
        }

        using (var updateLock = UpdateLock.TryAcquire(installRoot, 15000))
        {
            if (updateLock == null)
            {
                UpdateCoordinator.LogAppUpdate(installRoot, "Updater: 다른 업데이트 작업이 진행 중이므로 종료합니다.");
                return 3;
            }

            if (isRecover)
            {
                return RunIndependentRecovery(installRoot, parentPid, opts.ContainsKey("--relaunch"));
            }
            if (isRollback)
            {
                return RunManualRollback(installRoot, backupDirArg, targetVersion, fromVersion, parentPid, handshakeTimeoutSec, opts);
            }
            return RunUpdate(installRoot, stagingDir, targetVersion, fromVersion, parentPid, handshakeTimeoutSec, explicitTimeout, noRelaunchOnRollback, opts);
        }
    }

    private static int RunProvisionRuntime(string installRoot, Dictionary<string, string> opts)
    {
        try
        {
            installRoot = Path.GetFullPath(installRoot).TrimEnd('\\');
            string manifestPath = Path.Combine(installRoot, "engine-manifest.json");
            DotNetRuntimeSpec spec = RuntimeManager.LoadFromManifest(manifestPath);
            string localDir = GetOpt(opts, "--local-runtime-dir");
            bool allowLocalHttp = opts.ContainsKey("--allow-local-http");

            UpdateCoordinator.LogAppUpdate(installRoot, "Updater: 앱 전용 .NET " + spec.Version + " 런타임 설치/복구 시작");
            RuntimeProvisionResult res = RuntimeManager.ProvisionRuntime(
                installRoot,
                spec,
                string.IsNullOrWhiteSpace(localDir) ? null : localDir,
                delegate(string msg) { UpdateCoordinator.LogAppUpdate(installRoot, "Runtime: " + msg); },
                null,
                CancellationToken.None,
                allowLocalHttp);
            UpdateCoordinator.LogAppUpdate(installRoot, "Updater: .NET 런타임 준비 완료 (version=" + res.InstalledVersion + ", reused=" + res.ReusedExisting + ")");
            return 0;
        }
        catch (Exception ex)
        {
            UpdateCoordinator.LogAppUpdate(installRoot, "Updater: .NET 런타임 설치 실패: " + ex.Message);
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static int RunUpdate(
        string installRoot,
        string stagingDir,
        string targetVersion,
        string fromVersion,
        int parentPid,
        int handshakeTimeoutSec,
        bool explicitTimeout,
        bool noRelaunchOnRollback,
        Dictionary<string, string> opts)
    {
        if (string.IsNullOrWhiteSpace(stagingDir) || !Directory.Exists(stagingDir))
        {
            UpdateCoordinator.LogAppUpdate(installRoot, "Updater: 스테이징 폴더가 존재하지 않습니다: " + stagingDir);
            return 4;
        }
        stagingDir = Path.GetFullPath(stagingDir);
        UpdateCoordinator.AssertNotReparsePoint(stagingDir);

        string busyReason;
        if (!ActivityRegistry.EnsureIdle(installRoot, Path.Combine(installRoot, "userdata"), out busyReason))
        {
            UpdateCoordinator.LogAppUpdate(installRoot, "Updater: 활성 번역 작업이 감지되어 업데이트를 차단했습니다: " + busyReason);
            Console.Error.WriteLine(busyReason);
            return 5;
        }

        bool isV2Package = MigrationTransaction.IsV2Package(stagingDir);
        bool isMajorMigration = MigrationTransaction.IsMajorMigration(fromVersion, targetVersion);
        if (!explicitTimeout && isMajorMigration)
            handshakeTimeoutSec = 120;

        string backupDir = Path.Combine(UpdateCoordinator.GetAppBackupsRoot(installRoot), "v" + (string.IsNullOrEmpty(fromVersion) ? "prev" : fromVersion));
        bool replacementStarted = false;
        Process launchedNew = null;
        string handshakeFile = Path.Combine(installRoot, @"updates\app\handshake-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".txt");
        string activeAppDir = null;
        string runtimeVersion = "";

        try
        {
            UpdateCoordinator.LogAppUpdate(installRoot, "Updater 시작: v" + fromVersion + " -> v" + targetVersion + (isV2Package ? " (v2 패키지)" : " (v1 호환 패키지)"));

            // 1. Wait for parent Desktop / v2 App processes under installRoot to exit cleanly
            WaitForDesktopExit(installRoot, parentPid, 30000);

            // 2. v2 Preparing phase (BEFORE modifying ANY root files! v1.3.0 ignores State="Preparing")
            if (isV2Package)
            {
                UpdateCoordinator.WriteState(installRoot, new UpdateTransactionState
                {
                    State = "Preparing",
                    Phase = "VerifyAndProvisionRuntime",
                    FromVersion = fromVersion,
                    ToVersion = targetVersion,
                    BackupDir = backupDir,
                    StagingDir = stagingDir,
                    HandshakeFile = handshakeFile
                });

                string manifestPath = Path.Combine(stagingDir, PackageManifest.ManifestFileName);
                if (File.Exists(manifestPath))
                {
                    string pkgErr;
                    if (!PackageManifest.VerifyDirectory(stagingDir, out pkgErr))
                        throw new InvalidOperationException("스테이징된 v2 패키지 무결성 검증 실패: " + pkgErr);
                }

                activeAppDir = MigrationTransaction.ResolveStagedAppSubdir(stagingDir, targetVersion);
                if (string.IsNullOrEmpty(activeAppDir))
                    throw new InvalidOperationException("스테이징된 v2 패키지에서 app/<version>/PDFMathTranslate.App.exe를 찾을 수 없습니다.");

                string stagedManifest = Path.Combine(stagingDir, "engine-manifest.json");
                DotNetRuntimeSpec runtimeSpec = RuntimeManager.LoadFromManifest(stagedManifest);
                string localRuntimeDir = GetOpt(opts, "--local-runtime-dir");
                bool allowLocalHttp = opts.ContainsKey("--allow-local-http");

                RuntimeProvisionResult rtRes = RuntimeManager.ProvisionRuntime(
                    installRoot,
                    runtimeSpec,
                    string.IsNullOrWhiteSpace(localRuntimeDir) ? null : localRuntimeDir,
                    delegate(string msg) { UpdateCoordinator.LogAppUpdate(installRoot, "Runtime: " + msg); },
                    null,
                    CancellationToken.None,
                    allowLocalHttp);
                runtimeVersion = rtRes.InstalledVersion ?? runtimeSpec.Version;
            }

            // 3. Back up current explicit app files + desktop-install.json (NEVER touch runtime/, logs/, WebView2/, userdata/)
            CreateAppBackup(installRoot, backupDir);
            if (isMajorMigration)
                MigrationTransaction.MarkProtectedMigrationBackup(backupDir, fromVersion, targetVersion);
            UpdateCoordinator.LogAppUpdate(installRoot, "기존 앱 백업 완료: " + backupDir);

            // 4. Persist Replacing transaction state BEFORE touching any installed root files
            UpdateCoordinator.WriteState(installRoot, new UpdateTransactionState
            {
                State = "Replacing",
                Phase = "CopyingAppFiles",
                FromVersion = fromVersion,
                ToVersion = targetVersion,
                BackupDir = backupDir,
                MigrationBackup = isMajorMigration ? backupDir : "",
                StagingDir = stagingDir,
                HandshakeFile = handshakeFile
            });
            replacementStarted = true;

            // 5. Copy v2 app/<targetVersion> tree first (if v2 package)
            if (isV2Package)
            {
                MigrationTransaction.InstallAppTreeAtomic(stagingDir, installRoot, activeAppDir);
            }

            // 6. Replace root allow-listed explicit app files (write PDFMathTranslate-Desktop.exe LAST!)
            foreach (var name in UpdateCoordinator.ExplicitAppFiles)
            {
                if (string.Equals(name, "PDFMathTranslate-Desktop.exe", StringComparison.OrdinalIgnoreCase)) continue;
                string src = Path.Combine(stagingDir, name);
                if (File.Exists(src))
                {
                    UpdateCoordinator.CopyFileWithRetry(src, Path.Combine(installRoot, name));
                }
            }
            string desktopSrc = Path.Combine(stagingDir, "PDFMathTranslate-Desktop.exe");
            if (File.Exists(desktopSrc))
            {
                UpdateCoordinator.CopyFileWithRetry(desktopSrc, Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe"));
            }

            // 7. Update desktop-install.json preserving engine metadata (format 3 for v2, format 2 for v1)
            string previousAppDir = ReadReceiptField(installRoot, "activeAppDir");
            if (isV2Package)
            {
                UpdateCoordinator.UpdateReceiptAppVersionV2(installRoot, targetVersion, fromVersion, activeAppDir, previousAppDir, runtimeVersion);
            }
            else
            {
                UpdateCoordinator.UpdateReceiptAppVersion(installRoot, targetVersion, fromVersion);
            }

            // 8. Launch new Desktop EXE with handshake verification
            if (File.Exists(handshakeFile)) File.Delete(handshakeFile);
            UpdateCoordinator.WriteState(installRoot, new UpdateTransactionState
            {
                State = "Verifying",
                Phase = "Handshake",
                FromVersion = fromVersion,
                ToVersion = targetVersion,
                BackupDir = backupDir,
                MigrationBackup = isMajorMigration ? backupDir : "",
                StagingDir = stagingDir,
                HandshakeFile = handshakeFile
            });

            string newExe = Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe");
            string launchArgs = "--verify-update \"" + handshakeFile + "\"";
            if (opts.ContainsKey("--verify-update-exit"))
                launchArgs += " --verify-update-exit";
            launchedNew = Process.Start(new ProcessStartInfo(newExe, launchArgs)
            {
                UseShellExecute = false,
                WorkingDirectory = installRoot
            });

            // 9. Wait for real startup handshake ("OK|<targetVersion>")
            bool verified = WaitForHandshake(launchedNew, handshakeFile, targetVersion, handshakeTimeoutSec * 1000);
            if (!verified)
                throw new InvalidOperationException("신규 앱(v" + targetVersion + ")이 제한 시간 내에 정상 초기화 핸드셰이크를 완료하지 못했습니다.");

            // 10. Commit transaction, update Windows Installed Apps registration, and clean up staging & old backups
            if (!opts.ContainsKey("--skip-registry"))
            {
                try { InstallRegistry.Register(installRoot, targetVersion, GetOpt(opts, "--reg-subkey")); } catch { }
            }
            UpdateCoordinator.WriteState(installRoot, new UpdateTransactionState
            {
                State = "Committed",
                Phase = "Completed",
                FromVersion = fromVersion,
                ToVersion = targetVersion,
                BackupDir = backupDir,
                MigrationBackup = isMajorMigration ? backupDir : "",
                StagingDir = "",
                HandshakeFile = ""
            });
            TryDeleteFile(handshakeFile);
            SafeDeleteStagingParent(installRoot, stagingDir);
            PruneOldAppBackups(installRoot, backupDir);
            if (isV2Package)
            {
                MigrationTransaction.PruneOldAppVersions(installRoot, activeAppDir, previousAppDir);
            }
            UpdateCoordinator.LogAppUpdate(installRoot, "앱 자체 업데이트 성공 확정: v" + targetVersion);
            return 0;
        }
        catch (Exception ex)
        {
            UpdateCoordinator.LogAppUpdate(installRoot, "Updater 오류: " + ex.Message);
            if (replacementStarted)
            {
                try
                {
                    if (launchedNew != null && !launchedNew.HasExited)
                    {
                        try { launchedNew.Kill(); launchedNew.WaitForExit(5000); } catch { }
                    }
                    KillInstalledAppProcesses(installRoot);
                    RestoreAppBackup(installRoot, backupDir);
                    UpdateCoordinator.WriteState(installRoot, new UpdateTransactionState
                    {
                        State = "RolledBack",
                        Phase = "AutoRollback",
                        FromVersion = fromVersion,
                        ToVersion = targetVersion,
                        BackupDir = backupDir,
                        ErrorMessage = ex.Message
                    });
                    UpdateCoordinator.LogAppUpdate(installRoot, "자동 롤백 완료: v" + fromVersion + " 복구됨.");
                    if (!noRelaunchOnRollback)
                    {
                        string prevExe = Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe");
                        if (File.Exists(prevExe))
                        {
                            Process.Start(new ProcessStartInfo(prevExe) { UseShellExecute = false, WorkingDirectory = installRoot });
                        }
                    }
                }
                catch (Exception rbEx)
                {
                    UpdateCoordinator.WriteState(installRoot, new UpdateTransactionState
                    {
                        State = "Failed",
                        Phase = "RollbackFailed",
                        FromVersion = fromVersion,
                        ToVersion = targetVersion,
                        BackupDir = backupDir,
                        ErrorMessage = "업데이트 실패(" + ex.Message + ") 후 롤백도 실패(" + rbEx.Message + "). 백업 위치: " + backupDir
                    });
                    UpdateCoordinator.LogAppUpdate(installRoot, "자동 롤백 실패: " + rbEx.Message);
                }
            }
            else
            {
                // Failure happened in Preparing (before touching any root files): preserve existing installation untouched!
                UpdateCoordinator.WriteState(installRoot, new UpdateTransactionState
                {
                    State = "Failed",
                    Phase = "PreparingFailed",
                    FromVersion = fromVersion,
                    ToVersion = targetVersion,
                    BackupDir = backupDir,
                    ErrorMessage = ex.Message
                });
                if (!noRelaunchOnRollback)
                {
                    string prevExe = Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe");
                    if (File.Exists(prevExe))
                    {
                        try { Process.Start(new ProcessStartInfo(prevExe) { UseShellExecute = false, WorkingDirectory = installRoot }); } catch { }
                    }
                }
            }
            TryDeleteFile(handshakeFile);
            return 1;
        }
    }

    private static int RunManualRollback(
        string installRoot,
        string backupDir,
        string targetVersion,
        string fromVersion,
        int parentPid,
        int handshakeTimeoutSec,
        Dictionary<string, string> opts)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(backupDir) || !Directory.Exists(backupDir))
                throw new InvalidOperationException("백업 폴더를 찾을 수 없습니다: " + backupDir);
            backupDir = Path.GetFullPath(backupDir);
            UpdateCoordinator.AssertNotReparsePoint(backupDir);

            string busyReason;
            if (!ActivityRegistry.EnsureIdle(installRoot, Path.Combine(installRoot, "userdata"), out busyReason))
                throw new InvalidOperationException("활성 번역 작업이 진행 중이어서 롤백할 수 없습니다: " + busyReason);

            UpdateCoordinator.LogAppUpdate(installRoot, "수동 롤백 시작: v" + fromVersion + " -> v" + targetVersion);
            WaitForDesktopExit(installRoot, parentPid, 30000);
            RestoreAppBackup(installRoot, backupDir);

            string handshakeFile = Path.Combine(installRoot, @"updates\app\handshake-rb-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".txt");
            string exe = Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe");
            string launchArgs = "--verify-update \"" + handshakeFile + "\"";
            if (opts.ContainsKey("--verify-update-exit"))
                launchArgs += " --verify-update-exit";
            var proc = Process.Start(new ProcessStartInfo(exe, launchArgs)
            {
                UseShellExecute = false,
                WorkingDirectory = installRoot
            });
            WaitForHandshake(proc, handshakeFile, targetVersion, handshakeTimeoutSec * 1000);
            TryDeleteFile(handshakeFile);

            if (!opts.ContainsKey("--skip-registry"))
            {
                try { InstallRegistry.Register(installRoot, targetVersion, GetOpt(opts, "--reg-subkey")); } catch { }
            }

            UpdateCoordinator.WriteState(installRoot, new UpdateTransactionState
            {
                State = "RolledBack",
                Phase = "ManualRollback",
                FromVersion = fromVersion,
                ToVersion = targetVersion,
                BackupDir = backupDir,
                ErrorMessage = "사용자 요청으로 이전 버전(v" + targetVersion + ")을 복구했습니다."
            });
            UpdateCoordinator.LogAppUpdate(installRoot, "수동 롤백 완료: v" + targetVersion);
            return 0;
        }
        catch (Exception ex)
        {
            UpdateCoordinator.LogAppUpdate(installRoot, "수동 롤백 실패: " + ex.Message);
            return 1;
        }
    }

    private static void WaitForDesktopExit(string installRoot, int parentPid, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        if (parentPid > 0)
        {
            try
            {
                using (var p = Process.GetProcessById(parentPid))
                {
                    if (!p.WaitForExit(timeoutMs))
                        throw new TimeoutException("기존 데스크톱 앱(PID " + parentPid + ")이 제한 시간 내에 종료되지 않았습니다.");
                }
            }
            catch (ArgumentException) { /* Already exited */ }
        }

        string rootPrefix = Path.GetFullPath(installRoot).TrimEnd('\\') + "\\";
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            bool anyRunning = false;
            foreach (string procName in new[] { "PDFMathTranslate-Desktop", "PDFMathTranslate.App" })
            {
                foreach (var p in Process.GetProcessesByName(procName))
                {
                    using (p)
                    {
                        try
                        {
                            if (!p.HasExited && p.MainModule != null &&
                                p.MainModule.FileName.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                                anyRunning = true;
                        }
                        catch { }
                    }
                }
            }
            if (!anyRunning)
            {
                Thread.Sleep(250);
                return;
            }
            Thread.Sleep(200);
        }
        throw new TimeoutException("설치 경로의 데스크톱 앱 프로세스가 아직 실행 중입니다.");
    }

    private static void KillInstalledAppProcesses(string installRoot)
    {
        string rootPrefix = Path.GetFullPath(installRoot).TrimEnd('\\') + "\\";
        foreach (string procName in new[] { "PDFMathTranslate-Desktop", "PDFMathTranslate.App" })
        {
            foreach (var p in Process.GetProcessesByName(procName))
            {
                using (p)
                {
                    try
                    {
                        if (!p.HasExited && p.MainModule != null &&
                            p.MainModule.FileName.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                        {
                            p.Kill();
                            p.WaitForExit(3000);
                        }
                    }
                    catch { }
                }
            }
        }
    }

    private static int RunIndependentRecovery(string installRoot, int parentPid, bool relaunch)
    {
        try
        {
            UpdateCoordinator.LogAppUpdate(installRoot, "독립 복구(--recover) 시작");
            WaitForDesktopExit(installRoot, parentPid, 15000);
            var state = UpdateCoordinator.ReadState(installRoot);
            string backupDir = (state != null && !string.IsNullOrEmpty(state.BackupDir) && Directory.Exists(state.BackupDir))
                ? state.BackupDir
                : FindLatestAppBackup(installRoot);
            if (string.IsNullOrEmpty(backupDir) || !Directory.Exists(backupDir))
                throw new InvalidOperationException("복구에 사용할 백업 폴더를 찾을 수 없습니다.");

            string fromVer = (state != null && !string.IsNullOrEmpty(state.FromVersion))
                ? state.FromVersion
                : UpdateCoordinator.NormalizeVersion(Path.GetFileName(backupDir));
            RestoreAppBackup(installRoot, backupDir);
            UpdateCoordinator.WriteState(installRoot, new UpdateTransactionState
            {
                State = "RolledBack",
                Phase = "IndependentRecover",
                FromVersion = fromVer,
                ToVersion = state != null ? state.ToVersion : "",
                BackupDir = backupDir,
                ErrorMessage = "독립 복구(--recover)를 통해 백업(v" + fromVer + ")에서 앱 파일을 복구했습니다."
            });
            UpdateCoordinator.LogAppUpdate(installRoot, "독립 복구(--recover) 완료: " + backupDir);

            if (relaunch)
            {
                string restoredExe = Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe");
                if (File.Exists(restoredExe))
                {
                    var psi = new ProcessStartInfo(restoredExe)
                    {
                        UseShellExecute = false,
                        WorkingDirectory = installRoot
                    };
                    psi.EnvironmentVariables["PMT_LAUNCHER_RECOVERED"] = "1";
                    Process.Start(psi);
                }
            }
            return 0;
        }
        catch (Exception ex)
        {
            UpdateCoordinator.LogAppUpdate(installRoot, "독립 복구(--recover) 실패: " + ex.Message);
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static string FindLatestAppBackup(string installRoot)
    {
        string backupsRoot = UpdateCoordinator.GetAppBackupsRoot(installRoot);
        if (!Directory.Exists(backupsRoot)) return null;
        UpdateCoordinator.AssertNotReparsePoint(backupsRoot);
        string best = null;
        DateTime bestTime = DateTime.MinValue;
        foreach (var dir in Directory.GetDirectories(backupsRoot))
        {
            if (!File.Exists(Path.Combine(dir, "PDFMathTranslate-Desktop.exe"))) continue;
            DateTime t = Directory.GetLastWriteTimeUtc(dir);
            if (t > bestTime) { bestTime = t; best = dir; }
        }
        return best;
    }

    private static void CreateAppBackup(string installRoot, string backupDir)
    {
        string backupsRoot = UpdateCoordinator.GetAppBackupsRoot(installRoot);
        Directory.CreateDirectory(backupsRoot);
        UpdateCoordinator.AssertNotReparsePoint(backupsRoot);
        UpdateCoordinator.AssertNotReparsePoint(backupDir);
        if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true);
        Directory.CreateDirectory(backupDir);
        foreach (var name in UpdateCoordinator.ExplicitAppFiles)
        {
            string src = Path.Combine(installRoot, name);
            if (File.Exists(src)) UpdateCoordinator.CopyFileWithRetry(src, Path.Combine(backupDir, name));
        }
        string receipt = Path.Combine(installRoot, "desktop-install.json");
        if (File.Exists(receipt)) UpdateCoordinator.CopyFileWithRetry(receipt, Path.Combine(backupDir, "desktop-install.json"));
    }

    private static void RestoreAppBackup(string installRoot, string backupDir)
    {
        UpdateCoordinator.AssertNotReparsePoint(UpdateCoordinator.GetAppBackupsRoot(installRoot));
        UpdateCoordinator.AssertNotReparsePoint(backupDir);
        if (!Directory.Exists(backupDir))
            throw new InvalidOperationException("복구할 백업 폴더가 없습니다: " + backupDir);
        foreach (var name in UpdateCoordinator.ExplicitAppFiles)
        {
            string src = Path.Combine(backupDir, name);
            if (File.Exists(src)) UpdateCoordinator.CopyFileWithRetry(src, Path.Combine(installRoot, name));
        }
        string receipt = Path.Combine(backupDir, "desktop-install.json");
        if (File.Exists(receipt)) UpdateCoordinator.CopyFileWithRetry(receipt, Path.Combine(installRoot, "desktop-install.json"));
    }

    private static string ReadReceiptField(string installRoot, string key)
    {
        try
        {
            string receiptPath = Path.Combine(installRoot, "desktop-install.json");
            if (!File.Exists(receiptPath)) return "";
            var dict = JsonCompat.DeserializeDictionary(File.ReadAllText(receiptPath, Encoding.UTF8));
            object v;
            if (dict != null && dict.TryGetValue(key, out v) && v != null)
                return Convert.ToString(v);
        }
        catch { }
        return "";
    }

    private static bool WaitForHandshake(Process proc, string handshakeFile, string expectedVersion, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (File.Exists(handshakeFile))
            {
                try
                {
                    string text = File.ReadAllText(handshakeFile, Encoding.UTF8).Trim();
                    if (text.StartsWith("OK|", StringComparison.Ordinal))
                    {
                        string reported = text.Substring(3).Trim();
                        if (string.IsNullOrEmpty(expectedVersion) || UpdateCoordinator.CompareSemver(reported, expectedVersion) == 0)
                            return true;
                        return false;
                    }
                    if (text.StartsWith("FAIL|", StringComparison.Ordinal))
                        return false;
                }
                catch (IOException) { }
            }
            if (proc != null && proc.HasExited)
            {
                if (File.Exists(handshakeFile))
                {
                    try
                    {
                        string text = File.ReadAllText(handshakeFile, Encoding.UTF8).Trim();
                        if (text.StartsWith("OK|", StringComparison.Ordinal))
                        {
                            string reported = text.Substring(3).Trim();
                            return string.IsNullOrEmpty(expectedVersion) || UpdateCoordinator.CompareSemver(reported, expectedVersion) == 0;
                        }
                    }
                    catch { }
                }
                return false;
            }
            Thread.Sleep(200);
        }
        return false;
    }

    private static void SafeDeleteStagingParent(string installRoot, string stagingDir)
    {
        try
        {
            string allowedBase = Path.GetFullPath(Path.Combine(installRoot, @"updates\app\staging")).TrimEnd('\\') + "\\";
            string parent = Path.GetDirectoryName(Path.GetFullPath(stagingDir));
            if (!string.IsNullOrEmpty(parent) && (parent + "\\").StartsWith(allowedBase, StringComparison.OrdinalIgnoreCase))
            {
                if (Directory.Exists(parent)) Directory.Delete(parent, true);
            }
        }
        catch { }
    }

    private static void PruneOldAppBackups(string installRoot, string keepBackupDir)
    {
        try
        {
            string backupsRoot = UpdateCoordinator.GetAppBackupsRoot(installRoot);
            if (!Directory.Exists(backupsRoot)) return;
            string keepFull = Path.GetFullPath(keepBackupDir).TrimEnd('\\');
            foreach (var dir in Directory.GetDirectories(backupsRoot))
            {
                string full = Path.GetFullPath(dir).TrimEnd('\\');
                if (string.Equals(full, keepFull, StringComparison.OrdinalIgnoreCase)) continue;
                // Never delete protected major-migration rollback backup (e.g. v1.3.0)
                if (MigrationTransaction.IsProtectedMigrationBackup(full)) continue;
                try { Directory.Delete(full, true); } catch { }
            }
        }
        catch { }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path); } catch { }
    }

    private static Dictionary<string, string> ParseArgs(string[] args)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (a.StartsWith("--"))
            {
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--"))
                {
                    map[a] = args[i + 1];
                    i++;
                }
                else
                {
                    map[a] = "true";
                }
            }
        }
        return map;
    }

    private static string GetOpt(Dictionary<string, string> map, string key)
    {
        string v;
        return map.TryGetValue(key, out v) ? v : "";
    }
}
