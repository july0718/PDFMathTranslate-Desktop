using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

class AppUpdateTests
{
    static void Assert(bool cond, string name)
    {
        if (!cond) throw new Exception("ASSERT FAILED: " + name);
        Console.WriteLine("PASS " + name);
    }

    static int Main(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: AppUpdateTests.exe <realUpdaterExe> <cscExe>");
            return 2;
        }
        try
        {
            RunSuite(args[0], args[1]);
            Console.WriteLine("PASS: All AppUpdateManager and Updater.exe tests passed.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAIL: " + ex);
            return 1;
        }
    }

    static int GetFreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    static string BuildMockDesktopExe(string cscExe, string outPath, string version, bool crashOnVerify)
    {
        string csPath = outPath + ".cs";
        string code = @"
using System;
using System.IO;
using System.Reflection;
using System.Text;
[assembly: AssemblyVersion(""" + version + @".0"")]
[assembly: AssemblyFileVersion(""" + version + @".0"")]
class MockDesktop {
    static int Main(string[] args) {
        if (" + (crashOnVerify ? "true" : "false") + @") return 99;
        for (int i = 0; i < args.Length - 1; i++) {
            if (args[i] == ""--verify-update"") {
                File.WriteAllText(args[i + 1], ""OK|" + version + @""", Encoding.UTF8);
                return 0;
            }
        }
        return 0;
    }
}";
        File.WriteAllText(csPath, code, Encoding.UTF8);
        var p = Process.Start(new ProcessStartInfo(cscExe, "/nologo /target:exe /platform:x64 /out:\"" + outPath + "\" \"" + csPath + "\"")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        });
        string so = p.StandardOutput.ReadToEnd();
        string se = p.StandardError.ReadToEnd();
        p.WaitForExit();
        File.Delete(csPath);
        if (p.ExitCode != 0) throw new Exception("MockDesktop compile failed: " + so + " " + se);
        return outPath;
    }

    static string CreateMockAppZip(string workDir, string zipName, string version, string mockDesktopExe, string realUpdaterExe, bool unsafeTraversal)
    {
        string stage = Path.Combine(workDir, "apppkg-" + version + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
        Directory.CreateDirectory(stage);
        File.Copy(mockDesktopExe, Path.Combine(stage, "PDFMathTranslate-Desktop.exe"), true);
        File.Copy(realUpdaterExe, Path.Combine(stage, "PDFMathTranslate-Updater.exe"), true);
        File.WriteAllText(Path.Combine(stage, "engine-manifest.json"), "{\"manifestVersion\":1,\"desktopAppVersion\":\"" + version + "\"}", Encoding.UTF8);
        File.WriteAllText(Path.Combine(stage, "Microsoft.Web.WebView2.Core.dll"), "dll-" + version);
        File.WriteAllText(Path.Combine(stage, "Microsoft.Web.WebView2.WinForms.dll"), "dll-" + version);
        File.WriteAllText(Path.Combine(stage, "WebView2Loader.dll"), "dll-" + version);
        File.WriteAllText(Path.Combine(stage, "WebView2-LICENSE.txt"), "bsd3");
        File.WriteAllText(Path.Combine(stage, "LICENSE"), "agpl3");
        File.WriteAllText(Path.Combine(stage, "THIRD_PARTY_NOTICES.md"), "notices");
        File.WriteAllText(Path.Combine(stage, "README.md"), "readme-" + version);
        File.WriteAllText(Path.Combine(stage, "README_ko.md"), "readme-ko-" + version);

        string zipPath = Path.Combine(workDir, zipName);
        using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            foreach (var f in Directory.GetFiles(stage))
                z.CreateEntryFromFile(f, Path.GetFileName(f));
            if (unsafeTraversal) z.CreateEntry("../../escaped.txt");
        }
        return zipPath;
    }

    static void RunSuite(string realUpdaterExe, string cscExe)
    {
        // 1. SemVer comparison checks
        Assert(UpdateCoordinator.CompareSemver("v1.2.1", "v1.2.0") > 0, "semver v1.2.1 > v1.2.0");
        Assert(UpdateCoordinator.CompareSemver("v1.10.0", "v1.3.0") > 0, "semver v1.10.0 > v1.3.0");
        Assert(UpdateCoordinator.CompareSemver("v2.0.0", "v1.10.0") > 0, "semver v2.0.0 > v1.10.0");
        Assert(UpdateCoordinator.CompareSemver("v1.2.0", "1.2.0") == 0, "semver v1.2.0 == 1.2.0");

        string work = Path.Combine(Path.GetTempPath(), "pmt-appupdate-test-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(work);
        string installRoot = Path.Combine(work, "installed");
        Directory.CreateDirectory(installRoot);
        Directory.CreateDirectory(Path.Combine(installRoot, @"runtime\versions\v2.10.2\pdf2zh\pdf2zh_files"));
        Directory.CreateDirectory(Path.Combine(installRoot, "WebView2"));
        Directory.CreateDirectory(Path.Combine(installRoot, "logs"));

        // Seed preserved engine + user data
        File.WriteAllText(Path.Combine(installRoot, @"runtime\versions\v2.10.2\pdf2zh\pdf2zh_files\keep.dual.pdf"), "important-user-pdf");
        File.WriteAllText(Path.Combine(installRoot, @"runtime\active-engine.json"), "{\"activeTag\":\"v2.10.2\"}");
        File.WriteAllText(Path.Combine(installRoot, @"WebView2\profile.dat"), "user-profile");
        File.WriteAllText(Path.Combine(installRoot, @"logs\old.log"), "old-log");

        // Build mock v1.2.0, v1.2.1 (good), and v1.2.2 (crashes on verify)
        string exe120 = BuildMockDesktopExe(cscExe, Path.Combine(work, "Desktop-1.2.0.exe"), "1.2.0", false);
        string exe121 = BuildMockDesktopExe(cscExe, Path.Combine(work, "Desktop-1.2.1.exe"), "1.2.1", false);
        string exe122Bad = BuildMockDesktopExe(cscExe, Path.Combine(work, "Desktop-1.2.2.exe"), "1.2.2", true);

        // Seed v1.2.0 installation
        File.Copy(exe120, Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe"), true);
        File.Copy(realUpdaterExe, Path.Combine(installRoot, "PDFMathTranslate-Updater.exe"), true);
        File.WriteAllText(Path.Combine(installRoot, "engine-manifest.json"), "{\"manifestVersion\":1,\"desktopAppVersion\":\"1.2.0\"}", Encoding.UTF8);
        File.WriteAllText(Path.Combine(installRoot, "Microsoft.Web.WebView2.Core.dll"), "dll-1.2.0");
        File.WriteAllText(Path.Combine(installRoot, "Microsoft.Web.WebView2.WinForms.dll"), "dll-1.2.0");
        File.WriteAllText(Path.Combine(installRoot, "WebView2Loader.dll"), "dll-1.2.0");
        File.WriteAllText(Path.Combine(installRoot, "WebView2-LICENSE.txt"), "bsd3");
        File.WriteAllText(Path.Combine(installRoot, "LICENSE"), "agpl3");
        File.WriteAllText(Path.Combine(installRoot, "desktop-install.json"),
            "{\"product\":\"PDFMathTranslate-Desktop\",\"format\":2,\"appVersion\":\"1.2.0\",\"activeTag\":\"v2.10.2\",\"release\":\"pdf2zh-v2.10.2-BabelDOC-v0.7.1-with-assets-win64\"}", Encoding.UTF8);

        string zip121 = CreateMockAppZip(work, "PDFMathTranslate-Desktop-v1.2.1-win64.zip", "1.2.1", exe121, realUpdaterExe, false);
        string sha121 = EngineManager.ComputeSha256(zip121);
        long size121 = new FileInfo(zip121).Length;

        string zip122Bad = CreateMockAppZip(work, "PDFMathTranslate-Desktop-v1.2.2-win64.zip", "1.2.2", exe122Bad, realUpdaterExe, false);
        string sha122Bad = EngineManager.ComputeSha256(zip122Bad);
        long size122Bad = new FileInfo(zip122Bad).Length;

        string zipUnsafe = CreateMockAppZip(work, "PDFMathTranslate-Desktop-v1.2.3-win64.zip", "1.2.3", exe121, realUpdaterExe, true);

        int port = GetFreePort();
        string baseUrl = "http://127.0.0.1:" + port;
        bool simulateRateLimit = false;
        bool slowDownload = false;

        var listener = new HttpListener();
        listener.Prefixes.Add(baseUrl + "/");
        listener.Start();
        var stopHttp = new CancellationTokenSource();
        var httpThread = new Thread(delegate()
        {
            while (!stopHttp.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = listener.GetContext(); }
                catch { break; }
                try
                {
                    string path = ctx.Request.Url.AbsolutePath;
                    if (simulateRateLimit && path.StartsWith("/repos/"))
                    {
                        ctx.Response.StatusCode = 403;
                        byte[] e = Encoding.UTF8.GetBytes("{\"message\":\"rate limit\"}");
                        ctx.Response.OutputStream.Write(e, 0, e.Length);
                    }
                    else if (path == "/repos/july0718/PDFMathTranslate-Desktop/releases")
                    {
                        // Contains Draft, Pre-release, Source code zip, and valid v1.2.1 win64 ZIP with companion .sha256 (no digest field to test .sha256 fallback!)
                        string json = "[" +
                            "{\"tag_name\":\"v1.3.0-draft\",\"draft\":true,\"prerelease\":false,\"assets\":[{\"name\":\"PDFMathTranslate-Desktop-v1.3.0-win64.zip\",\"size\":10,\"browser_download_url\":\"" + baseUrl + "/dl/121\"}]}," +
                            "{\"tag_name\":\"v1.3.0-rc1\",\"draft\":false,\"prerelease\":true,\"assets\":[{\"name\":\"PDFMathTranslate-Desktop-v1.3.0-win64.zip\",\"size\":10,\"browser_download_url\":\"" + baseUrl + "/dl/121\"}]}," +
                            "{\"tag_name\":\"v1.2.1\",\"draft\":false,\"prerelease\":false,\"published_at\":\"2026-12-06T00:00:00Z\",\"html_url\":\"https://github.com/july0718/PDFMathTranslate-Desktop/releases/tag/v1.2.1\",\"body\":\"Mock 1.2.1 release notes\",\"assets\":[" +
                                "{\"name\":\"Source code (zip)\",\"size\":10,\"browser_download_url\":\"" + baseUrl + "/dl/src\"}," +
                                "{\"name\":\"PDFMathTranslate-Desktop-v1.2.1-win64.zip\",\"size\":" + size121 + ",\"browser_download_url\":\"" + baseUrl + "/dl/121\"}," +
                                "{\"name\":\"PDFMathTranslate-Desktop-v1.2.1-win64.zip.sha256\",\"size\":108,\"browser_download_url\":\"" + baseUrl + "/dl/121.sha256\"}" +
                            "]}" +
                        "]";
                        byte[] b = Encoding.UTF8.GetBytes(json);
                        ctx.Response.ContentType = "application/json";
                        ctx.Response.OutputStream.Write(b, 0, b.Length);
                    }
                    else if (path == "/dl/121.sha256")
                    {
                        byte[] b = Encoding.UTF8.GetBytes(sha121.ToLowerInvariant() + "  PDFMathTranslate-Desktop-v1.2.1-win64.zip\n");
                        ctx.Response.OutputStream.Write(b, 0, b.Length);
                    }
                    else if (path == "/dl/121" || path == "/dl/122bad")
                    {
                        byte[] bytes = File.ReadAllBytes(path == "/dl/121" ? zip121 : zip122Bad);
                        ctx.Response.ContentLength64 = bytes.Length;
                        if (slowDownload)
                        {
                            for (int off = 0; off < bytes.Length; off += 1024)
                            {
                                int chunk = Math.Min(1024, bytes.Length - off);
                                ctx.Response.OutputStream.Write(bytes, off, chunk);
                                ctx.Response.OutputStream.Flush();
                                Thread.Sleep(40);
                            }
                        }
                        else
                        {
                            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                        }
                    }
                    else ctx.Response.StatusCode = 404;
                }
                catch { }
                finally { try { ctx.Response.OutputStream.Close(); } catch { } }
            }
        });
        httpThread.IsBackground = true;
        httpThread.Start();

        try
        {
            var mgr = new AppUpdateManager(installRoot, "1.2.0", "july0718/PDFMathTranslate-Desktop", baseUrl, true);

            // 2. Latest lookup: excludes draft & prerelease, excludes Source code (zip), resolves .sha256 companion file
            var rel = mgr.CheckForUpdates(true);
            Assert(rel.HasUpdate && rel.LatestVersion == "v1.2.1", "draft and prerelease excluded, v1.2.1 selected");
            Assert(rel.AssetName == "PDFMathTranslate-Desktop-v1.2.1-win64.zip", "win64 ZIP selected, Source code excluded");
            Assert(rel.Sha256 == sha121, "companion .sha256 resolved accurately");

            // 3. Rate limit fallback to cache + offline graceful handling
            simulateRateLimit = true;
            var rl = mgr.CheckForUpdates(true);
            Assert(rl.LatestVersion == "v1.2.1" && rl.ErrorMessage.Contains("요청 제한"), "GitHub API rate limit handled with cache fallback");
            simulateRateLimit = false;

            var offlineMgr = new AppUpdateManager(Path.Combine(work, "offline"), "1.2.0", "july0718/PDFMathTranslate-Desktop", "http://127.0.0.1:1", true);
            var offRes = offlineMgr.CheckForUpdates(true);
            Assert(!offRes.HasUpdate && !string.IsNullOrEmpty(offRes.ErrorMessage), "offline state handled gracefully");

            // 4. Same-version / downgrade update rejected
            bool downgradeRejected = false;
            try { mgr.DownloadAndStageUpdate(new AppUpdateRelease { InstalledVersion = "v1.2.0", LatestVersion = "v1.1.0", DownloadUrl = baseUrl + "/dl/121", Sha256 = sha121 }, null, null, CancellationToken.None); }
            catch (InvalidOperationException) { downgradeRejected = true; }
            Assert(downgradeRejected, "downgrade auto-update rejected");

            // 5. Missing SHA-256 and mismatched SHA-256 rejected
            bool noShaRejected = false;
            try { mgr.DownloadAndStageUpdate(new AppUpdateRelease { InstalledVersion = "v1.2.0", LatestVersion = "v1.2.1", DownloadUrl = baseUrl + "/dl/121", Sha256 = "" }, null, null, CancellationToken.None); }
            catch (InvalidOperationException) { noShaRejected = true; }
            Assert(noShaRejected, "missing SHA-256 rejected");

            bool badShaRejected = false;
            try { mgr.DownloadAndStageUpdate(new AppUpdateRelease { InstalledVersion = "v1.2.0", LatestVersion = "v1.2.1", DownloadUrl = baseUrl + "/dl/121", Sha256 = new string('0', 64), SizeBytes = size121 }, null, null, CancellationToken.None); }
            catch (InvalidOperationException) { badShaRejected = true; }
            Assert(badShaRejected, "mismatched SHA-256 rejected");

            // 6. ZIP path-traversal rejected
            bool traversalRejected = false;
            try { AppUpdateManager.ExtractAppZipSafely(zipUnsafe, Path.Combine(work, "unsafe-extract")); }
            catch (InvalidOperationException) { traversalRejected = true; }
            Assert(traversalRejected, "ZIP path traversal rejected");

            // 7. Download cancellation
            slowDownload = true;
            bool canceled = false;
            using (var cts = new CancellationTokenSource(120))
            {
                try { mgr.DownloadAndStageUpdate(rel, null, null, cts.Token); }
                catch (OperationCanceledException) { canceled = true; }
            }
            slowDownload = false;
            Assert(canceled, "download cancellation handled cleanly");

            // 8. Updater refuses invalid install root
            var badRootProc = Process.Start(new ProcessStartInfo(realUpdaterExe, "--install-root \"" + work + "\" --staging-dir \"" + work + "\"") { UseShellExecute = false, CreateNoWindow = true });
            badRootProc.WaitForExit(10000);
            Assert(badRootProc.ExitCode == 2, "Updater rejects non-app install root");

            // 9. Concurrency lock prevents simultaneous app & engine updates
            using (var heldLock = UpdateLock.TryAcquire(installRoot, 0))
            {
                Assert(heldLock != null, "UpdateLock acquired");
                Assert(UpdateLock.TryAcquire(installRoot, 0) == null, "second concurrent UpdateLock blocked");
                var em = new EngineManager(installRoot, baseUrl);
                bool engineBlocked = false;
                try { em.InstallOrUpdateEngine(new EngineReleaseInfo { Tag = "v2.11.0", DownloadUrl = baseUrl + "/dl/121", Sha256 = sha121 }, null, null, null, null, CancellationToken.None); }
                catch (InvalidOperationException ex) { engineBlocked = ex.Message.Contains("이미 진행 중"); }
                Assert(engineBlocked, "EngineManager update blocked while app update lock is held");
            }

            // 10. Full End-to-End Mock v1.2.0 -> v1.2.1 Self-Update with REAL PDFMathTranslate-Updater.exe!
            var staged121 = mgr.DownloadAndStageUpdate(rel, null, null, CancellationToken.None);
            var updProc = mgr.LaunchUpdaterForStagedUpdate(staged121, 0, "--handshake-timeout 15 --skip-registry");
            Assert(updProc.WaitForExit(30000) && updProc.ExitCode == 0, "mock v1.2.0 -> v1.2.1 Updater.exe succeeded with handshake");

            var newFvi = FileVersionInfo.GetVersionInfo(Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe"));
            Assert(UpdateCoordinator.CompareSemver(newFvi.FileVersion, "1.2.1") == 0, "installed Desktop.exe upgraded to v1.2.1");
            Assert(File.ReadAllText(Path.Combine(installRoot, "Microsoft.Web.WebView2.Core.dll")) == "dll-1.2.1", "app DLLs replaced");
            Assert(File.ReadAllText(Path.Combine(installRoot, @"runtime\versions\v2.10.2\pdf2zh\pdf2zh_files\keep.dual.pdf")) == "important-user-pdf", "engine and user translated PDFs preserved");
            Assert(File.ReadAllText(Path.Combine(installRoot, @"WebView2\profile.dat")) == "user-profile", "WebView2 profile preserved");
            Assert(File.ReadAllText(Path.Combine(installRoot, @"logs\old.log")) == "old-log", "logs preserved");
            var receipt121 = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(Path.Combine(installRoot, "desktop-install.json"))) as Dictionary<string, object>;
            Assert(receipt121["appVersion"].ToString() == "1.2.1" && receipt121["activeTag"].ToString() == "v2.10.2", "desktop-install.json updated while preserving activeTag");
            Assert(UpdateCoordinator.ReadState(installRoot).State == "Committed", "update-state.json committed");

            // 11. Automatic Rollback on broken v1.2.2 (crashes before handshake)
            var mgr121 = new AppUpdateManager(installRoot, "1.2.1", "july0718/PDFMathTranslate-Desktop", baseUrl, true);
            var badRel = new AppUpdateRelease
            {
                InstalledVersion = "v1.2.1",
                LatestVersion = "v1.2.2",
                AssetName = "PDFMathTranslate-Desktop-v1.2.2-win64.zip",
                DownloadUrl = baseUrl + "/dl/122bad",
                Sha256 = sha122Bad,
                SizeBytes = size122Bad,
                HasUpdate = true
            };
            var staged122 = mgr121.DownloadAndStageUpdate(badRel, null, null, CancellationToken.None);
            var badUpdProc = mgr121.LaunchUpdaterForStagedUpdate(staged122, 0, "--handshake-timeout 8 --no-relaunch-on-rollback --skip-registry");
            Assert(badUpdProc.WaitForExit(30000) && badUpdProc.ExitCode != 0, "broken v1.2.2 detected as failed");
            var afterRollbackFvi = FileVersionInfo.GetVersionInfo(Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe"));
            Assert(UpdateCoordinator.CompareSemver(afterRollbackFvi.FileVersion, "1.2.1") == 0, "automatic rollback restored v1.2.1 Desktop.exe");
            Assert(UpdateCoordinator.ReadState(installRoot).State == "RolledBack", "update-state.json recorded RolledBack");

            // 12. Manual Rollback from v1.2.1 backup
            string prevVer;
            string prevDir = mgr121.GetPreviousBackupDir(out prevVer);
            Assert(prevDir != null && File.Exists(Path.Combine(prevDir, "PDFMathTranslate-Desktop.exe")), "previous app backup exists");
            var rbProc = mgr121.LaunchUpdaterForRollback(prevDir, prevVer, 0, "--skip-registry");
            Assert(rbProc.WaitForExit(30000) && rbProc.ExitCode == 0, "manual rollback via Updater.exe succeeded");

            // 13. Interrupted crash recovery (simulated mid-replacement crash)
            File.WriteAllText(Path.Combine(installRoot, "engine-manifest.json"), "CORRUPTED");
            UpdateCoordinator.WriteState(installRoot, new UpdateTransactionState
            {
                State = "Replacing",
                FromVersion = "1.2.1",
                ToVersion = "1.2.9",
                BackupDir = prevDir
            });
            string recMsg = mgr121.RecoverInterruptedUpdateIfNeeded();
            Assert(!string.IsNullOrEmpty(recMsg) && File.ReadAllText(Path.Combine(installRoot, "engine-manifest.json")).Contains("desktopAppVersion"), "interrupted update recovered from backup on startup");

            // 14. Independent recovery via Updater.exe --recover when PDFMathTranslate-Desktop.exe is deleted/corrupted
            File.Delete(Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe"));
            UpdateCoordinator.WriteState(installRoot, new UpdateTransactionState
            {
                State = "Replacing",
                FromVersion = prevVer.TrimStart('v'),
                ToVersion = "1.2.9",
                BackupDir = prevDir
            });
            var recoverProc = Process.Start(new ProcessStartInfo(realUpdaterExe, "--recover --install-root \"" + installRoot + "\"") { UseShellExecute = false, CreateNoWindow = true });
            Assert(recoverProc.WaitForExit(15000) && recoverProc.ExitCode == 0, "Updater --recover succeeded when Desktop.exe was missing");
            Assert(File.Exists(Path.Combine(installRoot, "PDFMathTranslate-Desktop.exe")), "Desktop.exe restored by independent --recover");
            var postRecReceipt = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(Path.Combine(installRoot, "desktop-install.json"))) as Dictionary<string, object>;
            Assert(postRecReceipt["activeTag"].ToString() == "v2.10.2", "engine metadata preserved after independent recovery");
        }
        finally
        {
            stopHttp.Cancel();
            try { listener.Stop(); } catch { }
            try { Directory.Delete(work, true); } catch { }
        }
    }
}
