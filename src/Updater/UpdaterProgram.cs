using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

internal static class UpdaterProgram
{
    private static string _diagInstallRoot = "";

    [STAThread]
    internal static int Main(string[] args)
    {
        int selfPid = 0;
        try { selfPid = Process.GetCurrentProcess().Id; } catch { }

        AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e)
        {
            string detail = e.ExceptionObject != null ? e.ExceptionObject.ToString() : "Unknown unhandled exception";
            LogDiag(_diagInstallRoot, selfPid, "Updater 치명적 미처리 예외 (isTerminating=" + e.IsTerminating + "): " + detail);
        };

        string rawCmd = "";
        try { rawCmd = Environment.CommandLine ?? ""; } catch { }

        bool recoveredTrailingSlash;
        var opts = ParseArgsWithV130Compat(args, rawCmd, out recoveredTrailingSlash);

        string installRoot = GetOpt(opts, "--install-root");
        if (string.IsNullOrWhiteSpace(installRoot))
            installRoot = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        string safeInstallRootForDiag = TryNormalizeExistingDir(installRoot);
        _diagInstallRoot = safeInstallRootForDiag;

        int parentPid = 0;
        int.TryParse(GetOpt(opts, "--parent-pid"), out parentPid);

        string cwd = "";
        try { cwd = Environment.CurrentDirectory; } catch { }

        LogDiag(_diagInstallRoot, selfPid,
            "Updater 진입: pid=" + selfPid +
            ", parentPid=" + parentPid +
            ", cwd=" + cwd +
            ", recoveredTrailingSlash=" + recoveredTrailingSlash +
            ", rawCmd=" + rawCmd);

        bool isRollback = opts.ContainsKey("--rollback");
        bool isRecover = opts.ContainsKey("--recover");
        bool isProvisionRuntime = opts.ContainsKey("--provision-runtime");
        bool isMaintenance = opts.ContainsKey("--maintenance") || opts.ContainsKey("--repair") || opts.ContainsKey("--diagnostics") || opts.ContainsKey("--storage");
        bool isUninstall = opts.ContainsKey("--uninstall");
        bool isUninstallExec = opts.ContainsKey("--uninstall-exec");
        bool silent = opts.ContainsKey("--silent");
        string regSubKey = ShouldSkipRegistry(opts) ? "SKIP" : ResolveRegSubKey(opts);

        if (isProvisionRuntime)
        {
            return RunProvisionRuntime(installRoot, opts, selfPid);
        }

        if (isUninstall && !isUninstallExec)
        {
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
        bool explicitTimeout = opts.ContainsKey("--handshake-timeout");
        int handshakeTimeoutSec = 45;
        int parsedTimeout;
        if (int.TryParse(GetOpt(opts, "--handshake-timeout"), out parsedTimeout) && parsedTimeout > 0)
            handshakeTimeoutSec = parsedTimeout;
        int waitParentTimeoutSec = 45;
        int parsedParentTimeout;
        if (int.TryParse(GetOpt(opts, "--wait-parent-timeout"), out parsedParentTimeout) && parsedParentTimeout > 0)
            waitParentTimeoutSec = parsedParentTimeout;
        bool noRelaunchOnRollback = opts.ContainsKey("--no-relaunch-on-rollback");

        if (string.IsNullOrWhiteSpace(installRoot))
        {
            LogDiag(_diagInstallRoot, selfPid, "Updater 종료(code=2): --install-root 인자가 비어 있습니다.");
            Console.Error.WriteLine("Missing --install-root");
            return 2;
        }

        try
        {
            installRoot = Path.GetFullPath(installRoot).TrimEnd('\\');
            _diagInstallRoot = installRoot;
            UpdateCoordinator.AssertValidInstallRoot(installRoot);
        }
        catch (Exception ex)
        {
            LogDiag(_diagInstallRoot, selfPid, "Updater 종료(code=2): 설치 경로 검증 실패 (" + installRoot + "): " + ex.Message);
            Console.Error.WriteLine("Invalid install root: " + ex.Message);
            return 2;
        }

        using (var updateLock = UpdateLock.TryAcquire(installRoot, 15000))
        {
            if (updateLock == null)
            {
                LogDiag(installRoot, selfPid, "Updater 종료(code=3): 다른 업데이트 작업이 진행 중(UpdateLock 점유)이므로 종료합니다.");
                return 3;
            }

            if (isRecover)
            {
                return RunIndependentRecovery(installRoot, parentPid, opts.ContainsKey("--relaunch"), selfPid);
            }
            if (isRollback)
            {
                return RunManualRollback(installRoot, backupDirArg, targetVersion, fromVersion, parentPid, handshakeTimeoutSec, waitParentTimeoutSec, opts, selfPid);
            }
            return RunUpdate(installRoot, stagingDir, targetVersion, fromVersion, parentPid, handshakeTimeoutSec, explicitTimeout, waitParentTimeoutSec, noRelaunchOnRollback, opts, selfPid);
        }
    }

    private static int RunProvisionRuntime(string installRoot, Dictionary<string, string> opts, int selfPid)
    {
        try
        {
            installRoot = Path.GetFullPath(installRoot).TrimEnd('\\');
            _diagInstallRoot = installRoot;
            string manifestPath = Path.Combine(installRoot, "engine-manifest.json");
            DotNetRuntimeSpec spec = RuntimeManager.LoadFromManifest(manifestPath);
            string localDir = GetOpt(opts, "--local-runtime-dir");
            bool allowLocalHttp = opts.ContainsKey("--allow-local-http");

            LogDiag(installRoot, selfPid, "Updater: 앱 전용 .NET " + spec.Version + " 런타임 설치/복구 시작");
            RuntimeProvisionResult res = RuntimeManager.ProvisionRuntime(
                installRoot,
                spec,
                string.IsNullOrWhiteSpace(localDir) ? null : localDir,
                delegate(string msg) { LogDiag(installRoot, selfPid, "Runtime: " + msg); },
                null,
                CancellationToken.None,
                allowLocalHttp);
            LogDiag(installRoot, selfPid, "Updater: .NET 런타임 준비 완료 (version=" + res.InstalledVersion + ", reused=" + res.ReusedExisting + ")");
            return 0;
        }
        catch (Exception ex)
        {
            LogDiag(installRoot, selfPid, "Updater 종료(code=1): .NET 런타임 설치 실패: " + ex.Message);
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
        int waitParentTimeoutSec,
        bool noRelaunchOnRollback,
        Dictionary<string, string> opts,
        int selfPid)
    {
        if (string.IsNullOrWhiteSpace(stagingDir) || !Directory.Exists(stagingDir))
        {
            LogDiag(installRoot, selfPid, "Updater 종료(code=4): 스테이징 폴더가 존재하지 않습니다: " + stagingDir);
            return 4;
        }
        stagingDir = Path.GetFullPath(stagingDir);
        UpdateCoordinator.AssertNotReparsePoint(stagingDir);

        string busyReason;
        if (!ActivityRegistry.EnsureIdle(installRoot, Path.Combine(installRoot, "userdata"), out busyReason))
        {
            LogDiag(installRoot, selfPid, "Updater 종료(code=5): 활성 번역 작업이 감지되어 업데이트를 차단했습니다: " + busyReason);
            Console.Error.WriteLine(busyReason);
            return 5;
        }

        bool isV2Package = MigrationTransaction.IsV2Package(stagingDir);
        bool isMajorMigration = MigrationTransaction.IsMajorMigration(fromVersion, targetVersion);
        if (!explicitTimeout && isMajorMigration)
            handshakeTimeoutSec = 120;

        string backupDir = Path.Combine(UpdateCoordinator.GetAppBackupsRoot(installRoot), "v" + (string.IsNullOrEmpty(fromVersion) ? "prev" : fromVersion));
        bool replacementStarted = false;
        bool parentExitTimedOut = false;
        Process launchedNew = null;
        string handshakeFile = Path.Combine(installRoot, @"updates\app\handshake-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".txt");
        string activeAppDir = null;
        string runtimeVersion = "";

        try
        {
            LogDiag(installRoot, selfPid, "Updater 시작: v" + fromVersion + " -> v" + targetVersion + (isV2Package ? " (v2 패키지)" : " (v1 호환 패키지)"));

            // 1. Wait for parent Desktop / v2 App processes under installRoot to exit cleanly
            try
            {
                WaitForDesktopExit(installRoot, parentPid, waitParentTimeoutSec * 1000, selfPid, fromVersion, "초기 종료 대기");
            }
            catch (TimeoutException)
            {
                parentExitTimedOut = true;
                throw;
            }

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
                    delegate(string msg) { LogDiag(installRoot, selfPid, "Runtime: " + msg); },
                    null,
                    CancellationToken.None,
                    allowLocalHttp);
                runtimeVersion = rtRes.InstalledVersion ?? runtimeSpec.Version;
            }

            // 3. Back up current explicit app files + desktop-install.json (NEVER touch runtime/, logs/, WebView2/, userdata/)
            CreateAppBackup(installRoot, backupDir);
            if (isMajorMigration)
                MigrationTransaction.MarkProtectedMigrationBackup(backupDir, fromVersion, targetVersion);
            LogDiag(installRoot, selfPid, "기존 앱 백업 완료: " + backupDir);

            // 3b. Re-verify no Desktop/App process started under installRoot during Preparing (e.g. runtime download)
            //     BEFORE setting replacementStarted=true or modifying any root files.
            try
            {
                WaitForDesktopExit(installRoot, 0, waitParentTimeoutSec * 1000, selfPid, fromVersion, "파일 교체 직전");
            }
            catch (TimeoutException)
            {
                parentExitTimedOut = true;
                throw;
            }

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
                    string dst = Path.Combine(installRoot, name);
                    if (FilesHaveIdenticalContent(src, dst))
                    {
                        LogDiag(installRoot, selfPid, "동일 루트 파일 유지(SHA-256 일치): " + name);
                        continue;
                    }
                    CopyRootFileWithDiagnostics(installRoot, selfPid, src, dst);
                }
            }
            string desktopSrc = Path.Combine(stagingDir, "PDFMathTranslate-Desktop.exe");
            if (File.Exists(desktopSrc))
            {
                string desktopDst = Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe");
                if (FilesHaveIdenticalContent(desktopSrc, desktopDst))
                {
                    LogDiag(installRoot, selfPid, "동일 루트 파일 유지(SHA-256 일치): PDFMathTranslate-Desktop.exe");
                }
                else
                {
                    CopyRootFileWithDiagnostics(installRoot, selfPid, desktopSrc, desktopDst);
                }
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
            if (!ShouldSkipRegistry(opts))
            {
                try { InstallRegistry.Register(installRoot, targetVersion, ResolveRegSubKey(opts)); } catch { }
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
            LogDiag(installRoot, selfPid, "앱 자체 업데이트 성공 확정: v" + targetVersion);
            return 0;
        }
        catch (Exception ex)
        {
            LogDiag(installRoot, selfPid, "Updater 오류: " + ex.Message);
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
                    LogDiag(installRoot, selfPid, "자동 롤백 완료: v" + fromVersion + " 복구됨.");
                    if (!noRelaunchOnRollback)
                    {
                        string prevExe = Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe");
                        if (File.Exists(prevExe))
                        {
                            LogDiag(installRoot, selfPid, "자동 롤백 후 이전 버전 재실행: " + prevExe);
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
                    LogDiag(installRoot, selfPid, "자동 롤백 실패: " + rbEx.Message);
                }
            }
            else
            {
                // Failure happened before touching any root files (WaitParentExitTimeout or PreparingFailed):
                // preserve existing installation 100% untouched!
                string failPhase = parentExitTimedOut ? "ParentExitTimeout" : "PreparingFailed";
                UpdateCoordinator.WriteState(installRoot, new UpdateTransactionState
                {
                    State = "Failed",
                    Phase = failPhase,
                    FromVersion = fromVersion,
                    ToVersion = targetVersion,
                    BackupDir = backupDir,
                    ErrorMessage = ex.Message
                });
                if (!noRelaunchOnRollback)
                {
                    if (IsAnyInstalledDesktopRunning(installRoot))
                    {
                        LogDiag(installRoot, selfPid, "기존 데스크톱 앱 프로세스가 아직 실행 중이므로 중복 재실행을 생략하고 기존 설치본을 유지한 채 종료합니다.");
                    }
                    else
                    {
                        string prevExe = Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe");
                        if (File.Exists(prevExe))
                        {
                            LogDiag(installRoot, selfPid, "업데이트 중단(" + failPhase + ") 후 이전 버전 재실행: " + prevExe);
                            try { Process.Start(new ProcessStartInfo(prevExe) { UseShellExecute = false, WorkingDirectory = installRoot }); } catch { }
                        }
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
        int waitParentTimeoutSec,
        Dictionary<string, string> opts,
        int selfPid)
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

            LogDiag(installRoot, selfPid, "수동 롤백 시작: v" + fromVersion + " -> v" + targetVersion);
            WaitForDesktopExit(installRoot, parentPid, waitParentTimeoutSec * 1000, selfPid, fromVersion, "수동 롤백 직전");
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

            if (!ShouldSkipRegistry(opts))
            {
                try { InstallRegistry.Register(installRoot, targetVersion, ResolveRegSubKey(opts)); } catch { }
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
            LogDiag(installRoot, selfPid, "수동 롤백 완료: v" + targetVersion);
            return 0;
        }
        catch (Exception ex)
        {
            LogDiag(installRoot, selfPid, "수동 롤백 실패: " + ex.Message);
            return 1;
        }
    }

    private static void WaitForDesktopExit(string installRoot, int parentPid, int timeoutMs, int selfPid, string fromVersion, string stageLabel)
    {
        var sw = Stopwatch.StartNew();
        long nextHeartbeatMs = 10000;
        bool isV1xUpgrade = !string.IsNullOrEmpty(fromVersion) && UpdateCoordinator.CompareSemver(fromVersion, "2.0.0") < 0;
        var dismissedDialogs = new HashSet<IntPtr>();
        var closeSentDialogs = new HashSet<IntPtr>();

        if (parentPid > 0)
        {
            try
            {
                using (var p = Process.GetProcessById(parentPid))
                {
                    if (!p.HasExited)
                    {
                        LogDiag(installRoot, selfPid, "부모 데스크톱 앱 종료 대기 중(" + stageLabel + "): PID=" + parentPid + " (최대 " + (timeoutMs / 1000) + "초)");
                        while (!p.WaitForExit(500))
                        {
                            if (isV1xUpgrade && sw.ElapsedMilliseconds >= 1500 && IsProcessUnderInstallRoot(p, installRoot))
                            {
                                TryDismissKnownV130DisposeErrorDialog(installRoot, selfPid, parentPid, dismissedDialogs, closeSentDialogs);
                            }
                            if (sw.ElapsedMilliseconds >= timeoutMs)
                                throw new TimeoutException("기존 데스크톱 앱(PID " + parentPid + ")이 제한 시간(" + (timeoutMs / 1000) + "초) 내에 종료되지 않았습니다.");
                            if (sw.ElapsedMilliseconds >= nextHeartbeatMs)
                            {
                                LogDiag(installRoot, selfPid, "부모 앱(PID=" + parentPid + ") 종료 대기 계속 중(" + stageLabel + ")... (" + (sw.ElapsedMilliseconds / 1000) + "초 경과)");
                                nextHeartbeatMs += 10000;
                            }
                        }
                    }
                }
            }
            catch (ArgumentException) { /* Already exited */ }
        }

        bool loggedActiveProcs = false;
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            string activeProcs = DescribeInstalledDesktopProcesses(installRoot);
            if (string.IsNullOrEmpty(activeProcs))
            {
                Thread.Sleep(250);
                return;
            }
            if (!loggedActiveProcs)
            {
                LogDiag(installRoot, selfPid, "설치 경로의 데스크톱 앱 프로세스 감지(" + stageLabel + "): " + activeProcs + " (최대 " + (timeoutMs / 1000) + "초 대기)");
                loggedActiveProcs = true;
            }
            if (isV1xUpgrade && sw.ElapsedMilliseconds >= 1500)
            {
                foreach (int runningPid in GetInstalledDesktopPids(installRoot))
                {
                    TryDismissKnownV130DisposeErrorDialog(installRoot, selfPid, runningPid, dismissedDialogs, closeSentDialogs);
                }
            }
            if (sw.ElapsedMilliseconds >= nextHeartbeatMs)
            {
                LogDiag(installRoot, selfPid, "설치 경로의 데스크톱 앱 프로세스 종료 대기 계속 중(" + stageLabel + "): " + activeProcs + " (" + (sw.ElapsedMilliseconds / 1000) + "초 경과)");
                nextHeartbeatMs += 10000;
            }
            Thread.Sleep(200);
        }
        string remaining = DescribeInstalledDesktopProcesses(installRoot);
        throw new TimeoutException("설치 경로의 데스크톱 앱 프로세스(" + (string.IsNullOrEmpty(remaining) ? "unknown" : remaining) + ")가 제한 시간(" + (timeoutMs / 1000) + "초) 내에 종료되지 않았습니다.");
    }

    private static bool IsProcessUnderInstallRoot(Process p, string installRoot)
    {
        try
        {
            string rootPrefix = Path.GetFullPath(installRoot).TrimEnd('\\') + "\\";
            return !p.HasExited && p.MainModule != null &&
                p.MainModule.FileName.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static List<int> GetInstalledDesktopPids(string installRoot)
    {
        var pids = new List<int>();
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
                            pids.Add(p.Id);
                        }
                    }
                    catch { }
                }
            }
        }
        return pids;
    }

    private static string DescribeInstalledDesktopProcesses(string installRoot)
    {
        var list = new List<string>();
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
                            list.Add(procName + "(PID=" + p.Id + ")");
                        }
                    }
                    catch { }
                }
            }
        }
        return string.Join(", ", list.ToArray());
    }

    private static bool IsAnyInstalledDesktopRunning(string installRoot)
    {
        return GetInstalledDesktopPids(installRoot).Count > 0;
    }

    private static void CopyRootFileWithDiagnostics(string installRoot, int selfPid, string src, string dst)
    {
        try
        {
            UpdateCoordinator.CopyFileWithRetry(src, dst);
        }
        catch (Exception)
        {
            string active = DescribeInstalledDesktopProcesses(installRoot);
            if (!string.IsNullOrEmpty(active))
            {
                LogDiag(installRoot, selfPid, "루트 파일 교체 실패 시점 활성 설치 앱 프로세스(" + Path.GetFileName(dst) + "): " + active);
            }
            throw;
        }
    }

    private static bool FilesHaveIdenticalContent(string src, string dst)
    {
        try
        {
            if (!File.Exists(src) || !File.Exists(dst)) return false;
            var fiSrc = new FileInfo(src);
            var fiDst = new FileInfo(dst);
            if (fiSrc.Length != fiDst.Length) return false;
            string hSrc = ComputeFileSha256Shared(src);
            string hDst = ComputeFileSha256Shared(dst);
            return !string.IsNullOrEmpty(hSrc) && string.Equals(hSrc, hDst, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string ComputeFileSha256Shared(string path)
    {
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var sha = SHA256.Create())
        {
            byte[] hash = sha.ComputeHash(fs);
            var sb = new StringBuilder(64);
            for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
            return sb.ToString();
        }
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private const uint WM_CLOSE = 0x0010;
    private const uint WM_COMMAND = 0x0111;
    private const int IDOK = 1;

    internal static bool IsKnownV130DisposeNullRefText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        return text.IndexOf("Object reference not set", StringComparison.OrdinalIgnoreCase) >= 0
            || text.IndexOf("개체 참조", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    /// <summary>
    /// Detects and cleanly dismisses the known v1.3.0 exit bug (Desktop.cs:506 double-Dispose of
    /// tray.ContextMenuStrip throwing NullReferenceException into DesktopApp.Main's MessageBox at line 64)
    /// ONLY when the v1.3.0 DesktopWindow itself is already destroyed (zero WindowsForms10.Window.* HWNDs)
    /// and the process is exclusively blocked on that specific #32770 error MessageBox.
    /// </summary>
    private static void TryDismissKnownV130DisposeErrorDialog(
        string installRoot,
        int selfPid,
        int targetPid,
        HashSet<IntPtr> dismissedDialogs,
        HashSet<IntPtr> closeSentDialogs)
    {
        try
        {
            bool hasWinFormsWindow = false;
            var candidateDialogs = new List<IntPtr>();

            EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                uint pid;
                GetWindowThreadProcessId(hWnd, out pid);
                if (pid != (uint)targetPid) return true;

                var clsSb = new StringBuilder(256);
                GetClassName(hWnd, clsSb, clsSb.Capacity);
                string cls = clsSb.ToString();

                if (cls.StartsWith("WindowsForms10.Window.", StringComparison.OrdinalIgnoreCase))
                {
                    hasWinFormsWindow = true;
                    return true;
                }

                if (string.Equals(cls, "#32770", StringComparison.Ordinal) && IsWindowVisible(hWnd))
                {
                    var titleSb = new StringBuilder(256);
                    GetWindowText(hWnd, titleSb, titleSb.Capacity);
                    if (string.Equals(titleSb.ToString().Trim(), "PDFMathTranslate Desktop", StringComparison.Ordinal))
                    {
                        candidateDialogs.Add(hWnd);
                    }
                }
                return true;
            }, IntPtr.Zero);

            if (hasWinFormsWindow || candidateDialogs.Count == 0) return;

            foreach (IntPtr dlg in candidateDialogs)
            {
                bool matchesKnownNullRef = false;
                EnumChildWindows(dlg, delegate(IntPtr chWnd, IntPtr lParam)
                {
                    var childTextSb = new StringBuilder(1024);
                    GetWindowText(chWnd, childTextSb, childTextSb.Capacity);
                    if (IsKnownV130DisposeNullRefText(childTextSb.ToString()))
                    {
                        matchesKnownNullRef = true;
                        return false;
                    }
                    return true;
                }, IntPtr.Zero);

                if (!matchesKnownNullRef) continue;

                if (!dismissedDialogs.Contains(dlg))
                {
                    dismissedDialogs.Add(dlg);
                    LogDiag(installRoot, selfPid,
                        "v1.3.0 종료 중 알려진 Dispose(NullReferenceException) 오류 대화상자 감지(PID=" + targetPid + ", hwnd=0x" + dlg.ToInt64().ToString("X") + "); 정상 종료를 위해 확인(IDOK)을 전송합니다.");
                    PostMessage(dlg, WM_COMMAND, (IntPtr)IDOK, IntPtr.Zero);
                }
                else if (!closeSentDialogs.Contains(dlg))
                {
                    closeSentDialogs.Add(dlg);
                    PostMessage(dlg, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                }
            }
        }
        catch { }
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

    private static int RunIndependentRecovery(string installRoot, int parentPid, bool relaunch, int selfPid)
    {
        try
        {
            LogDiag(installRoot, selfPid, "독립 복구(--recover) 시작");
            WaitForDesktopExit(installRoot, parentPid, 15000, selfPid, "", "독립 복구 직전");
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
            LogDiag(installRoot, selfPid, "독립 복구(--recover) 완료: " + backupDir);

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
            LogDiag(installRoot, selfPid, "독립 복구(--recover) 실패: " + ex.Message);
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

    private static void LogDiag(string installRoot, int pid, string message)
    {
        bool written = false;
        if (!string.IsNullOrWhiteSpace(installRoot) && Directory.Exists(installRoot))
        {
            written = UpdateCoordinator.TryLogAppUpdate(installRoot, message);
        }
        if (!written)
        {
            try
            {
                string fallback = Path.Combine(Path.GetTempPath(), "pmt-updater-" + pid + ".log");
                File.AppendAllText(fallback, DateTime.Now.ToString("O") + " " + message + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }
    }

    private static string TryNormalizeExistingDir(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try
        {
            string full = Path.GetFullPath(path).TrimEnd('\\');
            return Directory.Exists(full) ? full : "";
        }
        catch { return ""; }
    }

    /// <summary>
    /// Parses CLI arguments and transparently recovers from v1.3.0's trailing-backslash quoting bug
    /// where Desktop.cs passed AppDomain.CurrentDomain.BaseDirectory ("C:\...\PDFMathTranslate-Desktop\")
    /// directly into --install-root "{0}", causing Windows CommandLineToArgvW to treat \" as an escaped
    /// literal quote and merge all subsequent flags into args[1].
    /// </summary>
    internal static Dictionary<string, string> ParseArgsWithV130Compat(string[] args, string rawCommandLine, out bool recoveredTrailingSlash)
    {
        recoveredTrailingSlash = false;
        var map = ParseArgs(args);

        string inst = GetOpt(map, "--install-root");
        bool looksCorrupted = (!string.IsNullOrEmpty(inst) && (inst.IndexOf('"') >= 0 || inst.IndexOf(" --", StringComparison.Ordinal) >= 0))
            || (!string.IsNullOrEmpty(rawCommandLine) && rawCommandLine.IndexOf("\\\" --", StringComparison.Ordinal) >= 0);

        if (looksCorrupted && !string.IsNullOrWhiteSpace(rawCommandLine))
        {
            string[] reparsed = TokenizeCommandLineFixingTrailingBackslash(rawCommandLine);
            if (reparsed.Length > 0)
            {
                recoveredTrailingSlash = true;
                return ParseArgs(reparsed);
            }
        }
        return map;
    }

    internal static string[] TokenizeCommandLineFixingTrailingBackslash(string cmdLine)
    {
        var tokens = new List<string>();
        int i = 0;
        int len = cmdLine.Length;

        // Skip executable path (token 0)
        while (i < len && char.IsWhiteSpace(cmdLine[i])) i++;
        if (i < len && cmdLine[i] == '"')
        {
            i++;
            while (i < len && cmdLine[i] != '"') i++;
            if (i < len && cmdLine[i] == '"') i++;
        }
        else
        {
            while (i < len && !char.IsWhiteSpace(cmdLine[i])) i++;
        }

        // Parse remaining argument tokens treating \" followed by whitespace or EOS as trailing '\' + closing '"'
        while (i < len)
        {
            while (i < len && char.IsWhiteSpace(cmdLine[i])) i++;
            if (i >= len) break;

            var sb = new StringBuilder();
            bool inQuotes = false;
            while (i < len)
            {
                char c = cmdLine[i];
                if (inQuotes)
                {
                    if (c == '\\' && i + 1 < len && cmdLine[i + 1] == '"')
                    {
                        bool endsToken = (i + 2 >= len) || char.IsWhiteSpace(cmdLine[i + 2]);
                        if (endsToken)
                        {
                            // Literal trailing backslash before closing quote (v1.3.0 --install-root "C:\...\" bug)
                            sb.Append('\\');
                            i += 2;
                            inQuotes = false;
                            break;
                        }
                        sb.Append('"');
                        i += 2;
                        continue;
                    }
                    if (c == '"')
                    {
                        inQuotes = false;
                        i++;
                        continue;
                    }
                    sb.Append(c);
                    i++;
                }
                else
                {
                    if (char.IsWhiteSpace(c)) break;
                    if (c == '"')
                    {
                        inQuotes = true;
                        i++;
                        continue;
                    }
                    sb.Append(c);
                    i++;
                }
            }
            tokens.Add(sb.ToString());
        }

        return tokens.ToArray();
    }

    private static Dictionary<string, string> ParseArgs(string[] args)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (args == null) return map;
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

    private static bool ShouldSkipRegistry(Dictionary<string, string> opts)
    {
        if (opts.ContainsKey("--skip-registry")) return true;
        string env = Environment.GetEnvironmentVariable("PMT_UPDATER_SKIP_REGISTRY");
        return string.Equals(env, "1", StringComparison.Ordinal)
            || string.Equals(env, "true", StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolveRegSubKey(Dictionary<string, string> opts)
    {
        string fromOpt = GetOpt(opts, "--reg-subkey");
        if (!string.IsNullOrWhiteSpace(fromOpt)) return fromOpt;
        string fromEnv = Environment.GetEnvironmentVariable("PMT_UPDATER_REG_SUBKEY");
        return string.IsNullOrWhiteSpace(fromEnv) ? "" : fromEnv.Trim();
    }

    private static string GetOpt(Dictionary<string, string> map, string key)
    {
        string v;
        return map.TryGetValue(key, out v) ? v : "";
    }
}
